using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Application.Torrents.Enum;
using NiTorrent.Domain.Torrents;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed partial class LibtorrentStatusProvider(LibtorrentEngine engine, ITorrentRepository repository, ITorrentSession session)
    : ITorrentRuntimeStatusProvider, ITorrentSummaryProvider, ITorrentPeersProvider, ITorrentTrackersProvider
{
    public async Task<IReadOnlyList<TorrentRuntimeStatus>> GetAllAsync(CancellationToken ct)
    {
        var runtime = (await engine.GetAllAsync(ct).ConfigureAwait(false)).ToDictionary(s => s.TorrentId);
        var preparations = session.GetPreparations();
        var items = await repository.GetAllAsync(ct).ConfigureAwait(false);
        return items.Select(item =>
        {
            preparations.TryGetValue(item.Id, out var preparation);
            var error = session.EngineError ?? (preparation?.State == TorrentPreparationState.Failed ? preparation.Error : null);
            var deletionBlocked = item.DeleteFiles && preparation?.State == TorrentPreparationState.Failed;
            var state = item.Status == TorrentDownloadStatus.Deleted && !deletionBlocked ? TorrentLifecycleState.Deleting
                : error is not null ? TorrentLifecycleState.Error : TorrentLifecycleState.Preparing;
            return (state == TorrentLifecycleState.Preparing && preparation?.State == TorrentPreparationState.Ready
                && runtime.TryGetValue(item.Id, out var status) ? status
                : new TorrentRuntimeStatus(item.Id, state, error, 0, 0, 0)) with { DesiredStatus = item.Status };
        }).ToArray();
    }

    public async Task<TorrentRuntimeStatus?> GetAsync(Guid torrentId, CancellationToken ct) =>
        (await GetAllAsync(ct).ConfigureAwait(false)).FirstOrDefault(s => s.TorrentId == torrentId);

    public async Task<TorrentTransferSummary> GetSummaryAsync(CancellationToken ct)
    {
        var statuses = await engine.GetAllAsync(ct).ConfigureAwait(false);
        return new(statuses.Sum(s => s.DownloadSpeed), statuses.Sum(s => s.UploadSpeed));
    }
}
