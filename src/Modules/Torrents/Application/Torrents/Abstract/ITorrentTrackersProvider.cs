using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Torrents.Abstract;

/// <summary>Optional engine capability. Reading tracker state never sends announce or scrape requests.</summary>
public interface ITorrentTrackersProvider
{
    Task<TorrentTrackersSnapshot> GetTrackersAsync(Guid torrentId, CancellationToken ct);
}
