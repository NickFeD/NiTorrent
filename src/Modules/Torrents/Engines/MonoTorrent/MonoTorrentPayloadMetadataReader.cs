using MonoTorrent;
using MonoTorrent.BEncoding;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;

namespace NiTorrent.Torrents.Engines.MonoTorrent;

internal sealed class MonoTorrentPayloadMetadataReader : ITorrentPayloadMetadataReader
{
    public async Task<TorrentPayloadMetadata> ReadAsync(StoredTorrent stored, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bytes = stored.TorrentSource switch
        {
            TorrentSource.TorrentBytes source => source.Bytes,
            TorrentSource.TorrentFile source => await File.ReadAllBytesAsync(source.Path, ct).ConfigureAwait(false),
            _ => throw new InvalidOperationException("Не удалось подтвердить состав файлов по сохранённому .torrent.")
        };

        ct.ThrowIfCancellationRequested();
        var (name, paths, usesV2) = ReadFileLayout(BEncodedValue.Decode<BEncodedDictionary>(bytes), ct);
        var torrent = Torrent.Load(bytes);
        var hasV2 = torrent.InfoHashes.V2 is not null;
        if (!string.Equals(torrent.InfoHashes.V1OrV2.ToHex(), stored.Torrent.InfoHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Сохранённые метаданные относятся к другой раздаче.");
        if (hasV2 != usesV2 || name != torrent.Name || paths.Count != torrent.Files.Count ||
            !paths.SetEquals(torrent.Files.Select(file => file.Path.Replace('\\', '/'))))
            throw new InvalidOperationException("Не удалось подтвердить карту файлов BitTorrent.");
        if (torrent.PieceLength <= 0 || torrent.PieceCount <= 0)
            throw new InvalidOperationException("Метаданные содержат некорректную карту частей.");

        ct.ThrowIfCancellationRequested();
        var files = Array.AsReadOnly(torrent.Files.Select(file =>
            new TorrentPayloadMetadataFile(file.Path, file.Length, file.OffsetInTorrent, file.Padding)).ToArray());
        var hashes = hasV2 ? null : torrent.CreatePieceHashes();
        return new(torrent.Name, torrent.PieceLength, torrent.PieceCount, hasV2, files,
            piece => hashes?.GetHash(piece).V1Hash ?? throw new NotSupportedException("Требуются хеши BitTorrent v1."));
    }

    private static (string Name, HashSet<string> Paths, bool HasV2) ReadFileLayout(BEncodedDictionary metadata, CancellationToken ct)
    {
        if (!metadata.TryGetValue("info", out var infoValue) || infoValue is not BEncodedDictionary info)
            throw new InvalidOperationException("В сохранённых метаданных отсутствует секция info.");

        RequireRegularFile(info);
        var name = ReadPathPart(info["name"]);
        if (info.TryGetValue("name.utf-8", out var alternate) && name != ReadPathPart(alternate))
            throw InvalidLayout();
        if (info.TryGetValue("files", out var filesValue))
        {
            if (filesValue is not BEncodedList files)
                throw new InvalidOperationException("Метаданные содержат некорректный список файлов.");
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                if (file is not BEncodedDictionary entry)
                    throw new InvalidOperationException("Метаданные содержат некорректную запись файла.");
                RequireRegularFile(entry);
            }
        }

        var hasTree = info.TryGetValue("file tree", out var tree);
        if (!info.TryGetValue("meta version", out var version) && !hasTree) return (name, ReadV1Paths(info, name, ct), false);
        if (version is not BEncodedNumber { Number: 2 } || tree is not BEncodedDictionary directory)
            throw new InvalidOperationException("Метаданные содержат некорректное дерево файлов BitTorrent v2.");

        var paths = new HashSet<string>(StringComparer.Ordinal);
        CollectTreePaths(directory, "", 0, paths, ct);
        if (info.ContainsKey("pieces") && !paths.SetEquals(ReadV1Paths(info, name, ct))) throw InvalidLayout();
        return (name, paths, true);
    }

    private static HashSet<string> ReadV1Paths(BEncodedDictionary info, string name, CancellationToken ct)
    {
        var v1Paths = new HashSet<string>(StringComparer.Ordinal);
        if (!info.TryGetValue("files", out var filesValue))
        {
            v1Paths.Add(name);
            return v1Paths;
        }
        foreach (var value in (BEncodedList)filesValue)
        {
            ct.ThrowIfCancellationRequested();
            var file = (BEncodedDictionary)value;
            if (file.TryGetValue("attr", out var attributes) && attributes is BEncodedString attr && attr.Text.Contains('p'))
                continue;

            var path = ReadFilePath(file["path"]);
            if (file.TryGetValue("path.utf-8", out var alternate) && path != ReadFilePath(alternate))
                throw InvalidLayout();
            if (!v1Paths.Add(path)) throw InvalidLayout();
        }
        return v1Paths;
    }

    private static string ReadFilePath(BEncodedValue value) => value is BEncodedList { Count: > 0 } parts
        ? string.Join('/', parts.Select(ReadPathPart))
        : throw InvalidLayout();

    private static string ReadPathPart(BEncodedValue value) =>
        value is BEncodedString text && text.Text is { Length: > 0 } name &&
        !name.Contains('/') && !name.Contains('\\') && name is not ("." or "..")
            ? name
            : throw InvalidLayout();

    private static void CollectTreePaths(BEncodedDictionary node, string path, int depth, HashSet<string> paths,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (depth > 128 || node.Count == 0)
            throw InvalidLayout();

        foreach (var (key, value) in node)
        {
            if (value is not BEncodedDictionary child) throw InvalidLayout();
            var name = key.Text;
            if (name.Length == 0)
            {
                if (depth == 0 || node.Count != 1 || !paths.Add(path)) throw InvalidLayout();
                RequireRegularFile(child);
            }
            else
            {
                name = ReadPathPart(key);
                CollectTreePaths(child, depth == 0 ? name : path + '/' + name, depth + 1, paths, ct);
            }
        }
    }

    private static InvalidOperationException InvalidLayout() =>
        new("Метаданные содержат неоднозначную карту файлов BitTorrent.");

    private static void RequireRegularFile(BEncodedDictionary entry)
    {
        if (entry.ContainsKey("symlink path") ||
            (entry.TryGetValue("attr", out var value) && (value is not BEncodedString attr || attr.Text.Contains('l'))))
            throw new InvalidOperationException("Метаданные содержат символическую ссылку или неизвестный тип файла.");
    }
}
