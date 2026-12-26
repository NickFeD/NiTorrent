using Microsoft.Extensions.Logging;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Domain.Torrents;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Torrents;

public sealed class TorrentWorkspace(ITorrentRepository repository, TorrentSession session,
    ILogger<TorrentWorkspace> logger) : ITorrentWorkspace
{
    public async Task<TorrentWorkspaceSnapshot> GetAsync(Guid id, CancellationToken ct = default)
    {
        var item = await repository.GetByIdAsync(id, ct).ConfigureAwait(false);
        if (item is null || item.Status == TorrentDownloadStatus.Deleted)
            throw new InvalidOperationException("Torrent not found.");

        TorrentWorkspaceSnapshot? live = null;
        var error = session.EngineError ?? session.GetPreparation(id)?.Error;
        try { live = await session.ReadWorkspaceAsync(id, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Torrent workspace read failed for {TorrentId}", id);
            error = ex.Message;
        }

        var catalog = item.FileEntries.ToDictionary(file => Normalize(file.FullPath), StringComparer.Ordinal);
        var files = new List<TorrentWorkspaceFile>();
        var liveFiles = live?.Files ?? [];
        var paths = liveFiles.Select(file => Normalize(file.FullPath)).ToHashSet(StringComparer.Ordinal);
        var prefix = Normalize(item.Name) + "/";
        foreach (var row in liveFiles)
        {
            var path = Normalize(row.FullPath);
            if (!catalog.Remove(path, out var saved))
            {
                var alternate = path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : prefix + path;
                if (!paths.Contains(alternate)) catalog.Remove(alternate, out saved);
            }
            files.Add(saved is null ? row : row with { FullPath = saved.FullPath, Priority = saved.Priority });
        }
        files.AddRange(catalog.Values.Select(file => new TorrentWorkspaceFile(file.FullPath, file.SizeByte, file.Priority, null)));
        return new(id, files.AsReadOnly(), live?.HasMetadata == true || files.Count > 0, item.Limits,
            live?.Pieces, live?.Statistics ?? new())
        {
            CanEditPriorities = live?.CanEditPriorities == true,
            CanEditLimits = live?.CanEditLimits == true,
            RuntimeError = error
        };
    }

    public async Task SetFilePrioritiesAsync(Guid id, IReadOnlyDictionary<string, TorrentFilePriority> priorities, CancellationToken ct = default)
    {
        var changes = priorities.ToDictionary(entry => Normalize(entry.Key), entry => entry.Value, StringComparer.Ordinal);
        if (changes.Values.Any(priority => !System.Enum.IsDefined(priority)))
            throw new ArgumentOutOfRangeException(nameof(priorities));
        var snapshot = await GetAsync(id, ct).ConfigureAwait(false);
        if (!snapshot.CanEditPriorities)
            throw new NotSupportedException("File priorities cannot be changed while torrent metadata is unavailable.");
        var files = snapshot.Files.ToDictionary(file => Normalize(file.FullPath), StringComparer.Ordinal);
        if (changes.Keys.Any(path => !files.ContainsKey(path)))
            throw new ArgumentException("File priorities contain an unknown torrent path.", nameof(priorities));
        await session.UpdateWorkspaceAsync(id, item =>
        {
            var remaining = new Dictionary<string, TorrentWorkspaceFile>(files, StringComparer.Ordinal);
            foreach (var entry in item.FileEntries)
            {
                var path = Normalize(entry.FullPath);
                remaining.Remove(path);
                if (changes.TryGetValue(path, out var value)) entry.Priority = value;
            }
            foreach (var (path, file) in remaining)
                item.FileEntries.Add(new(file.FullPath, file.SizeByte, true)
                { Priority = changes.GetValueOrDefault(path, file.Priority) });
        }, ct).ConfigureAwait(false);
    }

    public async Task SetLimitsAsync(Guid id, TorrentLimits limits, CancellationToken ct = default)
    {
        if (limits.DownloadBytesPerSecond < 0 || limits.UploadBytesPerSecond < 0 ||
            limits.MaxConnections is < 0 or 1 or > 16_777_214)
            throw new ArgumentOutOfRangeException(nameof(limits));
        var snapshot = await GetAsync(id, ct).ConfigureAwait(false);
        if (!snapshot.CanEditLimits)
            throw new NotSupportedException("Torrent limits cannot be changed while the engine is unavailable.");
        await session.UpdateWorkspaceAsync(id, item => item.Limits = limits, ct).ConfigureAwait(false);
    }

    private static string Normalize(string path) => path.Replace('\\', '/');
}
