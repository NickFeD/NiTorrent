using MonoTorrent;
using MonoTorrent.Client;
using NiTorrent.Domain.Torrents;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Infrastructure.Torrents;

internal partial class TorrentRuntimeGateway
{
    public async Task<TorrentWorkspaceSnapshot?> ReadWorkspaceAsync(Guid id, CancellationToken ct)
    {
        _workGate.ThrowIfNotAcceptingWork();
        ct.ThrowIfCancellationRequested();
        if (!_coordinator.TryGetTorrent(id, out var manager) || manager is null) return null;
        var metadata = manager.Torrent;
        var peers = await manager.GetPeersAsync().ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var pieces = metadata is null ? null : Enumerable.Range(0, manager.Bitfield.Length)
            .Select(index => manager.Bitfield[index]).ToArray();
        var files = pieces is null || metadata is null ? [] : manager.Files.Select(file =>
        {
            var priority = file.Priority switch
            {
                Priority.DoNotDownload => TorrentFilePriority.DoNotDownload,
                Priority.Low => TorrentFilePriority.Low,
                Priority.High => TorrentFilePriority.High,
                _ => TorrentFilePriority.Normal
            };
            long completed = 0;
            var fileEnd = file.OffsetInTorrent + file.Length;
            for (var i = file.StartPieceIndex; i <= file.EndPieceIndex && i < pieces.Length; i++)
            {
                if (!pieces[i]) continue;
                var pieceStart = (long)i * metadata.PieceLength;
                completed += Math.Max(0, Math.Min(fileEnd, pieceStart + metadata.PieceLength) - Math.Max(file.OffsetInTorrent, pieceStart));
            }
            return new TorrentWorkspaceFile(file.Path, file.Length, priority, completed);
        }).ToArray();
        var connected = peers.Where(peer => peer.IsConnected).ToArray();
        var seeds = connected.Count(peer => peer.IsSeeder);
        var limits = new TorrentLimits(manager.Settings.MaximumDownloadRate, manager.Settings.MaximumUploadRate,
            manager.Settings.MaximumConnections);
        return new(id, Array.AsReadOnly(files), metadata is not null, limits,
            pieces is null || metadata is null ? null : new(metadata.PieceLength, Array.AsReadOnly(pieces)), new()
            {
                DownloadedBytes = manager.Monitor.DataBytesReceived,
                UploadedBytes = manager.Monitor.DataBytesSent,
                DownloadBytesPerSecond = manager.Monitor.DownloadRate,
                UploadBytesPerSecond = manager.Monitor.UploadRate,
                ConnectedSeeds = seeds,
                ConnectedPeers = connected.Length - seeds,
                Comment = NullIfEmpty(metadata?.Comment),
                CreatedBy = NullIfEmpty(metadata?.CreatedBy),
                CreatedAt = metadata?.CreationDate is { } created && created > DateTime.UnixEpoch ? created : null,
                IsPrivate = metadata?.IsPrivate
            })
        { CanEditPriorities = metadata is not null, CanEditLimits = true };
    }

    public Task ApplyLimitsAsync(Guid id, TorrentLimits limits, CancellationToken ct)
    {
        _workGate.ThrowIfNotAcceptingWork();
        ct.ThrowIfCancellationRequested();
        var manager = _coordinator.GetTorrent(id);
        var settings = new TorrentSettingsBuilder(manager.Settings)
        {
            MaximumDownloadRate = limits.DownloadBytesPerSecond,
            MaximumUploadRate = limits.UploadBytesPerSecond,
            MaximumConnections = limits.MaxConnections == 0 ? new TorrentSettingsBuilder().MaximumConnections : limits.MaxConnections
        };
        return manager.UpdateSettingsAsync(settings.ToSettings());
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
