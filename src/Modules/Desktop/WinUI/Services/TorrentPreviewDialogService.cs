using NiTorrent.App.Services.AppLifecycle;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Application.Torrents;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.App.Services;

public sealed class TorrentPreviewDialogService(ITorrentsModule torrents, IAppShellLifecycle shell) : ITorrentPreviewService
{
    private readonly SemaphoreSlim _queue = new(1, 1);

    public async Task<TorrentPreviewDialogResult?> ShowAsync(TorrentSource source, CancellationToken ct)
    {
        await _queue.WaitAsync(ct);
        try
        {
            var owner = shell.CurrentWindow ?? throw new InvalidOperationException("Главное окно недоступно.");
            var view = new TorrentPreviewWindow(new TorrentPreviewViewModel(token => torrents.PreviewAsync(source, token)));
            return await view.ShowAsync(owner, ct);
        }
        finally { _queue.Release(); }
    }
}
