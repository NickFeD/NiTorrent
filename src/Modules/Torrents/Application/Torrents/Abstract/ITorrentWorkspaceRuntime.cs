using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Torrents.Abstract;

public interface ITorrentWorkspaceRuntime
{
    Task<TorrentWorkspaceSnapshot?> ReadWorkspaceAsync(Guid id, CancellationToken ct);
    Task ApplyLimitsAsync(Guid id, TorrentLimits limits, CancellationToken ct);
}
