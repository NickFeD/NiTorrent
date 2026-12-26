using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Torrents.Contracts;
using MonoTorrent.Client;
using MonoTorrent;

namespace NiTorrent.Infrastructure.Torrents;

internal partial class TorrentRuntimeStatusProvider(TorrentEngineCoordinator coordinator, ITorrentRepository repository, ITorrentSession session) : ITorrentRuntimeStatusProvider, ITorrentSummaryProvider, ITorrentPeersProvider, ITorrentTrackersProvider
{
    private readonly TorrentEngineCoordinator _coordinator = coordinator;

    public async Task<TorrentPeersSnapshot> GetPeersAsync(Guid torrentId, CancellationToken ct)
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

        var peers = await manager.GetPeersAsync().WaitAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var rows = peers.Where(p => p.IsConnected).Select(MapPeer).ToArray();
        return new(torrentId, Array.AsReadOnly(rows), TorrentConnectionState.Connected);
    }

    internal static TorrentPeerSnapshot MapPeer(PeerId peer)
    {
        var uri = peer.Uri;
        var host = uri.HostNameType == UriHostNameType.IPv6 ? $"[{uri.Host.Trim('[', ']')}]" : uri.Host;
        var client = peer.ClientApp.ToString();
        return new(uri.AbsoluteUri, $"{host}:{uri.Port}", string.IsNullOrWhiteSpace(client) ? null : client,
            peer.BitField?.PercentComplete, peer.Monitor.DownloadRate, peer.Monitor.UploadRate,
            peer.IsSeeder, peer.IsInterested, peer.IsChoking)
        {
            Protocol = uri.Scheme is "ipv4" or "ipv6" ? "TCP" : null,
            IsIncoming = peer.ConnectionDirection switch
            {
                Direction.Incoming => true,
                Direction.Outgoing => false,
                _ => null
            }
        };
    }

    public Task<TorrentTransferSummary> GetSummaryAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var managers = _coordinator.GetTorrentMap().Values;
        return Task.FromResult(new TorrentTransferSummary(managers.Sum(m => m.Monitor.DownloadRate), managers.Sum(m => m.Monitor.UploadRate)));
    }

    public async Task<IReadOnlyList<TorrentRuntimeStatus>> GetAllAsync(CancellationToken ct)
    {
        var keyValues = _coordinator.GetTorrentMap();
        var preparation = session.GetPreparations();
        var items = await repository.GetAllAsync(ct).ConfigureAwait(false);
        var statuses = items.Select(item =>
        {
            var k = item.Id;
            preparation.TryGetValue(k, out var p);
            if (session.EngineError is { } error)
                return new TorrentRuntimeStatus(k, Application.Torrents.Enum.TorrentLifecycleState.Error, error, 0, 0, 0) { DesiredStatus = item.Status };
            if (p?.State == TorrentPreparationState.Failed)
                return new TorrentRuntimeStatus(k, Application.Torrents.Enum.TorrentLifecycleState.Error, p.Error, 0, 0, 0) { DesiredStatus = item.Status };
            if (item.Status == Domain.Torrents.TorrentDownloadStatus.Deleted)
                return new TorrentRuntimeStatus(k, Application.Torrents.Enum.TorrentLifecycleState.Deleting, null, 0, 0, 0) { DesiredStatus = item.Status };
            if (p?.State != TorrentPreparationState.Ready || !keyValues.TryGetValue(k, out var engine))
                return new TorrentRuntimeStatus(k, Application.Torrents.Enum.TorrentLifecycleState.Preparing, null, 0, 0, 0) { DesiredStatus = item.Status };
            var status = new TorrentRuntimeStatus(
                k,
                engine.State.Map(),
                engine.Error?.ToString(),
                engine.Monitor.DownloadRate,
                engine.Monitor.UploadRate,
                engine.PartialProgress);

            return status with { DesiredStatus = item.Status };
        }).ToList();

        return statuses;
    }

    public async Task<TorrentRuntimeStatus?> GetAsync(Guid torrentId, CancellationToken ct)
    {
        return (await GetAllAsync(ct).ConfigureAwait(false)).FirstOrDefault(s => s.TorrentId == torrentId);
    }
}
