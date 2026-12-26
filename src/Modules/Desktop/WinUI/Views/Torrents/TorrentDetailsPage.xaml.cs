using Microsoft.UI.Xaml.Media;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Torrents.Contracts;
using Windows.ApplicationModel.DataTransfer;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentDetailsPage : Page
{
    public TorrentDetailsViewModel ViewModel { get; } = DesktopServices.GetService<TorrentDetailsViewModel>();
    private readonly DesktopObservationLifetime _visibility = DesktopServices.GetService<DesktopObservationLifetime>();
    private readonly Stack<int> _history = new();
    private CancellationTokenSource? _active;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private int _tab;
    private bool _loading, _refreshing, _prompt, _saving;
    private TorrentPieceSnapshot? _pieces;

    public TorrentDetailsPage()
    {
        InitializeComponent();
        FilesTree.ItemsSource = ViewModel.Roots;
        ViewModel.Edited += UpdateActions;
        _timer.Tick += async (_, _) => await RefreshAsync();
        Loaded += (_, _) =>
        {
            _visibility.VisibilityChanged += VisibleChanged;
            SelectTab(0);
            VisibleChanged(_visibility.IsVisible);
        };
        Unloaded += (_, _) =>
        {
            _visibility.VisibilityChanged -= VisibleChanged;
            VisibleChanged(false);
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not TorrentItemViewModel item) return;
        ViewModel.Item = item;
        TitleText.Text = item.Name;
        Chart.SetHistory(item.History);
    }

    private void VisibleChanged(bool visible)
    {
        _active?.Cancel();
        _active?.Dispose();
        _active = null;
        ViewModel.Stop();
        _timer.Stop();
        if (visible && ViewModel.Item is not null)
        {
            _active = new();
            ViewModel.Start();
            _timer.Start();
            _ = RefreshAsync();
        }
        SetTargets();
    }

    private void SetTargets()
    {
        Chart.SetActive(_active is not null && _tab == 0);
        PeersView.SetTarget(ViewModel.Item?.Id, _active is not null && _tab == 2);
        TrackersView.SetTarget(ViewModel.Item?.Id, _active is not null && _tab == 3);
    }

    private async Task RefreshAsync()
    {
        if (_active is null || _refreshing || _saving || _tab is 2 or 3) return;
        var token = _active.Token;
        _refreshing = true;
        try
        {
            await ViewModel.RefreshAsync(token);
            if (token.IsCancellationRequested || _saving || ViewModel.Snapshot is not { } s) return;
            if (!ViewModel.Dirty) ShowError(s.RuntimeError);
            var stats = s.Statistics;
            string Format(long? size) => size is long value ? SizeFormatter.FormatBytes(value) : "—";
            string ratio = stats.DownloadedBytes is > 0 && stats.UploadedBytes.HasValue
                ? ((double)stats.UploadedBytes.Value / stats.DownloadedBytes.Value).ToString("F2") : "—";
            Totals.Text = $"Загружено    {Format(stats.DownloadedBytes)}\nОтдано    {Format(stats.UploadedBytes)}\nКоэффициент отдачи    {ratio}";
            PeersCount.Text = $"Подключено личеров    {stats.ConnectedPeers?.ToString() ?? "—"}\nПодключено сидов    {stats.ConnectedSeeds?.ToString() ?? "—"}";
            Metadata.Text = $"Хеш    {ViewModel.Item?.HashText}\nРазмер    {ViewModel.Item?.Size}\nФайлы    {s.Files.Count}\nСоздатель    {stats.CreatedBy ?? "—"}\nСоздана    {stats.CreatedAt?.ToLocalTime().ToString("g") ?? "—"}\nПриватная раздача    {stats.IsPrivate switch { true => "Да", false => "Нет", _ => "—" }}\nКомментарий    {stats.Comment ?? "—"}";
            FilesTree.SelectionVisibility = s.CanEditPriorities ? Visibility.Visible : Visibility.Collapsed;
            Down.IsEnabled = Up.IsEnabled = Connections.IsEnabled = s.CanEditLimits;
            if (!ViewModel.Dirty && _tab == 5 && _loadedLimits != s.Limits) LoadLimits();
            if (_tab == 4) DisplayPieces(s.Pieces);
            UpdateActions();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) ShowError(ex.Message); }
        finally { _refreshing = false; }
    }

    private void DisplayPieces(TorrentPieceSnapshot? pieces)
    {
        if (pieces is null || pieces.Completed.Count == 0)
        {
            PieceText.Text = "Сведения о частях сейчас недоступны.";
            Meter.Visibility = Visibility.Collapsed;
            PieceMap.Items.Clear();
            _pieces = null;
            return;
        }
        if (_pieces is not null && _pieces.Completed.SequenceEqual(pieces.Completed) &&
            (_pieces.Downloading == pieces.Downloading || (_pieces.Downloading is not null && pieces.Downloading is not null &&
            _pieces.Downloading.SequenceEqual(pieces.Downloading)))) return;
        _pieces = pieces;
        int count = pieces.Completed.Count, done = pieces.Completed.Count(value => value);
        var downloading = pieces.Downloading?.Count == count ? pieces.Downloading : null;
        int active = downloading is null ? 0 : Enumerable.Range(0, count).Count(i => !pieces.Completed[i] && downloading[i]);
        int group = Math.Max(8, (int)Math.Ceiling(count / 512d));
        PieceText.Text = $"Проверено {done} из {count}  ·  Размер части {SizeFormatter.FormatBytes(pieces.PieceSizeBytes)}  ·  До {group} частей в ячейке";
        if (downloading is not null) PieceText.Text += $"\nЗагружается {active}  ·  Ожидает {count - done - active}";
        Meter.Visibility = Visibility.Visible;
        Meter.Maximum = count;
        Meter.Segments.Clear();
        var complete = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["TransferDown"];
        var waiting = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["WorkspaceBorder"];
        Meter.Segments.Add(new MeterSegment { Label = "Проверено", Value = done, Fill = complete });
        var receiving = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["TransferUp"];
        if (active > 0) Meter.Segments.Add(new MeterSegment { Label = "Загружается", Value = active, Fill = receiving });
        Meter.Segments.Add(new MeterSegment { Label = downloading is null ? "Осталось" : "Ожидает", Value = count - done - active, Fill = waiting });
        PieceMap.Items.Clear();
        for (int i = 0; i < count; i += group)
        {
            int end = Math.Min(i + group, count), verified = 0;
            int pending = 0;
            for (int j = i; j < end; j++)
                if (pieces.Completed[j]) verified++;
                else if (downloading?[j] == true) pending++;
            var cell = new Border { Width = 30, Height = 18, CornerRadius = new(3),
                Background = pending > 0 ? receiving : verified > 0 ? complete : waiting,
                Opacity = verified > 0 && verified < end - i && pending == 0 ? .6 : 1 };
            string label = $"Части {i+1}–{end} · проверено {verified} из {end-i}";
            if (downloading is not null) label += $" · загружается {pending}";
            label += $" · смещение {SizeFormatter.FormatBytes((long)i * pieces.PieceSizeBytes)}";
            ToolTipService.SetToolTip(cell, label);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cell, label);
            PieceMap.Items.Add(cell);
        }
    }

    private TorrentLimits? _loadedLimits;
    private void LoadLimits()
    {
        if (ViewModel.Snapshot is not { } s) return;
        _loading = true;
        _loadedLimits = s.Limits;
        Down.Value = s.Limits.DownloadBytesPerSecond / 1024d;
        Up.Value = s.Limits.UploadBytesPerSecond / 1024d;
        Connections.Value = s.Limits.MaxConnections;
        _loading = false;
    }

    private void ShowError(string? message)
    {
        Error.Message = message ?? "";
        Error.IsOpen = !string.IsNullOrEmpty(message);
    }

    private void UpdateActions()
    {
        Actions.Visibility = ViewModel.Dirty ? Visibility.Visible : Visibility.Collapsed;
        SelectionSummary.Text = ViewModel.Tree is { } tree
            ? $"Выбрано {tree.Root.SelectedFileCount} из {tree.Root.TotalFileCount} файлов · {SizeFormatter.FormatBytes(tree.Root.SelectedSize)}"
            : "Получение списка файлов…";
    }

    private void LimitChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_loading || _tab != 5 || ViewModel.Snapshot is null) return;
        ViewModel.Dirty = true;
        UpdateActions();
    }

    private async Task<bool> SaveAsync()
    {
        if (_saving || _active is null) return false;
        _saving = true;
        IsEnabled = false;
        try
        {
            TorrentLimits? limits = null;
            if (_tab == 5)
            {
                if (!double.IsFinite(Connections.Value) || Connections.Value != Math.Truncate(Connections.Value) ||
                    Connections.Value > 16777214 || !double.IsFinite(Down.Value) || !double.IsFinite(Up.Value))
                    throw new ArgumentException("Проверьте значения ограничений.");
                limits = new(checked((int)Math.Round(Down.Value * 1024)), checked((int)Math.Round(Up.Value * 1024)), checked((int)Connections.Value));
            }
            await ViewModel.SaveAsync(limits, _active.Token);
            ShowError(null);
            UpdateActions();
            return true;
        }
        catch (Exception ex) { ShowError(ex.Message); return false; }
        finally { IsEnabled = true; _saving = false; }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();
    private void Discard_Click(object sender, RoutedEventArgs e) => Discard();
    private void Discard()
    {
        if (_tab == 5) LoadLimits();
        else ViewModel.ResetTree();
        ViewModel.Dirty = false;
        UpdateActions();
        ShowError(null);
    }

    public async Task<bool> CanLeaveAsync()
    {
        if (_prompt || _saving) return false;
        if (!ViewModel.Dirty) return true;
        _prompt = true;
        try
        {
            var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Сохранить изменения?",
                PrimaryButtonText = "Сохранить", SecondaryButtonText = "Отбросить", CloseButtonText = "Остаться" };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary) return await SaveAsync();
            if (result == ContentDialogResult.Secondary) { Discard(); return true; }
            return false;
        }
        finally { _prompt = false; }
    }

    private async void TabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        int index = sender.Items.IndexOf(sender.SelectedItem);
        if (index < 0 || index == _tab || !IsLoaded) return;
        if (!await CanLeaveAsync()) { Tabs.SelectedItem = Tabs.Items[_tab]; return; }
        _history.Push(_tab);
        SelectTab(index);
    }

    private void SelectTab(int index)
    {
        _tab = index;
        Tabs.SelectedItem = Tabs.Items[index];
        for (int i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        SetTargets();
        ShowError(null);
        if (index == 5) LoadLimits();
        _ = RefreshAsync();
    }

    public async Task<bool> HandleBackAsync()
    {
        if (!await CanLeaveAsync()) return true;
        if (!_history.TryPop(out var previous)) return false;
        SelectTab(previous);
        return true;
    }

    private async void Close_Click(object sender, RoutedEventArgs e)
    {
        if (await CanLeaveAsync()) Frame.Navigate(typeof(TorrentPage));
    }

    private void CopyHash_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Item is not { } item) return;
        var data = new DataPackage();
        data.SetText(item.HashText);
        Clipboard.SetContent(data);
    }
}
