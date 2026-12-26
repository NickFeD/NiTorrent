using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using VirtualKey = Windows.System.VirtualKey;

namespace NiTorrent.App.Views.Torrents;

internal sealed partial class DeleteTorrentFilesDialog : ContentDialog
{
    private const int HoldMilliseconds = 1500;
    private const int LeftMouseButton = 0x01;
    private const int RightMouseButton = 0x02;
    private const int SwapMouseButtons = 23;
    private readonly ContentPresenter _holdHost = new();
    private HoldToConfirm _hold;
    private bool _confirmedByHold;
    private bool _explicitStep;
    private bool _closing;

    private DeleteTorrentFilesDialog(XamlRoot root, string torrentName, IReadOnlyList<(string Path, long Length)> files)
    {
        XamlRoot = root;
        Title = "Удалить файлы с диска?";
        CloseButtonText = "Отмена";
        DefaultButton = ContentDialogButton.Close;
        IsPrimaryButtonEnabled = false;
        _hold = CreateHoldButton();
        _holdHost.Content = _hold;

        var instructions = new TextBlock
        {
            Text = $"Файлы раздачи «{torrentName}» будут удалены безвозвратно.",
            TextWrapping = TextWrapping.Wrap
        };
        var entries = new TextBlock
        {
            Text = string.Join("\n\n", files.Select(file =>
                $"{file.Path}\n{file.Length.ToString("N0", CultureInfo.CurrentCulture)} байт")),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var list = new ScrollViewer { Content = entries, MaxHeight = 240 };
        AutomationProperties.SetName(list, "Пути и размеры файлов для удаления");

        var withoutHold = new Button { Content = "Удалить без удержания…" };
        withoutHold.Click += (_, _) =>
        {
            if (_closing || !FocusCancel()) return;
            _explicitStep = true;
            StopHold();
            _holdHost.Visibility = Visibility.Collapsed;
            withoutHold.Visibility = Visibility.Collapsed;
            Title = "Подтвердить безвозвратное удаление?";
            PrimaryButtonText = "Удалить файлы";
            IsPrimaryButtonEnabled = true;
        };

        Content = new StackPanel { Spacing = 12, Children = { instructions, list, _holdHost, withoutHold } };
        Opened += (_, _) => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!_closing) FocusCancel();
        });
        Closing += (_, _) =>
        {
            _closing = true;
            StopHold();
        };
    }

    private HoldToConfirm CreateHoldButton()
    {
        var button = new HoldToConfirm
        {
            Label = "Удерживайте 1,5 с для удаления",
            Duration = HoldMilliseconds,
            IsAnimationEnabled = true,
            Kind = HoldToConfirmKind.Destructive
        };
        AutomationProperties.SetName(button, button.Label);
        long? holdStarted = null;
        uint? pointerId = null;
        VirtualKey? holdKey = null;
        int? physicalKey = null;
        var refreshQueued = false;

        // DevWinUI may retain part of the previous fill while its release animation runs.
        // Give the next gesture a fresh control, using an independent elapsed-time check for confirmation.
        void RefreshAfterInput()
        {
            if (refreshQueued) return;
            refreshQueued = true;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () =>
            {
                if (_closing || _explicitStep || !ReferenceEquals(_hold, button)) return;
                var restoreFocus = button.FocusState != FocusState.Unfocused;
                _hold = CreateHoldButton();
                _holdHost.Content = _hold;
                if (restoreFocus) _hold.Focus(FocusState.Programmatic);
            });
        }

        button.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            if (refreshQueued) holdStarted = null;
            else if (args.Handled && holdStarted is null &&
                button.PointerCaptures?.Any(pointer => pointer.PointerId == args.Pointer.PointerId) == true)
            {
                pointerId = args.Pointer.PointerId;
                if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
                    physicalKey = GetSystemMetrics(SwapMouseButtons) == 0 ? LeftMouseButton : RightMouseButton;
                holdStarted = Stopwatch.GetTimestamp();
            }
        }), true);
        void PointerEnded(object sender, PointerRoutedEventArgs args)
        {
            if (pointerId != args.Pointer.PointerId) return;
            holdStarted = null;
            RefreshAfterInput();
        }
        button.AddHandler(PointerReleasedEvent, new PointerEventHandler(PointerEnded), true);
        button.AddHandler(PointerCanceledEvent, new PointerEventHandler(PointerEnded), true);
        button.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, args) =>
        {
            // The control releases capture as part of successful confirmation too.
            if (pointerId == args.Pointer.PointerId) RefreshAfterInput();
        }), true);
        button.AddHandler(KeyDownEvent, new KeyEventHandler((_, args) =>
        {
            if (!args.Handled || args.KeyStatus.WasKeyDown ||
                args.Key is not (VirtualKey.Enter or VirtualKey.Space or VirtualKey.GamepadA)) return;
            if (refreshQueued) holdStarted = null;
            else if (holdStarted is null)
            {
                holdKey = args.Key;
                if (args.Key is VirtualKey.Enter or VirtualKey.Space) physicalKey = (int)args.Key;
                holdStarted = Stopwatch.GetTimestamp();
            }
        }), true);
        button.AddHandler(KeyUpEvent, new KeyEventHandler((_, args) =>
        {
            if (holdKey != args.Key) return;
            holdStarted = null;
            RefreshAfterInput();
        }), true);
        button.LostFocus += (_, _) =>
        {
            if (holdStarted is null) return;
            holdStarted = null;
            RefreshAfterInput();
        };
        button.Confirm += (_, _) =>
        {
            if (_closing || _explicitStep || !ReferenceEquals(_hold, button)) return;
            if (holdStarted is not { } start || Stopwatch.GetElapsedTime(start).TotalMilliseconds < HoldMilliseconds ||
                (physicalKey is { } key && GetAsyncKeyState(key) >= 0))
            {
                RefreshAfterInput();
                return;
            }
            _confirmedByHold = true;
            Hide();
        };
        return button;
    }

    [LibraryImport("user32.dll")]
    private static partial short GetAsyncKeyState(int virtualKey);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    internal static async Task<bool> ConfirmAsync(Window owner, XamlRoot xamlRoot, string torrentName,
        IReadOnlyList<(string Path, long Length)> files, CancellationToken ct = default)
    {
        if (files.Count == 0 || ct.IsCancellationRequested || owner.Content?.XamlRoot != xamlRoot) return false;

        var dialog = new DeleteTorrentFilesDialog(xamlRoot, torrentName, files);
        var dispatcher = owner.DispatcherQueue;
        var appWindow = owner.AppWindow;

        void OnDeactivated(object sender, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated) dialog.Cancel();
        }
        void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args) => dialog.Cancel();

        owner.Activated += OnDeactivated;
        appWindow.Closing += OnWindowClosing;
        try
        {
            var showing = dialog.ShowAsync();
            using var registration = ct.Register(() => dispatcher.TryEnqueue(dialog.Cancel));
            var result = await showing;
            return !ct.IsCancellationRequested && (dialog._confirmedByHold ||
                (dialog._explicitStep && result == ContentDialogResult.Primary));
        }
        finally
        {
            owner.Activated -= OnDeactivated;
            appWindow.Closing -= OnWindowClosing;
            dialog._closing = true;
            dialog.StopHold();
        }
    }

    private bool FocusCancel() => GetTemplateChild("CloseButton") is Button close && close.Focus(FocusState.Programmatic);

    private void StopHold()
    {
        // IsEnabled stops the current hold. Reset clears the confirmed state.
        _hold.IsEnabled = false;
        _hold.Reset();
    }

    private void Cancel()
    {
        if (_closing) return;
        _confirmedByHold = false;
        _explicitStep = false;
        _closing = true;
        StopHold();
        Hide();
    }
}
