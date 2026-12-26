using System.Runtime.InteropServices;
using H.NotifyIcon.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Input;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Presentation.Tray;
using Windows.Graphics;
using WinRT.Interop;

namespace NiTorrent.App.Services;

public sealed partial class TrayActivityWindow : Window, IDisposable
{
    private TrayActivitySnapshot? _activity;
    private bool _busy;
    private bool _hasActivated;
    private bool _disposed;

    internal event Action? DismissRequested;
    internal event Action? OpenRequested;
    internal event Action? AddRequested;
    internal event Action<bool>? BulkRequested;

    internal TrayActivityWindow(SpeedHistory history)
    {
        InitializeComponent();
        Title = "Активность NiTorrent";
        try
        {
            NativeTrayWindow.HideFromTaskbar(WindowNative.GetWindowHandle(this));
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(true, false);
                presenter.IsResizable = false;
                presenter.IsMinimizable = false;
                presenter.IsMaximizable = false;
                presenter.IsAlwaysOnTop = true;
            }
            Graph.SetHistory(history);
            Activated += OnActivated;
            AppWindow.Closing += OnClosing;
        }
        catch { Close(); throw; }
    }

    internal void ShowAt(System.Drawing.Point anchor, ElementTheme theme)
    {
        Root.RequestedTheme = theme;
        var position = new PointInt32(unchecked((short)anchor.X), unchecked((short)anchor.Y));
        var area = DisplayArea.GetFromPoint(position, DisplayAreaFallback.Nearest).WorkArea;
        position.X = Math.Clamp(position.X, area.X, area.X + area.Width - 1);
        position.Y = Math.Clamp(position.Y, area.Y, area.Y + area.Height - 1);

        var handle = WindowNative.GetWindowHandle(this);
        AppWindow.Move(position);
        var scale = Math.Max(96, GetDpiForWindow(handle)) / 96d;
        var width = Math.Min(area.Width, (int)Math.Round(430 * scale));
        var height = Math.Min(area.Height, (int)Math.Round(712 * scale));
        var gap = (int)Math.Round(8 * scale);
        var x = Math.Clamp(position.X + gap - width, area.X, area.X + area.Width - width);
        var above = position.Y - area.Y;
        var below = area.Y + area.Height - position.Y;
        var y = above >= height + gap || above >= below ? position.Y - height - gap : position.Y + gap;
        y = Math.Clamp(y, area.Y, area.Y + area.Height - height);
        AppWindow.MoveAndResize(new(x, y, width, height));
        Activate();
        WindowUtilities.SetForegroundWindow(handle);
        DispatcherQueue.TryEnqueue(() => { if (!_disposed) CloseButton.Focus(FocusState.Programmatic); });
    }

    internal void UpdateSpeeds(long? download, long? upload, ElementTheme theme)
    {
        Root.RequestedTheme = theme;
        DownloadSpeed.Text = download.HasValue ? $"↓ {SizeFormatter.FormatSpeed(download.Value)}" : "↓ —";
        UploadSpeed.Text = upload.HasValue ? $"↑ {SizeFormatter.FormatSpeed(upload.Value)}" : "↑ —";
    }

    internal void UpdateActivity(TrayActivitySnapshot activity)
    {
        _activity = activity;
        Downloads.ItemsSource = activity.Downloads;
        var count = activity.Downloads.Count;
        DownloadsHeading.Text = count == 0 ? "Загрузка" : $"Загрузка · {count}";
        Downloads.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ListStatus.Text = activity.Message ?? "Нет текущих загрузок";
        ListStatus.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RecentlyCompleted.Text = activity.RecentlyCompleted ?? "Нет завершённых за время наблюдения";
        SetBusy(_busy);
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        BulkButton.Content = _activity?.ResumeAll == true ? "Продолжить всё" : "Пауза для всех";
        BulkButton.IsEnabled = !busy && _activity?.CanChangeAll == true;
    }

    private void Bulk_Click(object sender, RoutedEventArgs args)
    {
        if (!_busy && _activity is { CanChangeAll: true } activity) BulkRequested?.Invoke(activity.ResumeAll);
    }

    private void Dismiss_Click(object sender, RoutedEventArgs args) => DismissRequested?.Invoke();
    private void Open_Click(object sender, RoutedEventArgs args) => OpenRequested?.Invoke();
    private void Add_Click(object sender, RoutedEventArgs args) => AddRequested?.Invoke();

    private void Dismiss_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        DismissRequested?.Invoke();
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated) _hasActivated = true;
        else if (_hasActivated) DismissRequested?.Invoke();
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        DismissRequested?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Activated -= OnActivated;
        AppWindow.Closing -= OnClosing;
        Graph.SetHistory(null);
        Content = null;
        Close();
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint window);
}
