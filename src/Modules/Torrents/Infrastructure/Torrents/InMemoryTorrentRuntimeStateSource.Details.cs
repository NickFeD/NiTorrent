using Microsoft.Extensions.Logging;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Infrastructure.Torrents;

public sealed partial class InMemoryTorrentRuntimeStateSource
{
    private async Task CollectDetailsAsync(TorrentObservationRequest request, CancellationToken ct)
    {
        lock (_gate)
            if (!_observations.Any(o => o.Request == request)) return;
        TorrentObservationSnapshot snapshot;
        try { snapshot = await ReadDetailsAsync(request, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Detail observation failed for {Kind}/{TorrentId}; will retry while observed", request.Kind, request.TorrentId);
            var message = request.Kind == TorrentObservationKind.Peers
                ? "Не удалось обновить сведения о пирах" : "Не удалось обновить сведения о трекерах";
            lock (_gate)
            {
                _detailSnapshots.TryGetValue(request, out var previous);
                snapshot = new(Empty(), 0, 0, TorrentConnectionState.Disconnected, message)
                {
                    Peers = previous?.Peers is { } peers ? peers with { Connection = TorrentConnectionState.Disconnected, Message = message } : null,
                    Trackers = previous?.Trackers is { } trackers ? trackers with { Connection = TorrentConnectionState.Disconnected, Message = message } : null
                };
            }
        }
        lock (_gate)
        {
            var observers = _observations.Where(o => o.Request == request).ToArray();
            if (observers.Length == 0) return;
            _detailSnapshots[request] = snapshot;
            foreach (var observation in observers) observation.Publish(snapshot);
        }
    }

    private async Task<TorrentObservationSnapshot> ReadDetailsAsync(TorrentObservationRequest request, CancellationToken ct)
    {
        var id = request.TorrentId!.Value;
        if (request.Kind == TorrentObservationKind.Peers)
        {
            var result = await ((ITorrentPeersProvider)provider).GetPeersAsync(id, ct).ConfigureAwait(false);
            if (result.TorrentId != id) throw new InvalidOperationException("Peer snapshot has an unexpected torrent id.");
            result = result with { Items = Array.AsReadOnly(result.Items.ToArray()) };
            return new(Empty(), 0, 0, result.Connection, result.Message) { Peers = result };
        }
        var trackers = await ((ITorrentTrackersProvider)provider).GetTrackersAsync(id, ct).ConfigureAwait(false);
        if (trackers.TorrentId != id) throw new InvalidOperationException("Tracker snapshot has an unexpected torrent id.");
        trackers = trackers with { Items = Array.AsReadOnly(trackers.Items.ToArray()) };
        return new(Empty(), 0, 0, trackers.Connection, trackers.Message) { Trackers = trackers };
    }
}
