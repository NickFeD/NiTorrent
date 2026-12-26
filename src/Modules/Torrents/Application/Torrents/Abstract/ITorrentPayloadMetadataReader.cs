using NiTorrent.Application.Torrents.DTo;

namespace NiTorrent.Application.Torrents.Abstract;

public interface ITorrentPayloadMetadataReader
{
    Task<TorrentPayloadMetadata> ReadAsync(StoredTorrent stored, CancellationToken ct);
}

public sealed record TorrentPayloadMetadata(string Name, int PieceLength, int PieceCount, bool HasV2,
    IReadOnlyList<TorrentPayloadMetadataFile> Files, Func<int, ReadOnlyMemory<byte>> ReadV1Hash);

public sealed record TorrentPayloadMetadataFile(string Path, long Length, long Offset, long Padding);
