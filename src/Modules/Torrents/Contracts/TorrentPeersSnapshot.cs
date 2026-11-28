namespace NiTorrent.Torrents.Contracts;

/// <summary>Detached values for one currently connected peer. Unknown values remain null.</summary>
public sealed record TorrentPeerSnapshot(string Key, string Endpoint, string? Client,
    double? ProgressPercent, long? DownloadSpeed, long? UploadSpeed,
    bool? IsSeeder, bool? IsInterested, bool? IsChoking);

public sealed record TorrentPeersSnapshot(Guid TorrentId, IReadOnlyList<TorrentPeerSnapshot> Items,
    TorrentConnectionState Connection, string? Message = null);
