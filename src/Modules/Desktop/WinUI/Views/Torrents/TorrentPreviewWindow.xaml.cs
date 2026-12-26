using Microsoft.UI.Windowing;
using NiTorrent.Domain.Torrents;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Presentation.Features.Torrents;
using Windows.UI;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentPreviewWindow : UserControl
{
    private const double WideLayoutWidth = 900;
    private ModalWindow? _dialog;
    private TorrentPreviewDialogResult? _result;
    private CancellationTokenSource? _reading;
    private bool _closed;
    private bool _wideLayout;
    public TorrentPreviewViewModel ViewModel { get; }

    public TorrentPreviewWindow(TorrentPreviewViewModel vm)
    {
        ViewModel = vm;
        InitializeComponent();
        ViewModel.PropertyChanged += OnChanged;
    }

    public async Task<TorrentPreviewDialogResult?> ShowAsync(Window owner, CancellationToken token)
    {
        var completion = new TaskCompletionSource<TorrentPreviewDialogResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (owner.Content is FrameworkElement root) RequestedTheme = root.ActualTheme;
        var dialog = new ModalWindow(WinRT.Interop.WindowNative.GetWindowHandle(owner))
        {
            Title = "Добавление торрента", Content = this
        };
        _dialog = dialog;
        dialog.Closed += (_, _) =>
        {
            _closed = true;
            _dialog = null;
            ViewModel.PropertyChanged -= OnChanged;
            _reading?.Cancel();
            ViewModel.Close();
            completion.TrySetResult(_result);
        };
        using var registration = token.Register(() => DispatcherQueue.TryEnqueue(() => _dialog?.Close()));
        try
        {
            ConfigureWindow(owner, dialog);
            dialog.Activate();
        }
        catch
        {
            dialog.Close();
            throw;
        }
        return await completion.Task;
    }

    private void ConfigureWindow(Window owner, ModalWindow dialog)
    {
        var area = DisplayArea.GetFromWindowId(owner.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        double scale = owner.Content.XamlRoot?.RasterizationScale ?? 1;
        if (dialog.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, true);
            presenter.IsResizable = true;
        }
        dialog.AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        dialog.ExtendsContentIntoTitleBar = true;
        dialog.SetTitleBar(AppTitleBar);
        dialog.AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        var manager = WinUIEx.WindowManager.Get(dialog);
        manager.MinWidth = Math.Min(540, area.Width / scale);
        manager.MinHeight = Math.Min(520, area.Height / scale);
        dialog.AppWindow.Resize(new Windows.Graphics.SizeInt32(Math.Min(area.Width, (int)Math.Round(720 * scale)),
            Math.Min(area.Height, (int)Math.Round(792 * scale))));
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanConfirm || _closed || _result is not null) return;
        _result = new TorrentPreviewDialogResult(ViewModel.GetFiles(), ViewModel.OutputFolder);
        _dialog?.Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _dialog?.Close();

    private void Root_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        var wide = args.NewSize.Width >= WideLayoutWidth;
        if (_wideLayout == wide) return;
        _wideLayout = wide;
        ParametersColumn.Width = wide ? new GridLength(320) : new GridLength(1, GridUnitType.Star);
        ContentsColumn.Width = wide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Root.ColumnSpacing = wide ? 16 : 0;
        Grid.SetColumn(Contents, wide ? 1 : 0);
        Grid.SetRow(Contents, wide ? 0 : 1);
        Grid.SetRowSpan(Contents, wide ? 2 : 1);
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_dialog is null) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(_dialog));
            var folder = await picker.PickSingleFolderAsync();
            if (!_closed && folder is not null) ViewModel.OutputFolder = folder.Path;
        }
        catch (Exception ex) { if (!_closed) Disk.Text = $"Не удалось выбрать папку. {ex.Message}"; }
    }

    private async void Root_Loaded(object sender, RoutedEventArgs e)
    {
        Root.Loaded -= Root_Loaded;
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private async void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_closed || !ViewModel.IsReady || e.PropertyName is not (nameof(ViewModel.SelectionSummary) or nameof(ViewModel.OutputFolder))) return;
        _reading?.Cancel();
        using var read = new CancellationTokenSource();
        _reading = read;
        var folder = ViewModel.OutputFolder;
        Disk.Text = "Проверка свободного места…";
        Space.Visibility = Visibility.Collapsed;
        try
        {
            await Task.Delay(200, read.Token);
            var files = ViewModel.GetFiles().Where(f => f.IsSelected).ToArray();
            var (capacity, free, required, existing) = await Task.Run(() => Estimate(folder, files, read.Token), read.Token);
            if (read.IsCancellationRequested) return;
            string Format(long value) => SizeFormatter.FormatBytes(value);
            const double gib = 1024d * 1024 * 1024;
            double unit = capacity >= gib * 1024 ? gib * 1024 : capacity >= gib ? gib : gib / 1024;
            Space.CenterLabel = unit > gib ? "ТиБ" : unit == gib ? "ГиБ" : "МиБ";
            Space.Data = new DonutChartDatum[]
            {
                new("Занято", (capacity - free) / unit, Color.FromArgb(255,126,141,156)),
                new("Для загрузки", Math.Min(required, free) / unit, Color.FromArgb(255,74,162,255)),
                new("Останется", Math.Max(0, free - required) / unit, Color.FromArgb(255,77,188,145))
            };
            Space.Visibility = Visibility.Visible;
            Disk.Text = $"Свободно {Format(free)} из {Format(capacity)} · потребуется ≈ {Format(required)}\n" +
                (free >= required ? $"Останется ≈ {Format(free - required)}" : $"Недостаточно места. Не хватает ≈ {Format(required - free)}") +
                (existing > 0 ? $"\nУчтены существующие файлы ({Format(existing)}). Содержимое проверит движок." : "");
        }
        catch (OperationCanceledException) when (read.IsCancellationRequested) { }
        catch (Exception) { if (!read.IsCancellationRequested) Disk.Text = "Не удалось оценить свободное место для этой папки."; }
        finally { if (_reading == read) _reading = null; }
    }

    private static (long Capacity, long Free, long Required, long Existing) Estimate(
        string folder, TorrentFileEntry[] files, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(folder)) throw new ArgumentException(nameof(folder));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        long existing = 0, selected = 0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            selected = checked(selected + file.SizeByte);
            var path = Path.GetFullPath(file.FullPath, root);
            string relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal)) continue;
            var info = new FileInfo(path);
            if (info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                existing += Math.Min(file.SizeByte, info.Length);
        }
        return (drive.TotalSize, drive.AvailableFreeSpace, selected - existing, existing);
    }
}
