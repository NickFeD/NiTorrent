using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Torrents.Abstract;

/// <summary>Optional engine capability. Reading peers never starts a torrent or opens connections.</summary>
public interface ITorrentPeersProvider
{
    Task<TorrentPeersSnapshot> GetPeersAsync(Guid torrentId, CancellationToken ct);
}
