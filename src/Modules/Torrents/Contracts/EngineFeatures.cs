namespace NiTorrent.Torrents.Contracts;

/// <summary>Stable product identity and description of a function provided by an engine adapter.</summary>
public sealed record EngineFeatureInfo(string Id, string Description);

public interface IEngineFeature
{
    EngineFeatureInfo Info { get; }
}

public interface ITorrentObservationFeature<TSnapshot> : IEngineFeature
{
    /// <summary>
    /// Independent lease; disposal requests cancellation of delivery, never of the torrent session.
    /// An in-flight callback may still complete and should honor its cancellation token.
    /// </summary>
    IDisposable Observe(Guid torrentId, Func<TSnapshot, CancellationToken, Task> observer);
}

/// <summary>
/// Features of the active adapter, stable for its lifetime. Null means unsupported;
/// waiting, empty data and temporary failures are reported by the observation.
/// Discovery never reads from or starts the engine.
/// </summary>
public interface IEngineFeatures
{
    ITorrentObservationFeature<TorrentPeersSnapshot>? Peers => null;
    ITorrentObservationFeature<TorrentTrackersSnapshot>? Trackers => null;
}
