using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NiTorrent.Application.Settings;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed class LibtorrentSettingsService(LibtorrentEngine engine, AppSettingsService settings,
    ILogger<LibtorrentSettingsService> logger) : IEngineSettingsService
{
    public EngineProfile ActiveProfile => EngineProfile.Libtorrent;

    public Task InitializeAsync(CancellationToken ct) => ApplySettingsAsync(settings.Current.Libtorrent, ct);

    public Task ApplySettingsAsync(TorrentEngineSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (settings is not LibtorrentSettings libtorrent)
            throw new ArgumentException("Libtorrent requires its own settings profile.", nameof(settings));
        engine.ApplySettings(new JsonObject
        {
            ["downloadRate"] = settings.MaximumDownloadRate,
            ["uploadRate"] = settings.MaximumUploadRate,
            ["connections"] = settings.MaximumConnections,
            ["openFiles"] = settings.MaximumOpenFiles,
            ["dht"] = settings.AllowDht,
            ["upnp"] = settings.AllowPortForwarding,
            ["lsd"] = settings.AllowLocalPeerDiscovery
        }, ct, settings.AutoSaveLoadFastResume, libtorrent.FastResumeIntervalMinutes);
        logger.LogInformation("Libtorrent settings applied.");
        return Task.CompletedTask;
    }
}
