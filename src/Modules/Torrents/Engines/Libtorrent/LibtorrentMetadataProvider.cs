using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed class LibtorrentMetadataProvider(LibtorrentEngine engine, ITorrentSession session) : ITorrentMetadataProvider
{
    public Task<TorrentMetadata> ExtractAsync(TorrentSource source, CancellationToken ct) =>
        session.UseEngineAsync(token => engine.ExtractAsync(source, token), ct);
}
