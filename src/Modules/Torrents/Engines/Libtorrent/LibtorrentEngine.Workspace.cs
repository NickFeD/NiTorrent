using System.Text.Json;
using NiTorrent.Domain.Torrents;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed partial class LibtorrentEngine
{
    private bool? _workspaceSupported;

    private bool SupportsWorkspace()
    {
        lock (_gate)
            return _workspaceSupported ??= Call("version", new()).TryGetProperty("workspace", out var value) && value.GetBoolean();
    }

    public Task<TorrentWorkspaceSnapshot?> ReadWorkspaceAsync(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!SupportsWorkspace()) return Task.FromResult<TorrentWorkspaceSnapshot?>(null);
        var result = Call("workspace", new() { ["id"] = id.ToString() });
        var hasMetadata = result.GetProperty("hasMetadata").GetBoolean();
        var files = result.GetProperty("files").EnumerateArray().Select(row => new TorrentWorkspaceFile(
            row.GetProperty("path").GetString()!, row.GetProperty("size").GetInt64(),
            (TorrentFilePriority)row.GetProperty("priority").GetInt32(), Number(row, "completed"))).ToArray();
        var pieces = ReadPieces(result);
        var date = Number(result, "createdAt");
        var seconds = Number(result, "secondsRemaining");
        var limits = new TorrentLimits((int)(Number(result, "downloadLimit") ?? 0),
            (int)(Number(result, "uploadLimit") ?? 0), (int)(Number(result, "connectionLimit") ?? 0));
        TorrentWorkspaceSnapshot snapshot = new(id, Array.AsReadOnly(files), hasMetadata, limits, pieces, new()
        {
            DownloadedBytes = Number(result, "downloaded"), UploadedBytes = Number(result, "uploaded"),
            DownloadBytesPerSecond = Number(result, "downloadRate"), UploadBytesPerSecond = Number(result, "uploadRate"),
            ConnectedSeeds = (int?)Number(result, "seeds"), ConnectedPeers = (int?)Number(result, "peers"),
            TimeRemaining = seconds is >= 0 and <= 922337203685 ? TimeSpan.FromSeconds(seconds.Value) : null,
            Comment = result.TryGetProperty("comment", out var comment) ? comment.GetString() : null,
            CreatedBy = result.TryGetProperty("createdBy", out var creator) ? creator.GetString() : null,
            CreatedAt = date is > 0 and <= 253402300799 ? DateTimeOffset.FromUnixTimeSeconds(date.Value) : null,
            IsPrivate = result.TryGetProperty("private", out var isPrivate) ? isPrivate.GetBoolean() : null
        }) { CanEditPriorities = hasMetadata, CanEditLimits = true };
        return Task.FromResult<TorrentWorkspaceSnapshot?>(snapshot);
    }

    public Task ApplyLimitsAsync(Guid id, TorrentLimits limits, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (SupportsWorkspace())
            Call("limits", new() { ["id"] = id.ToString(), ["download"] = limits.DownloadBytesPerSecond,
                ["upload"] = limits.UploadBytesPerSecond, ["connections"] = limits.MaxConnections });
        return Task.CompletedTask;
    }

    private static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number ? field.GetInt64() : null;

    internal static TorrentPieceSnapshot? ReadPieces(JsonElement result)
    {
        if (!result.TryGetProperty("pieces", out var bits) || bits.GetString() is not { } completed) return null;
        var inProgress = result.TryGetProperty("downloadingPieces", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;
        return new(result.GetProperty("pieceSize").GetInt32(), Array.AsReadOnly(completed.Select(bit => bit == '1').ToArray()))
        {
            Downloading = inProgress?.Length == completed.Length
                ? Array.AsReadOnly(inProgress.Select(bit => bit == '1').ToArray()) : null
        };
    }
}
