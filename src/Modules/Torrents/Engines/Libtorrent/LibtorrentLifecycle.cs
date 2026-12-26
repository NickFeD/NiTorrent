using NiTorrent.Application.Settings;
using NiTorrent.Application.Torrents.Abstract;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed class LibtorrentLifecycle(LibtorrentEngine engine, IEngineSettingsService settings) : ITorrentEngineLifecycle
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await engine.StartAsync(cancellationToken).ConfigureAwait(false);
        try { await settings.InitializeAsync(cancellationToken).ConfigureAwait(false); }
        catch { engine.DisposeRuntime(); throw; }
    }

    public Task StopAcceptingWorkAsync(CancellationToken cancellationToken) => engine.StopAcceptingWorkAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => engine.StopAsync(cancellationToken);
    public void DisposeRuntime() => engine.DisposeRuntime();
}
