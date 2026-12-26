namespace NiTorrent.Torrents.Contracts;

public interface ITorrentContentDeletion
{
    Task<TorrentContentDeletionPreview> PrepareAsync(Guid id, CancellationToken ct = default);
    Task<TorrentContentDeletionReport> ConfirmAsync(Guid token, CancellationToken ct = default);
    Task<TorrentContentDeletionReport?> GetReportAsync(Guid torrentId, CancellationToken ct = default);
}

public sealed record TorrentContentDeletionItem(string Path, long Length);

public sealed record TorrentContentDeletionPreview(Guid Token, Guid TorrentId,
    IReadOnlyList<TorrentContentDeletionItem> Items);

public enum TorrentContentDeletionFileState
{
    UnknownOrUnattempted,
    Removed,
    Failed
}

public sealed record TorrentContentDeletionFileResult(string Path, long Length,
    TorrentContentDeletionFileState State, string? Error = null);

public sealed record TorrentContentDeletionReport(Guid Token, Guid TorrentId,
    IReadOnlyList<TorrentContentDeletionFileResult> Files, bool Completed, string? Error = null);
