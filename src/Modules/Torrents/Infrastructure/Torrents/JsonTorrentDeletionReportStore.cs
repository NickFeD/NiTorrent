using System.Text.Json;
using System.Text.Json.Serialization;
using NiTorrent.Application.Abstractions;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Infrastructure.Torrents;

internal sealed class JsonTorrentDeletionReportStore(IAppStorageService storage) : ITorrentDeletionReportStore
{
    public async Task SaveAsync(TorrentContentDeletionReport report, CancellationToken ct)
    {
        var path = ReportPath(report.TorrentId);
        storage.EnsureParentDirectory(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, report, DeletionReportJsonContext.Default.TorrentContentDeletionReport, ct)
                    .ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public async Task<TorrentContentDeletionReport?> GetAsync(Guid torrentId, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(ReportPath(torrentId), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            var result = await JsonSerializer.DeserializeAsync(stream, DeletionReportJsonContext.Default.TorrentContentDeletionReport, ct)
                .ConfigureAwait(false);
            return result is not null && result.TorrentId == torrentId ? result : throw new InvalidDataException("Некорректный отчёт об удалении.");
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private string ReportPath(Guid id) => storage.GetLocalPath(Path.Combine("Torrents", "Deletions", id.ToString("N") + ".json"));
}

[JsonSerializable(typeof(TorrentContentDeletionReport))]
internal sealed partial class DeletionReportJsonContext : JsonSerializerContext;
