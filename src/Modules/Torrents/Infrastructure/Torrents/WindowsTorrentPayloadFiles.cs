using System.Buffers;
using System.ComponentModel;
using System.Globalization;
using System.Security.Cryptography;
using NiTorrent.Application.Abstractions;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Infrastructure.Torrents;

internal sealed class WindowsTorrentPayloadFiles(IAppStorageService storage, ITorrentPayloadMetadataReader metadata) : ITorrentPayloadFiles
{
    public async Task<IPreparedTorrentPayload> PrepareAsync(StoredTorrent target, IReadOnlyList<StoredTorrent> others,
        IReadOnlyList<TorrentPayloadPath> paths, CancellationToken ct)
    {
        var torrent = await metadata.ReadAsync(target, ct).ConfigureAwait(false);
        if (torrent.HasV2 || torrent.Files.Count == 0 ||
            torrent.Files.Any(file => file.Length <= 0 || file.Padding != 0))
            throw new InvalidOperationException("Для удаления пока поддерживаются полностью скачанные раздачи BitTorrent v1 без пустых файлов и заполнителей.");

        var selected = target.Torrent.FileEntries.ToDictionary(file => Relative(file.FullPath), StringComparer.Ordinal);
        var mapped = paths.ToDictionary(file => Relative(file.RelativePath), StringComparer.Ordinal);
        if (torrent.Files.Count != mapped.Count || torrent.Files.Count != selected.Count)
            throw new InvalidOperationException("Список файлов движка отличается от сохранённых метаданных.");

        var root = Full(target.Torrent.SavePath);
        var namedRoot = Path.Combine(root, Name(torrent.Name));
        string[] protectedRoots = [Full(storage.GetLocalPath("")), Full(storage.GetCachePath("")), Full(AppContext.BaseDirectory)];
        var items = new List<TorrentContentDeletionItem>();
        long offset = 0;
        foreach (var file in torrent.Files.OrderBy(file => file.Offset))
        {
            if (file.Offset != offset) throw new InvalidOperationException("Метаданные содержат разрыв или перекрытие файлов.");
            offset = checked(offset + file.Length);
            var relative = Relative(file.Path);
            if (!mapped.TryGetValue(relative, out var actual) || actual.Length != file.Length ||
                !selected.TryGetValue(relative, out var entry) || !entry.IsSelected || entry.SizeByte != file.Length)
                throw new InvalidOperationException("Для удаления должен быть доступен полный совпадающий набор файлов раздачи.");
            var path = Full(actual.AbsolutePath);
            if (path != Path.Combine(root, relative) && path != Path.Combine(namedRoot, relative))
                throw new InvalidOperationException("Файл раздачи расположен вне ожидаемого пути загрузки.");
            if (path.EndsWith(".!mt", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".parts", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Путь может использоваться движком для частично скачанных данных.");
            if (protectedRoots.Any(directory => IsUnder(path, directory)))
                throw new InvalidOperationException("Путь входит в каталог данных или установки приложения.");
            items.Add(new(path, file.Length));
        }
        if (items.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count)
            throw new InvalidOperationException("Несколько файлов раздачи имеют общий путь.");

        var otherPaths = await GetOtherPathsAsync(others, ct).ConfigureAwait(false);
        var prepared = new Prepared(Array.AsReadOnly(items.ToArray()), torrent, otherPaths);
        await prepared.InspectAsync(ct).ConfigureAwait(false);
        return prepared;
    }

    private async Task<string[]> GetOtherPathsAsync(IReadOnlyList<StoredTorrent> others, CancellationToken ct)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var other in others)
        {
            var torrent = await metadata.ReadAsync(other, ct).ConfigureAwait(false);
            var root = Full(other.Torrent.SavePath);
            var named = Path.Combine(root, Name(torrent.Name));
            foreach (var file in torrent.Files)
            {
                var relative = Relative(file.Path);
                paths.Add(Path.Combine(root, relative));
                paths.Add(Path.Combine(named, relative));
            }
        }
        return paths.ToArray();
    }

