using MonoTorrent.Client;
using MonoTorrent.Trackers;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Infrastructure.Torrents;

internal partial class TorrentRuntimeStatusProvider
{
    public async Task<TorrentTrackersSnapshot> GetTrackersAsync(Guid torrentId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var item = await repository.GetByIdAsync(torrentId, ct).ConfigureAwait(false);
        if (item is null || item.Status == Domain.Torrents.TorrentDownloadStatus.Deleted)
            return new(torrentId, [], TorrentConnectionState.Connected, "Торрент удалён");
        if (session.EngineError is { } error)
            return new(torrentId, [], TorrentConnectionState.Disconnected, error);
        session.GetPreparations().TryGetValue(torrentId, out var preparation);
        if (preparation?.State == TorrentPreparationState.Failed)
            return new(torrentId, [], TorrentConnectionState.Disconnected, preparation.Error);
        if (preparation?.State != TorrentPreparationState.Ready || !_coordinator.TryGetTorrent(torrentId, out var manager) || manager is null)
            return new(torrentId, [], TorrentConnectionState.Waiting, "Торрент подготавливается");

        var canAnnounce = manager.State is TorrentState.Downloading or TorrentState.Seeding or TorrentState.Metadata;
        var rows = new List<TorrentTrackerSnapshot>();
        var tiers = manager.TrackerManager.Tiers.ToArray();
        for (var tierIndex = 0; tierIndex < tiers.Length; tierIndex++)
        {
            ct.ThrowIfCancellationRequested();
            var tier = tiers[tierIndex];
            var trackers = tier.Trackers.ToArray();
            for (var trackerIndex = 0; trackerIndex < trackers.Length; trackerIndex++)
                rows.Add(MapTracker(trackers[trackerIndex], tier, tierIndex, trackerIndex, canAnnounce));
        }
        return new(torrentId, rows.AsReadOnly(), TorrentConnectionState.Connected);
    }

    internal static TorrentTrackerSnapshot MapTracker(ITracker tracker, TrackerTier tier, int tierIndex, int trackerIndex, bool canAnnounce)
    {
        var trackerState = tracker.Status;
        var last = tracker.TimeSinceLastAnnounce;
        TimeSpan? lastAgo = last == TimeSpan.MaxValue ? null : (last < TimeSpan.Zero ? TimeSpan.Zero : last);
        TimeSpan? next = null;
        if (canAnnounce && ReferenceEquals(tier.ActiveTracker, tracker) && tier.TimeSinceLastAnnounce != TimeSpan.MaxValue
            && trackerState != TrackerState.Connecting)
        {
            var interval = tier.LastAnnounceSucceeded ? tracker.UpdateInterval : tracker.MinUpdateInterval;
            var remaining = interval - tier.TimeSinceLastAnnounce;
            next = remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
        var status = trackerState switch
        {
            TrackerState.Connecting => TorrentTrackerStatus.Connecting,
            TrackerState.Ok => TorrentTrackerStatus.Working,
            TrackerState.Offline => TorrentTrackerStatus.Offline,
            TrackerState.InvalidResponse => TorrentTrackerStatus.InvalidResponse,
            _ => TorrentTrackerStatus.Unknown
        };
        return new($"{tierIndex}:{trackerIndex}:{tracker.Uri.AbsoluteUri}", tracker.Uri.AbsoluteUri, tierIndex + 1,
            status, lastAgo, next, tracker.FailureMessage, tracker.WarningMessage);
    }
}
