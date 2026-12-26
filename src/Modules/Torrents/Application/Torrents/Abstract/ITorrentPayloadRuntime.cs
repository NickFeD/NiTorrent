namespace NiTorrent.Application.Torrents.Abstract;

public sealed record TorrentPayloadPath(string RelativePath, string AbsolutePath, long Length);

public interface ITorrentPayloadRuntime
{
    Task<IReadOnlyList<TorrentPayloadPath>> GetPayloadPathsAsync(Guid id, CancellationToken ct);

    /// <summary>Detaches an active torrent and waits for its disk work to stop, preserving its payload.</summary>
    /// <remarks>An error or cancellation supplies no confirmation. The torrent may already be detached.</remarks>
    Task DetachPayloadAsync(Guid id, CancellationToken ct);
}