    private static string Full(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new InvalidOperationException("Не удалось подтвердить абсолютный путь файла.");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static string Name(string name)
    {
        if (name.Length == 0 || name[^1] is '.' or ' ' || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            name.Any(ch => char.GetUnicodeCategory(ch) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))
            throw new InvalidOperationException("Метаданные содержат неподдерживаемое имя файла или каталога.");
        var device = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) &&
            device[3] is >= '1' and <= '9' or '¹' or '²' or '³'))
            throw new InvalidOperationException("Имя совпадает с зарезервированным именем устройства Windows.");
        return name;
    }

    private static string Relative(string path) => string.Join('\\', path.Split('\\', '/').Select(Name));

    private static bool IsUnder(string file, string directory) => file.Equals(directory, StringComparison.OrdinalIgnoreCase) ||
        file.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + '\\', StringComparison.OrdinalIgnoreCase);

    private sealed class Prepared(IReadOnlyList<TorrentContentDeletionItem> items, TorrentPayloadMetadata torrent, string[] otherPaths)
        : IPreparedTorrentPayload
    {
        private WindowsTorrentPayloadFileIdentity[]? _preview;
        public IReadOnlyList<TorrentContentDeletionItem> Items => items;

        internal async Task InspectAsync(CancellationToken ct)
        {
            using var lease = await OpenAndCheckAsync(forCommit: false, ct).ConfigureAwait(false);
            _preview = lease.Files.Select(file => file.Identity).ToArray();
        }

        public async Task<IPreparedTorrentPayloadLease> RevalidateAsync(CancellationToken ct) =>
            await OpenAndCheckAsync(forCommit: true, ct).ConfigureAwait(false);

        private async Task<Lease> OpenAndCheckAsync(bool forCommit, CancellationToken ct)
        {
            var lease = new Lease();
            try
            {
                for (var i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var item = items[i];
                    var file = WindowsTorrentPayloadFile.Open(item.Path, forCommit);
                    lease.Files.Add(file);
                    if (file.Identity.Length != item.Length || (_preview is not null && _preview[i] != file.Identity))
                        throw new InvalidOperationException("Размер или идентичность файла изменились. Требуется новое подтверждение.");
                }
                CheckOtherPaths(lease, ct);
                await VerifyPiecesAsync(lease, ct).ConfigureAwait(false);
                foreach (var file in lease.Files) file.Recheck();
                return lease;
            }
            catch
            {
                lease.Dispose();
                throw;
            }
        }

        private void CheckOtherPaths(Lease lease, CancellationToken ct)
        {
            var targetPaths = items.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var identities = lease.Files.Select(file => (file.Identity.VolumeSerialNumber, file.Identity.FileId)).ToHashSet();
            foreach (var path in otherPaths)
            {
                ct.ThrowIfCancellationRequested();
                if (targetPaths.Contains(path)) throw new InvalidOperationException("Путь используется другой раздачей.");
                try
                {
                    using var file = WindowsTorrentPayloadFile.Open(path, forCommit: false);
                    if (identities.Contains((file.Identity.VolumeSerialNumber, file.Identity.FileId)))
                        throw new InvalidOperationException("Файл используется другой раздачей.");
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode is 2 or 3)
                {
                    // An absent path cannot currently refer to one of the pinned files.
                }
            }
        }

        private async Task VerifyPiecesAsync(Lease lease, CancellationToken ct)
        {
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            var piece = 0;
            var remaining = torrent.PieceLength;
            try
            {
                foreach (var file in lease.Files)
                {
                    long offset = 0;
                    while (offset < file.Identity.Length)
                    {
                        ct.ThrowIfCancellationRequested();
                        var count = (int)Math.Min(Math.Min(file.Identity.Length - offset, remaining), 128 * 1024);
                        var read = await RandomAccess.ReadAsync(file.Handle, buffer.AsMemory(0, count), offset, ct).ConfigureAwait(false);
                        if (read == 0) throw new IOException("Не удалось прочитать полное содержимое файла.");
                        hasher.AppendData(buffer.AsSpan(0, read));
                        offset += read;
                        remaining -= read;
                        if (remaining != 0) continue;
                        VerifyPiece();
                        remaining = torrent.PieceLength;
                    }
                }
                if (remaining != torrent.PieceLength) VerifyPiece();
                if (piece != torrent.PieceCount) throw new InvalidOperationException("Не удалось подтвердить все части раздачи.");
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }

            void VerifyPiece()
            {
                if (piece >= torrent.PieceCount || !torrent.ReadV1Hash(piece).Span.SequenceEqual(hasher.GetHashAndReset()))
                    throw new InvalidOperationException("Данные на диске не совпадают с метаданными раздачи.");
                piece++;
            }
        }
    }

    private sealed class Lease : IPreparedTorrentPayloadLease
    {
        internal List<WindowsTorrentPayloadFile> Files { get; } = [];
        public void Remove(int index) => Files[index].Remove();
        public void Dispose()
        {
            foreach (var file in Files) file.Dispose();
        }
    }
}
