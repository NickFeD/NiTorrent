using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Domain.Torrents;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed partial class LibtorrentStatusProvider
{
    public async Task<TorrentPeersSnapshot> GetPeersAsync(Guid torrentId, CancellationToken ct)
    {
        var (state, message) = await ObservationStateAsync(torrentId, ct).ConfigureAwait(false);
        if (state != TorrentConnectionState.Connected || message is not null)
            return new(torrentId, [], state, message);
        return new(torrentId, engine.ReadPeers(torrentId, ct), TorrentConnectionState.Connected);
    }

    public async Task<TorrentTrackersSnapshot> GetTrackersAsync(Guid torrentId, CancellationToken ct)
    {
        var (state, message) = await ObservationStateAsync(torrentId, ct).ConfigureAwait(false);
        if (state != TorrentConnectionState.Connected || message is not null)
            return new(torrentId, [], state, message);
        return new(torrentId, engine.ReadTrackers(torrentId, ct), TorrentConnectionState.Connected);
    }

    private async Task<(TorrentConnectionState State, string? Message)> ObservationStateAsync(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var item = await repository.GetByIdAsync(id, ct).ConfigureAwait(false);
        if (item is null || item.Status == TorrentDownloadStatus.Deleted)
            return (TorrentConnectionState.Connected, "Торрент удалён");
        if (session.EngineError is { } error)
            return (TorrentConnectionState.Disconnected, error);
        session.GetPreparations().TryGetValue(id, out var preparation);
        if (preparation?.State == TorrentPreparationState.Failed)
            return (TorrentConnectionState.Disconnected, preparation.Error);
        if (preparation?.State != TorrentPreparationState.Ready || !engine.HasPreparedRegistration(id))
            return (TorrentConnectionState.Waiting, "Торрент подготавливается");
        ct.ThrowIfCancellationRequested();
        return (TorrentConnectionState.Connected, null);
    }
}
