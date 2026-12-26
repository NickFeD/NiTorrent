using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NiTorrent.App.Services.AppLifecycle;
using NiTorrent.Application.Abstractions;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Torrents.Contracts;
using System.Globalization;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentPage : Page
{
    public TorrentViewModel ViewModel { get; } = DesktopServices.GetService<TorrentViewModel>();
    private readonly WorkspaceState _state = new();
    private readonly DesktopObservationLifetime _visibility = DesktopServices.GetService<DesktopObservationLifetime>();
    private readonly TorrentPageObservation _observation;
    private readonly string _widthPath = DesktopServices.GetService<IAppStorageService>().GetLocalPath("workspace-width.txt");
    private bool _docked, _restoring, _busy;
    private readonly TablePresenter<TorrentItemViewModel> _table;
    private TorrentItemViewModel[] _selection = [];

    public TorrentPage()
    {
        _observation = new(ViewModel, _visibility);
        try
        {
            if (File.Exists(_widthPath) && double.TryParse(File.ReadAllText(_widthPath), CultureInfo.InvariantCulture, out var width))
                _state.RestoreWidth(width);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        InitializeComponent();
        // Thumb captures the pointer. Its own position changes as the panel moves.
        Splitter.AddHandler(PointerPressedEvent, new PointerEventHandler(BeginResize), true);
        Splitter.AddHandler(PointerMovedEvent, new PointerEventHandler(ContinueResize), true);
        Loaded += OnLoaded;
        Unloaded += (_, _) => { _visibility.VisibilityChanged -= UpdateGraph; _observation.Dispose(); };
        _table = new(TableHead, TorrentList, ViewModel.Torrents, ordered =>
        {
            if (ordered is null) TorrentList.ItemsSource = ViewModel.Torrents;
            else TorrentList.ItemsSource = ordered;
        }, new(1,
            new("Выбор", 52, 52, null),
            new("Имя", 260, 140, item => item.Name),
            new("Размер", 94, 68, item => item.SizeBytes, true),
            new("Состояние", 134, 90, item => item.StateText),
            new("Загрузка", 112, 78, item => item.State.DownloadSpeed, true),
            new("Отдача", 104, 76, item => item.State.UploadSpeed, true),
            new("Прогресс", 114, 82, item => item.Progress)), 790);
        ViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(TorrentViewModel.TotalTorrentCount)) return;
            _table.RefreshOrder();
            if (!_restoring && !_selection.SequenceEqual(Selected)) RefreshSelection();
            else UpdateButtons();
        };
    }

    private void RowLoaded(object sender, RoutedEventArgs args) => _table.Attach((Grid)sender);
    private void RowUnloaded(object sender, RoutedEventArgs args) => _table.Detach((Grid)sender);

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _state.ScrollOffset = FindScroll(TorrentList)?.VerticalOffset ?? 0;
        _restoring = true;
        base.OnNavigatedFrom(e);
    }

    private static ScrollViewer? FindScroll(DependencyObject element) =>
        TablePresenter<TorrentItemViewModel>.FindScroll(element);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _visibility.VisibilityChanged += UpdateGraph;
        await _observation.ActivateAsync();
        if (!IsLoaded) return;
        if (_restoring)
        {
            TorrentList.SelectedItems.Clear();
            foreach (var item in ViewModel.Torrents.Where(t => _state.SelectedIds.Contains(t.Id)))
                TorrentList.SelectedItems.Add(item);
            _restoring = false;
            DispatcherQueue.TryEnqueue(() => FindScroll(TorrentList)?.ChangeView(null, _state.ScrollOffset, null, true));
        }
        RefreshSelection();
    }

    private TorrentItemViewModel[] Selected => TorrentList.SelectedItems.Cast<TorrentItemViewModel>().ToArray();
    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_restoring && _table?.Reordering != true) RefreshSelection();
    }

    private void RefreshSelection()
    {
        var selection = Selected;
        foreach (var t in _selection)
        {
            t.StartCommand.CanExecuteChanged -= CommandsChanged;
            t.PauseCommand.CanExecuteChanged -= CommandsChanged;
        }
        _selection = selection;
        foreach (var t in selection)
        {
            t.StartCommand.CanExecuteChanged += CommandsChanged;
            t.PauseCommand.CanExecuteChanged += CommandsChanged;
        }
        _state.SelectedIds.Clear();
        foreach (var t in selection) _state.SelectedIds.Add(t.Id);
        foreach (var t in ViewModel.Torrents) t.IsMarked = _state.SelectedIds.Contains(t.Id);
        ViewModel.SelectedTorrent = selection.Length == 1 ? selection[0] : null;
        CountLabel.Text = selection.Length > 1 ? $"Выбрано {selection.Length}" : "";
        PanelTitle.Text = ViewModel.SelectedTorrent?.Name ?? CountLabel.Text;
        GroupPanel.ItemsSource = selection.Length > 1 ? selection : null;
        GroupPanel.Visibility = selection.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        SinglePanel.Visibility = MoreButton.Visibility = selection.Length == 1 ? Visibility.Visible : Visibility.Collapsed;
        Chart.SetHistory(ViewModel.SelectedTorrent?.History);
        UpdateButtons();
        ApplyLayout();
    }

    private void CommandsChanged(object? sender, EventArgs args) => UpdateButtons();

    private void UpdateButtons()
    {
        var items = Selected;
        StartButton.IsEnabled = !_busy && items.Any(t => t.StartCommand.CanExecute(null));
        PauseButton.IsEnabled = !_busy && items.Any(t => t.PauseCommand.CanExecute(null));
        FolderButton.IsEnabled = items.Length == 1 && items[0].OpenFolderCommand.CanExecute(null);
        DetailsButton.IsEnabled = items.Length > 0;
        MoreItem.IsEnabled = items.Length == 1;
        RemoveItem.IsEnabled = !_busy && items.Length > 0;
        RetryItem.IsEnabled = items.Any(t => t.CanRetry);
    }

    private void Mark_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not CheckBox { DataContext: TorrentItemViewModel item } box) return;
        if (box.IsChecked == true && !TorrentList.SelectedItems.Contains(item)) TorrentList.SelectedItems.Add(item);
        else if (box.IsChecked != true) TorrentList.SelectedItems.Remove(item);
    }

    private void UpdateGraph(bool visible) => Chart.SetActive(visible && !_state.PanelClosed && _state.SelectedIds.Count == 1);

    private void LayoutChanged(object sender, SizeChangedEventArgs args) => ApplyLayout();
    private void ApplyLayout()
    {
        if (Side is null || Body.ActualWidth <= 0) return;
        LayoutRoot.Padding = ActualWidth < 900 ? new Thickness(10,0,10,10) : new Thickness(14,0,14,14);
        _docked = ActualWidth >= 1200;
        bool visible = !_state.PanelClosed && _state.SelectedIds.Count > 0;
        Side.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateGraph(_visibility.IsVisible);
        Side.Width = WorkspaceState.Limit(Body.ActualWidth - 4, _docked, _state.PreferredWidth) + 12;
        ListArea.Margin = new Thickness(0, 0, visible && _docked ? Side.Width + 4 : 0, 0);
        ActionHost.Margin = new Thickness(0, 0, visible && !_docked ? Side.Width + 4 : 0, 0);
        double available = Body.ActualWidth - ListArea.Margin.Right - ActionHost.Margin.Right;
        ActionsBar.DefaultLabelPosition = available < 540 ? CommandBarDefaultLabelPosition.Collapsed : CommandBarDefaultLabelPosition.Right;
    }

    private void ResizePanel(double delta)
    {
        _state.Resize(Body.ActualWidth - 4, _docked, delta);
        ApplyLayout();
    }

    private uint? _dragPointer;
    private double _dragStart, _startWidth;
    private void BeginResize(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Body);
        if (!point.Properties.IsLeftButtonPressed || _dragPointer is not null) return;
        _dragPointer = point.PointerId;
        _dragStart = point.Position.X;
        _startWidth = Side.ActualWidth - 12;
    }

    private void ContinueResize(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Body);
        if (_dragPointer != point.PointerId || !point.Properties.IsLeftButtonPressed) return;
        _state.RestoreWidth(WorkspaceState.Limit(Body.ActualWidth - 4, _docked, _startWidth + _dragStart - point.Position.X));
        ApplyLayout();
    }

    private void Splitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragPointer = null;
        SaveWidth();
    }
    private void Splitter_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
        e.Handled = true;
        ResizePanel(e.Key == VirtualKey.Left ? -8 : 8);
        SaveWidth();
    }

    private void SaveWidth()
    {
        try
        {
            File.WriteAllText(_widthPath, _state.PreferredWidth.ToString(CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ViewModel.StatusText = "Не удалось сохранить ширину панели";
        }
    }

    private void Splitter_Enter(object sender, PointerRoutedEventArgs e)
    {
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        Splitter.Background = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["TransferDown"];
    }

    private void Splitter_Exit(object sender, PointerRoutedEventArgs e)
    {
        ProtectedCursor = null;
        Splitter.Background = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["WorkspaceBorder"];
    }

    private void ClosePanel_Click(object sender, RoutedEventArgs args) { _state.PanelClosed = true; ApplyLayout(); }
    private void Details_Click(object sender, RoutedEventArgs args) { _state.PanelClosed = false; ApplyLayout(); }
    private void More_Click(object sender, RoutedEventArgs args)
    {
        if (ViewModel.SelectedTorrent is { } item) Frame.Navigate(typeof(TorrentDetailsPage), item);
    }

    private void DoubleTappedItem(object sender, DoubleTappedRoutedEventArgs args)
    {
        if (args.OriginalSource is FrameworkElement { DataContext: TorrentItemViewModel }) More_Click(sender, args);
    }

    private void RightTappedItem(object sender, RightTappedRoutedEventArgs args)
    {
        if (args.OriginalSource is not FrameworkElement { DataContext: TorrentItemViewModel item }) return;
        if (!TorrentList.SelectedItems.Contains(item)) TorrentList.SelectedItem = item;
        var menu = new MenuFlyout();
        void Add(string title, RoutedEventHandler handler, AppBarButton action)
        {
            var command = new MenuFlyoutItem { Text = title, IsEnabled = action.IsEnabled, Icon = new FontIcon { Glyph = ((FontIcon)action.Icon).Glyph } };
            command.Click += handler;
            menu.Items.Add(command);
        }
        Add("Старт", Start_Click, StartButton);
        Add("Пауза", Pause_Click, PauseButton);
        Add("Открыть папку", Folder_Click, FolderButton);
        Add("Подробнее", More_Click, MoreItem);
        Add("Повторить", Retry_Click, RetryItem);
        Add("Удаление…", Remove_Click, RemoveItem);
        menu.ShowAt(TorrentList, args.GetPosition(TorrentList));
        args.Handled = true;
    }

    private async Task ChangeRunningAsync(bool start)
    {
        if (_busy) return;
        _busy = true;
        UpdateButtons();
        try
        {
            foreach (var item in Selected)
            {
                var command = start ? item.StartCommand : item.PauseCommand;
                if (command.CanExecute(null)) await command.ExecuteAsync(null);
            }
        }
        finally { _busy = false; UpdateButtons(); }
    }

    private async void Start_Click(object sender, RoutedEventArgs args) => await ChangeRunningAsync(true);
    private async void Pause_Click(object sender, RoutedEventArgs args) => await ChangeRunningAsync(false);
    private void Folder_Click(object sender, RoutedEventArgs args) => ViewModel.SelectedTorrent?.OpenFolderCommand.Execute(null);
    private void Retry_Click(object sender, RoutedEventArgs args)
    {
        foreach (var t in Selected.Where(t => t.CanRetry)) t.RetryCommand.Execute(null);
    }

    private async void Remove_Click(object sender, RoutedEventArgs args)
    {
        var targets = Selected;
        if (_busy || targets.Length == 0) return;
        _busy = true;
        UpdateButtons();
        try
        {
            var deletion = DesktopServices.GetService<ITorrentContentDeletion>();
            var target = targets.Length == 1 ? targets[0] : null;
            TorrentContentDeletionReport? report = null;
            string? reportError = null;
            if (target is not null)
            {
                try { report = await deletion.GetReportAsync(target.Id); }
                catch (Exception ex) { reportError = ex.Message; }
            }
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "Удаление раздачи",
                Content = new TextBlock
                {
                    Text = (targets.Length == 1 ? targets[0].Name : $"Выбрано {targets.Length}") +
                        "\nПри удалении из списка скачанные файлы останутся на диске." +
                        (reportError is null ? "" : "\nОтчёт об удалении недоступен. " + reportError),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = "Убрать из списка", CloseButtonText = "Отмена", DefaultButton = ContentDialogButton.Close,
                SecondaryButtonText = target is null || reportError is not null ? ""
                    : report is null ? "Удалить с содержимым…" : "Отчёт об удалении"
            };
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.Primary)
            {
                foreach (var item in targets.Where(t => ViewModel.Torrents.Contains(t)))
                    await item.RemoveCommand.ExecuteAsync(null);
            }
            else if (choice == ContentDialogResult.Secondary && target is not null)
            {
                if (report is null)
                {
                    var root = XamlRoot;
                    var owner = DesktopServices.GetService<IAppShellLifecycle>().CurrentWindow;
                    var preview = await Task.Run(() => deletion.PrepareAsync(target.Id));
                    if (XamlRoot != root || owner is null || !ViewModel.Torrents.Contains(target)) return;
                    var paths = preview.Items.Select(file => (file.Path, file.Length)).ToArray();
                    if (!await DeleteTorrentFilesDialog.ConfirmAsync(owner, root, target.Name, paths)) return;
                    report = await Task.Run(() => deletion.ConfirmAsync(preview.Token));
                }
                await ShowDeletionReportAsync(report);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (XamlRoot is { } root)
            {
                var error = new ContentDialog
                {
                    XamlRoot = root, Title = "Удаление недоступно", Content = new TextBlock
                    { Text = ex.Message, TextWrapping = TextWrapping.Wrap }, CloseButtonText = "Закрыть"
                };
                await error.ShowAsync();
            }
        }
        finally { _busy = false; UpdateButtons(); }
    }

    private async Task ShowDeletionReportAsync(TorrentContentDeletionReport report)
    {
        if (XamlRoot is not { } root) return;
        var removed = report.Files.Count(file => file.State == TorrentContentDeletionFileState.Removed);
        var details = string.Join("\n\n", report.Files.Select(file => $"{file.Path}\n{file.State switch
        {
            TorrentContentDeletionFileState.Removed => "Удалён",
            TorrentContentDeletionFileState.Failed => file.Error ?? "Не удалось удалить",
            _ => "Удаление не подтверждено"
        }}"));
        var heading = new TextBlock
        {
            Text = $"Удалено файлов: {removed} из {report.Files.Count}." + (report.Error is { } error ? "\n" + error : ""),
            TextWrapping = TextWrapping.Wrap
        };
        var list = new ScrollViewer { MaxHeight = 240, Content = new TextBlock { Text = details, TextWrapping = TextWrapping.Wrap } };
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = "Результат удаления", CloseButtonText = "Закрыть",
            Content = new StackPanel { Spacing = 12, Children = { heading, list } }
        };
        await dialog.ShowAsync();
    }

    public void ShowAddMenu()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            var menu = new MenuFlyout();
            menu.Items.Add(new MenuFlyoutItem { Text = "Выбрать файл .torrent", Command = ViewModel.PickTorrentCommand });
            var magnet = new MenuFlyoutItem { Text = "Magnet-ссылка" };
            magnet.Click += Magnet_Click;
            menu.Items.Add(magnet);
            menu.ShowAt(AddButton);
        });
    }

    private void Add_Click(object sender, RoutedEventArgs args) => ShowAddMenu();
    private async void Magnet_Click(object sender, RoutedEventArgs args)
    {
        var box = new Microsoft.UI.Xaml.Controls.TextBox { PlaceholderText = "magnet:?xt=…", AcceptsReturn = false };
        var dialog = new ContentDialog { XamlRoot = XamlRoot, Title = "Добавить magnet-ссылку", Content = box,
            PrimaryButtonText = "Далее", CloseButtonText = "Отмена", IsPrimaryButtonEnabled = false };
        box.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = box.Text.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ViewModel.AddMagnet(box.Text.Trim(), default);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        var deferral = e.GetDeferral();
        try
        {
            var paths = (await e.DataView.GetStorageItemsAsync()).OfType<Windows.Storage.StorageFile>()
                .Where(f => f.FileType.Equals(".torrent", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).ToArray();
            foreach (var path in paths) await ViewModel.AddTorrentFileAsync(path, default);
        }
        catch (Exception ex) { ViewModel.StatusText = $"Не удалось прочитать файл: {ex.Message}"; }
        finally { deferral.Complete(); }
    }
}
