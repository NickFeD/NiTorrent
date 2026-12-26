using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Torrents.Abstract;

public interface ITorrentPayloadFiles
{
    Task<IPreparedTorrentPayload> PrepareAsync(StoredTorrent target, IReadOnlyList<StoredTorrent> others,
        IReadOnlyList<TorrentPayloadPath> paths, CancellationToken ct);
}

public interface IPreparedTorrentPayload
{
    IReadOnlyList<TorrentContentDeletionItem> Items { get; }

    // Preparation captures evidence only. All handles needed for removal belong to the lease.
    Task<IPreparedTorrentPayloadLease> RevalidateAsync(CancellationToken ct);
}

public interface IPreparedTorrentPayloadLease : IDisposable
{
    // The index refers to IPreparedTorrentPayload.Items. Return only after removal is confirmed.
    void Remove(int index);
}

public interface ITorrentDeletionReportStore
{
    Task SaveAsync(TorrentContentDeletionReport report, CancellationToken ct);
    Task<TorrentContentDeletionReport?> GetAsync(Guid torrentId, CancellationToken ct);
}
