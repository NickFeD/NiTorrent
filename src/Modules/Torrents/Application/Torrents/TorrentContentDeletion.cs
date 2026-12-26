using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Domain.Torrents;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Application.Torrents;

public sealed class TorrentContentDeletion(ITorrentRepository repository, TorrentSession session,
    ITorrentPayloadFiles files, ITorrentDeletionReportStore reports) : ITorrentContentDeletion
{
    private PreparedDeletion? _pending;

    public Task<TorrentContentDeletionPreview> PrepareAsync(Guid id, CancellationToken ct = default) =>
        session.UsePayloadAsync(id, async (runtime, token) =>
        {
            Volatile.Write(ref _pending, null);
            var catalog = await repository.GetAllForRestoreAsync(token).ConfigureAwait(false);
            var target = GetTarget(id, catalog);
            var paths = (await runtime.GetPayloadPathsAsync(id, token).ConfigureAwait(false)).ToArray();
            var others = catalog.Where(item => item.Torrent.Id != id).ToArray();
            var prepared = await files.PrepareAsync(target, others, paths, token).ConfigureAwait(false);
            var items = Array.AsReadOnly(prepared.Items.ToArray());
            if (items.Count == 0)
                throw new InvalidOperationException("Нет файлов, доступных для безопасного удаления.");

            token.ThrowIfCancellationRequested();
            var preview = new TorrentContentDeletionPreview(Guid.NewGuid(), id, items);
            Volatile.Write(ref _pending, new(preview, CaptureCatalog(catalog), paths, prepared));
            return preview;
        }, ct);

    public Task<TorrentContentDeletionReport?> GetReportAsync(Guid torrentId, CancellationToken ct = default) =>
        reports.GetAsync(torrentId, ct);

    public Task<TorrentContentDeletionReport> ConfirmAsync(Guid token, CancellationToken ct = default)
    {
        var prepared = Volatile.Read(ref _pending);
        if (prepared is null || prepared.Preview.Token != token)
            throw ExpiredPreview();

        return session.UsePayloadAsync(prepared.Preview.TorrentId, async (runtime, operationToken) =>
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _pending, null, prepared), prepared))
                throw ExpiredPreview();

            var id = prepared.Preview.TorrentId;
            var catalog = await repository.GetAllForRestoreAsync(operationToken).ConfigureAwait(false);
            var item = GetTarget(id, catalog).Torrent;
            var paths = await runtime.GetPayloadPathsAsync(id, operationToken).ConfigureAwait(false);
            if (!MatchesCatalog(prepared.Catalog, CaptureCatalog(catalog)) || !prepared.Paths.SequenceEqual(paths))
                throw new InvalidOperationException("Список раздач или карта файлов изменились. Откройте подтверждение повторно.");

            operationToken.ThrowIfCancellationRequested();
            return await CommitAsync(prepared, item, runtime, operationToken).ConfigureAwait(false);
        }, ct);
    }

    private async Task<TorrentContentDeletionReport> CommitAsync(PreparedDeletion prepared, TorrentDownload item,
        ITorrentPayloadRuntime runtime, CancellationToken ct)
    {
        var id = item.Id;
        var progress = prepared.Preview.Items.Select(row => new TorrentContentDeletionFileResult(row.Path, row.Length,
            TorrentContentDeletionFileState.UnknownOrUnattempted)).ToArray();
        async Task<TorrentContentDeletionReport> SaveReportAsync(bool completed, string? error, CancellationToken token)
        {
            var report = new TorrentContentDeletionReport(prepared.Preview.Token, id,
                Array.AsReadOnly(progress.ToArray()), completed, error);
            await reports.SaveAsync(report, token).ConfigureAwait(false);
            return report;
        }

        await SaveReportAsync(false, null, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        item.MarkDeleted();
        item.DeleteFiles = true;
        session.SetPayloadDeletionState(id, new(TorrentPreparationState.Deleting));
        IPreparedTorrentPayloadLease lease;
        var detached = false;
        try
        {
            // Once admitted, persist the stopped record even if the caller cancels.
            await repository.UpdateAsync(item, CancellationToken.None).ConfigureAwait(false);
            await repository.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            await runtime.DetachPayloadAsync(id, ct).ConfigureAwait(false);
            detached = true;
            lease = await prepared.Payload.RevalidateAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            session.SetPayloadDeletionState(id, new(TorrentPreparationState.Failed, ex.Message));
            if (!detached) session.Schedule(id);
            return await SaveReportAsync(false, ex.Message, CancellationToken.None).ConfigureAwait(false);
        }

        using (lease)
        {
            for (var index = 0; index < progress.Length; index++)
            {
                if (ct.IsCancellationRequested)
                {
                    const string canceled = "Удаление прервано.";
                    session.SetPayloadDeletionState(id, new(TorrentPreparationState.Failed, canceled));
                    return await SaveReportAsync(false, canceled, CancellationToken.None).ConfigureAwait(false);
                }

                string? error = null;
                try { lease.Remove(index); }
                catch (Exception ex) { error = ex.Message; }

                progress[index] = progress[index] with
                {
                    State = error is null ? TorrentContentDeletionFileState.Removed : TorrentContentDeletionFileState.Failed,
                    Error = error
                };
                if (error is not null)
                    session.SetPayloadDeletionState(id, new(TorrentPreparationState.Failed, error));

                // If persisting progress fails, stop. The durable previous snapshot already marks
                // this file as unknown, which also covers a process exit inside Remove.
                TorrentContentDeletionReport report;
                try { report = await SaveReportAsync(false, error, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    session.SetPayloadDeletionState(id, new(TorrentPreparationState.Failed, ex.Message));
                    throw;
                }

                if (error is not null) return report;
            }
        }

        try
        {
            var report = await SaveReportAsync(true, null, CancellationToken.None).ConfigureAwait(false);
            await repository.DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
            await repository.FlushAsync(CancellationToken.None).ConfigureAwait(false);
            session.SetPayloadDeletionState(id, null);
            return report;
        }
        catch (Exception ex)
        {
            session.SetPayloadDeletionState(id, new(TorrentPreparationState.Failed, ex.Message));
            throw;
        }
    }

    private static InvalidOperationException ExpiredPreview() =>
        new("Подтверждение удаления устарело. Откройте его повторно.");

    private static StoredTorrent GetTarget(Guid id, IReadOnlyList<StoredTorrent> catalog) =>
        catalog.SingleOrDefault(item => item.Torrent.Id == id && item.Torrent.Status != TorrentDownloadStatus.Deleted)
        ?? throw new InvalidOperationException("Раздача недоступна для удаления файлов.");

    private static CatalogEntry[] CaptureCatalog(IReadOnlyList<StoredTorrent> catalog) =>
        catalog.Select(item =>
        {
            var torrent = item.Torrent;
            return new CatalogEntry(torrent.Id, torrent.InfoHash, torrent.SavePath, torrent.Status, torrent.DeleteFiles,
                torrent.FileEntries.Select(file => (file.FullPath, file.SizeByte, file.Priority)).ToArray());
        }).OrderBy(item => item.Id).ToArray();

    private static bool MatchesCatalog(IReadOnlyList<CatalogEntry> previous, IReadOnlyList<CatalogEntry> current) =>
        previous.Count == current.Count && previous.Zip(current).All(pair => pair.First.Matches(pair.Second));

    private sealed record CatalogEntry(Guid Id, string InfoHash, string SavePath, TorrentDownloadStatus Status,
        bool DeleteFiles, (string Path, long Length, TorrentFilePriority Priority)[] Files)
    {
        internal bool Matches(CatalogEntry other) =>
            Id == other.Id && InfoHash == other.InfoHash && SavePath == other.SavePath &&
            Status == other.Status && DeleteFiles == other.DeleteFiles && Files.SequenceEqual(other.Files);
    }

    private sealed record PreparedDeletion(TorrentContentDeletionPreview Preview, CatalogEntry[] Catalog,
        TorrentPayloadPath[] Paths, IPreparedTorrentPayload Payload);
}
