using NiTorrent.Domain.Torrents;

namespace NiTorrent.Torrents.Contracts;

public interface ITorrentWorkspace
{
    Task<TorrentWorkspaceSnapshot> GetAsync(Guid id, CancellationToken ct = default);
    Task SetFilePrioritiesAsync(Guid id, IReadOnlyDictionary<string, TorrentFilePriority> priorities, CancellationToken ct = default);
    Task SetLimitsAsync(Guid id, TorrentLimits limits, CancellationToken ct = default);
}

public sealed record TorrentWorkspaceFile(string FullPath, long SizeByte, TorrentFilePriority Priority, long? CompletedBytes);

/// <summary>Zero uses the engine default. An explicit connection limit is 2–16,777,214.</summary>
public readonly record struct TorrentLimits(int DownloadBytesPerSecond, int UploadBytesPerSecond, int MaxConnections);

public sealed record TorrentPieceSnapshot(int PieceSizeBytes, IReadOnlyList<bool> Completed)
{
    /// <summary>Indexed like Completed. Null when the engine cannot expose in-progress pieces.</summary>
    public IReadOnlyList<bool>? Downloading { get; init; }
}

public sealed record TorrentWorkspaceStatistics
{
    public long? DownloadedBytes { get; init; }
    public long? UploadedBytes { get; init; }
    public long? DownloadBytesPerSecond { get; init; }
    public long? UploadBytesPerSecond { get; init; }
    public int? ConnectedSeeds { get; init; }
    public int? ConnectedPeers { get; init; }
    public TimeSpan? TimeRemaining { get; init; }
    public string? Comment { get; init; }
    public string? CreatedBy { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public bool? IsPrivate { get; init; }
}

public sealed record TorrentWorkspaceSnapshot(Guid TorrentId, IReadOnlyList<TorrentWorkspaceFile> Files,
    bool HasMetadata, TorrentLimits Limits, TorrentPieceSnapshot? Pieces, TorrentWorkspaceStatistics Statistics)
{
    public bool CanEditPriorities { get; init; }
    public bool CanEditLimits { get; init; }
    public string? RuntimeError { get; init; }
}
