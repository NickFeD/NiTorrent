using H.NotifyIcon.Core;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using System.Runtime.InteropServices;
using NiTorrent.Torrents.Contracts;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Presentation.Tray;
using NativeTrayIcon = H.NotifyIcon.Core.TrayIcon;

namespace NiTorrent.App.Services;

// Core avoids the WinUI wrapper's automatic recovery and automatic Efficiency Mode.
public sealed partial class TrayService(IUiDispatcher ui, ITorrentObservations observations,
    ITorrentsModule bulkCommands, IThemeService themeService, ILogger<TrayService> logger) : ITrayService
{
    private static readonly Guid IconId = new("0c9992d3-3388-4aef-a055-75c8e4773ce6");
    private NativeTrayIcon? _tray;
    private System.Drawing.Icon? _icon;
    private readonly CancellationTokenSource _stopping = new();
    private bool _bulkBusy;
    private FluentTrayMenu? _menu;
    private TrayActivityWindow? _activity;
    private IDisposable? _activityObservation;
    private readonly SpeedHistory _history = new();
    private readonly TrayActivityState _activityState = new();
    private readonly TrayClickSequence _clicks = new();
    private DispatcherQueueTimer? _clickTimer;
    private System.Drawing.Point _clickPosition;
    private bool _disposed;
    private IDisposable? _observation;
    private int _observationVersion;
    private TorrentObservationSnapshot? _snapshot;
    public event Action? OpenRequested;
    public event Func<Task>? ExitRequested;
    public event Action? RecoveryRequested;
    public event Action<int>? BulkFailed;
    public event Action<TrayNavigationTarget>? NavigationRequested;

    public void Show()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Hide();
        try
        {
            _icon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
            _tray = new NativeTrayIcon(IconId) { Icon = _icon.Handle, ToolTip = BuildTooltip() };
            _tray.MessageWindow.MouseEventReceived += OnMouseEvent;
            _tray.MessageWindow.KeyboardEventReceived += OnKeyboardEvent;
            _tray.MessageWindow.TaskbarCreated += OnTaskbarCreated;
            _tray.Create();
            if (!_tray.IsCreated) throw new InvalidOperationException("Tray registration did not complete.");
            var version = ++_observationVersion;
            _observation = observations.Observe(new(TorrentObservationKind.Summary),
                (snapshot, ct) => OnStatusesChanged(snapshot, version, ct));
            logger.LogInformation("[Tray] Icon registered");
        }
        catch { Hide(); throw; }
    }

    public void Hide()
    {
        CancelPendingClick();
        HideActivity();
        var menu = _menu;
        _menu = null;
        try { menu?.Dispose(); }
        catch (Exception ex) { logger.LogWarning(ex, "[Tray] Menu cleanup failed"); }
        ++_observationVersion;
        _observation?.Dispose();
        _observation = null;
        _snapshot = null;
        var tray = _tray;
        _tray = null;
        if (tray is not null)
        {
            tray.MessageWindow.MouseEventReceived -= OnMouseEvent;
            tray.MessageWindow.KeyboardEventReceived -= OnKeyboardEvent;
            tray.MessageWindow.TaskbarCreated -= OnTaskbarCreated;
            // Create may fail after NIM_ADD but before IsCreated. Delete even in that case.
            try { _ = NativeTrayCleanup.Delete(IconId); }
            catch (Exception ex) { logger.LogWarning(ex, "[Tray] Icon removal failed"); }
            try { tray.Dispose(); }
            catch (Exception ex) { logger.LogWarning(ex, "[Tray] Message window cleanup failed"); }
        }
        _icon?.Dispose();
        _icon = null;
    }

    private void OnTaskbarCreated(object? sender, EventArgs args)
    {
        var tray = _tray;
        // Never destroy a native window from within its own message callback.
        ui.TryEnqueue(() =>
        {
            if (tray is null || tray != _tray || _disposed) return;
            Hide();
            RecoveryRequested?.Invoke();
        });
    }

    private void OnMouseEvent(object? sender, MessageWindow.MouseEventReceivedEventArgs args)
    {
        var tray = _tray;
        var position = args.Point;
        var mouseEvent = args.MouseEvent;
        ui.TryEnqueue(() =>
        {
            if (tray is null || tray != _tray || _disposed) return;
            switch (mouseEvent)
            {
                case MouseEvent.IconLeftMouseDown:
                    _clicks.Press();
                    break;
                case MouseEvent.IconLeftMouseUp:
                    var delay = GetDoubleClickTime();
                    if (_clicks.Release(Environment.TickCount64, delay))
                    {
                        _clickPosition = position;
                        ArmClickTimer(delay);
                    }
                    break;
                case MouseEvent.IconLeftDoubleClick:
                    _clickTimer?.Stop();
                    _clicks.DoubleClick();
                    OpenRequested?.Invoke();
                    break;
                case MouseEvent.IconRightMouseUp:
                    CancelPendingClick();
                    ShowMenuSafely(position);
                    break;
            }
        });
    }

    private void OnKeyboardEvent(object? sender, MessageWindow.KeyboardEventReceivedEventArgs args)
    {
        var tray = _tray;
        var position = args.Point;
        var keyboardEvent = args.KeyboardEvent;
        ui.TryEnqueue(() =>
        {
            if (tray is null || tray != _tray || _disposed) return;
            CancelPendingClick();
            if (keyboardEvent == KeyboardEvent.ContextMenu) ShowMenuSafely(position);
            else if (keyboardEvent == KeyboardEvent.KeySelect) OpenRequested?.Invoke();
        });
    }

    private void ArmClickTimer(long milliseconds)
    {
        if (_clickTimer is null)
        {
            _clickTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _clickTimer.IsRepeating = false;
            _clickTimer.Tick += OnClickTimer;
        }
        _clickTimer.Stop();
        _clickTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds));
        _clickTimer.Start();
    }

    private void OnClickTimer(DispatcherQueueTimer sender, object args)
    {
        if (_tray is null || _disposed || _clicks.Remaining(Environment.TickCount64) is not { } remaining) return;
        if (remaining > 0) { ArmClickTimer(remaining); return; }
        CancelPendingClick();
        ShowActivitySafely(_clickPosition);
    }

    private void CancelPendingClick()
    {
        _clickTimer?.Stop();
        _clicks.Reset();
    }

    private string SpeedText()
    {
        return _snapshot?.Connection switch
        {
            TorrentConnectionState.Connected => $"↓ {SizeFormatter.FormatSpeed(_snapshot.DownloadSpeed)}    ↑ {SizeFormatter.FormatSpeed(_snapshot.UploadSpeed)}",
            TorrentConnectionState.Disconnected => "Связь с движком потеряна",
            _ => "Ожидание движка…"
        };
    }
    private string BuildTooltip() => $"NiTorrent • {SpeedText()}";
    private Task OnStatusesChanged(TorrentObservationSnapshot snapshot, int version, CancellationToken ct)
    {
        return ui.EnqueueAsync(() =>
        {
            if (_tray is not { } tray || version != _observationVersion) return;
            _snapshot = snapshot;
            if (snapshot.Connection == TorrentConnectionState.Connected)
                _history.Add(SpeedHistory.Now, snapshot.DownloadSpeed, snapshot.UploadSpeed);
            try { tray.UpdateToolTip(BuildTooltip()); }
            catch (Exception ex) { logger.LogWarning(ex, "[Tray] Tooltip update failed"); }
            _menu?.Update(SpeedText(), _bulkBusy);
            UpdateActivitySpeeds();
        }, ct);
    }

    private void UpdateActivitySpeeds()
    {
        var live = _snapshot is { Connection: TorrentConnectionState.Connected } ? _snapshot : null;
        _activity?.UpdateSpeeds(live?.DownloadSpeed, live?.UploadSpeed, themeService.ActualTheme);
    }

    private void ShowActivitySafely(System.Drawing.Point anchor)
    {
        if (_tray is null || _disposed) return;
        try
        {
            _menu?.Hide();
            if (_activity is not { } activity)
            {
                activity = new TrayActivityWindow(_history);
                _activity = activity;
                activity.OpenRequested += () => OpenRequested?.Invoke();
                activity.AddRequested += () => NavigationRequested?.Invoke(TrayNavigationTarget.Add);
                activity.BulkRequested += running => _ = RunBulkAsync(running);
                activity.DismissRequested += () => ui.TryEnqueue(() => { if (_activity == activity) HideActivity(); });
                _activityObservation = observations.Observe(new(TorrentObservationKind.Collection),
                    (snapshot, ct) => OnActivityChanged(activity, snapshot, ct));
            }
            UpdateActivitySpeeds();
            activity.SetBusy(_bulkBusy);
            activity.ShowAt(anchor, themeService.ActualTheme);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Tray] Activity window failed");
            HideActivity();
            OpenRequested?.Invoke();
        }
    }

    private async Task OnActivityChanged(TrayActivityWindow activity, TorrentObservationSnapshot snapshot, CancellationToken ct)
    {
        try
        {
            var items = await bulkCommands.GetAllAsync(ct).ConfigureAwait(false);
            await ui.EnqueueAsync(() =>
            {
                if (_activity == activity) activity.UpdateActivity(_activityState.Update(items, snapshot));
            }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[Tray] Activity collection failed");
            await ui.EnqueueAsync(() =>
            {
                if (_activity == activity) activity.UpdateActivity(new([], null, false, false, "Не удалось обновить список"));
            }, ct).ConfigureAwait(false);
        }
    }

    private void HideActivity()
    {
        var activity = _activity;
        _activity = null;
        _activityObservation?.Dispose();
        _activityObservation = null;
        try { activity?.Dispose(); }
        catch (Exception ex) { logger.LogWarning(ex, "[Tray] Activity window cleanup failed"); }
    }

    private void ShowMenuSafely(System.Drawing.Point position)
    {
        if (_tray is null || _disposed) return;
        try
        {
            HideActivity();
            _menu ??= new FluentTrayMenu(() => OpenRequested?.Invoke(),
                () => NavigationRequested?.Invoke(TrayNavigationTarget.Add), () => _ = RunBulkAsync(false),
                () => _ = RunBulkAsync(true), () => NavigationRequested?.Invoke(TrayNavigationTarget.Settings),
                () => _ = ExitSafelyAsync(), OnMenuFailed);
            _menu.Show(position, themeService.ActualTheme, SpeedText(), _bulkBusy);
        }
        catch (Exception ex) { OnMenuFailed(ex); }
    }

    private void OnMenuFailed(Exception ex)
    {
        logger.LogError(ex, "[Tray] Fluent menu failed");
        _menu?.Dispose();
        _menu = null;
        OpenRequested?.Invoke();
    }

    private async Task RunBulkAsync(bool running)
    {
        if (_bulkBusy || _disposed) return;
        _bulkBusy = true;
        RefreshBulkControls();
        var ct = _stopping.Token;
        try
        {
            var result = await bulkCommands.SetAllAsync(running, ct);
            if (!ct.IsCancellationRequested && result.Failed.Count > 0) BulkFailed?.Invoke(result.Failed.Count);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Tray] Bulk command failed");
            if (!ct.IsCancellationRequested) BulkFailed?.Invoke(-1);
        }
        finally { _bulkBusy = false; RefreshBulkControls(); logger.LogInformation("[Tray] Bulk command finished"); }
    }

    private void RefreshBulkControls()
    {
        _menu?.Update(SpeedText(), _bulkBusy);
        _activity?.SetBusy(_bulkBusy);
    }

    private async Task ExitSafelyAsync()
    {
        try { if (ExitRequested is { } exit) await exit(); }
        catch (Exception ex) { logger.LogError(ex, "[Tray] Exit failed"); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping.Cancel();
        Hide();
        if (_clickTimer is not null) _clickTimer.Tick -= OnClickTimer;
        _stopping.Dispose();
    }

    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();
}
