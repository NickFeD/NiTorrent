namespace NiTorrent.App.Services.AppLifecycle;

public interface INiTorrentApplication
{
    Task StartAsync(CancellationToken cancellationToken);

    Task ShutdownAsync(AppShutdownReason reason, CancellationToken cancellationToken);
}
