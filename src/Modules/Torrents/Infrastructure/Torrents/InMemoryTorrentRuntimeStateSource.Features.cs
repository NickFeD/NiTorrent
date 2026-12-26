using Microsoft.Extensions.Logging;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Infrastructure.Torrents;

public sealed partial class InMemoryTorrentRuntimeStateSource
{
    private readonly ITorrentRuntimeStatusProvider provider;
    private readonly ILogger<InMemoryTorrentRuntimeStateSource> logger;

    private static readonly EngineFeatureInfo PeersInfo = new("torrent.peers.observe", "Наблюдение подключённых пиров без открытия соединений.");
    private static readonly EngineFeatureInfo TrackersInfo = new("torrent.trackers.observe", "Наблюдение состояния трекеров без announce и scrape запросов.");

    public ITorrentObservationFeature<TorrentPeersSnapshot>? Peers { get; }
    public ITorrentObservationFeature<TorrentTrackersSnapshot>? Trackers { get; }

    public InMemoryTorrentRuntimeStateSource(ITorrentRuntimeStatusProvider provider,
        ILogger<InMemoryTorrentRuntimeStateSource> logger)
    {
        this.provider = provider;
        this.logger = logger;
        if (provider is ITorrentPeersProvider)
            Peers = new ObservationFeature<TorrentPeersSnapshot>(this, TorrentObservationKind.Peers, PeersInfo,
                (id, snapshot) =>
                {
                    if (snapshot.Peers is { } peers)
                    {
                        if (peers.TorrentId != id) throw new InvalidOperationException("Peer snapshot has an unexpected torrent id.");
                        return peers with { Connection = snapshot.Connection, Message = snapshot.Message };
                    }
                    if (snapshot.Connection == TorrentConnectionState.Connected)
                        throw new InvalidOperationException("Connected peer observation requires a payload.");
                    return new(id, [], snapshot.Connection, snapshot.Message);
                });
        if (provider is ITorrentTrackersProvider)
            Trackers = new ObservationFeature<TorrentTrackersSnapshot>(this, TorrentObservationKind.Trackers, TrackersInfo,
                (id, snapshot) =>
                {
                    if (snapshot.Trackers is { } trackers)
                    {
                        if (trackers.TorrentId != id) throw new InvalidOperationException("Tracker snapshot has an unexpected torrent id.");
                        return trackers with { Connection = snapshot.Connection, Message = snapshot.Message };
                    }
                    if (snapshot.Connection == TorrentConnectionState.Connected)
                        throw new InvalidOperationException("Connected tracker observation requires a payload.");
                    return new(id, [], snapshot.Connection, snapshot.Message);
                });
    }

    private sealed class ObservationFeature<TSnapshot>(InMemoryTorrentRuntimeStateSource source,
        TorrentObservationKind kind, EngineFeatureInfo info, Func<Guid, TorrentObservationSnapshot, TSnapshot> project)
        : ITorrentObservationFeature<TSnapshot>
    {
        public EngineFeatureInfo Info { get; } = info;

        public IDisposable Observe(Guid torrentId, Func<TSnapshot, CancellationToken, Task> observer)
        {
            ArgumentNullException.ThrowIfNull(observer);
            if (torrentId == Guid.Empty) throw new ArgumentException("A torrent id is required.", nameof(torrentId));
            return source.Observe(new(kind, torrentId), (snapshot, ct) => observer(project(torrentId, snapshot), ct));
        }
    }
}
