using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppLifecycle;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NiTorrent.Application.Common;
using NiTorrent.Presentation.Abstractions;
using Windows.ApplicationModel.Activation;
using Windows.Storage;

namespace NiTorrent.App.Services.AppLifecycle;

public sealed partial class AppActivationService : IAppActivationService
{
    private readonly IDialogService _dialogService;
    private readonly ILogger<AppActivationService> _logger;
    private readonly IAppShellLifecycle _shellLifecycle;

    public AppActivationService(
        IDialogService dialogService,
        ILogger<AppActivationService> logger,
        IAppShellLifecycle shellLifecycle)
    {
        _dialogService = dialogService;
        _logger = logger;
        _shellLifecycle = shellLifecycle;
    }

    public async Task HandleAsync(AppActivationArguments args, CancellationToken cancellationToken)
    {
        try
        {
            await HandleCoreAsync(args, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File activation handling failed");

            try
            {
                await _dialogService.ShowTextAsync("Не удалось открыть торрент-файл",
                    UserErrorMapper.ToMessage(ex, "Не удалось открыть торрент-файл."), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception dialogEx)
            {
                _logger.LogWarning(dialogEx, "Failed to show file activation error dialog");
            }
        }
    }

    private async Task HandleCoreAsync(AppActivationArguments args, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var activationItems = ExtractActivationItems(args);

        await _shellLifecycle.ShowAsync().ConfigureAwait(false);

        if (activationItems.Count == 0)
            return;

        foreach (var item in activationItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                await _shellLifecycle.OpenMagnetLinkAsync(item, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (Path.GetExtension(item).Equals(".torrent", StringComparison.OrdinalIgnoreCase))
            {
                await _shellLifecycle.OpenTorrentFileAsync(item, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static List<string> ExtractActivationItems(AppActivationArguments args)
    {
        var result = new List<string>();

        if (args.Kind == ExtendedActivationKind.File &&
            args.Data is IFileActivatedEventArgs fileArgs)
        {
            foreach (var item in fileArgs.Files)
            {
                if (item is StorageFile file &&
                    file.FileType.Equals(".torrent", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(file.Path);
                }
            }

            return result;
        }

        if (args.Kind != ExtendedActivationKind.Launch ||
            args.Data is not ILaunchActivatedEventArgs launchArgs ||
            string.IsNullOrWhiteSpace(launchArgs.Arguments))
        {
            return result;
        }

        // The Windows App SDK Launch payload contains the full command line, including the executable.
        // The packaged Windows Launch payload has arguments only. Provide argv[0] in that case.
        var commandLine = RuntimeHelper.IsPackaged() ? $"app {launchArgs.Arguments}" : launchArgs.Arguments;
        var argv = CommandLineToArgvW(commandLine, out var argc);
        if (argv == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastPInvokeError());

        try
        {
            for (var i = 1; i < argc; i++)
            {
                var value = Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size));
                if (value is not null && IsTorrentActivationArgument(value))
                    result.Add(value);
            }
        }
        finally
        {
            LocalFree(argv);
        }

        return result;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial IntPtr CommandLineToArgvW(string commandLine, out int argc);

    [LibraryImport("kernel32.dll")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvStdcall)])]
    private static partial IntPtr LocalFree(IntPtr memory);

    private static bool IsTorrentActivationArgument(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        if (value.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            return true;

        return Path.GetExtension(value).Equals(".torrent", StringComparison.OrdinalIgnoreCase);
    }
}
