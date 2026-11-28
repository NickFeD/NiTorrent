namespace NiTorrent.Torrents.Contracts;

public enum TorrentTrackerStatus { Unknown, Connecting, Working, Offline, InvalidResponse }

/// <summary>Detached tracker state. Timing is absent when the engine cannot schedule an announce.</summary>
public sealed record TorrentTrackerSnapshot(string Key, string Uri, int Tier, TorrentTrackerStatus Status,
    TimeSpan? LastAnnounceAgo, TimeSpan? NextAnnounceIn, string? Failure, string? Warning);

public sealed record TorrentTrackersSnapshot(Guid TorrentId, IReadOnlyList<TorrentTrackerSnapshot> Items,
    TorrentConnectionState Connection, string? Message = null);
