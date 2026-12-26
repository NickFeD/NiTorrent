using NiTorrent.Application.Abstractions;
using NiTorrent.Desktop.Contracts;

namespace NiTorrent.App.Services;

internal sealed class TorrentEngineSelectionService : ITorrentEngineSelectionService
{
    private readonly string _path;
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    public TorrentEngineChoice ActiveEngine { get; }
    public TorrentEngineChoice PreferredEngine { get; private set; }
    public bool IsLibtorrentAvailable { get; }
    public bool IsEnvironmentOverride { get; }

    public TorrentEngineSelectionService(IAppStorageService storage, bool libtorrentAvailable, string? environmentOverride)
    {
        _path = storage.GetLocalPath("torrent-engine.txt");
        IsLibtorrentAvailable = libtorrentAvailable;
        var fallback = libtorrentAvailable ? TorrentEngineChoice.Libtorrent : TorrentEngineChoice.MonoTorrent;
        PreferredEngine = ReadPreference() ?? fallback;
        IsEnvironmentOverride = !string.IsNullOrWhiteSpace(environmentOverride);
        if (IsEnvironmentOverride)
            ActiveEngine = Parse(environmentOverride!.Trim())
                ?? throw new InvalidOperationException($"Unknown torrent engine: {environmentOverride}");
        else
            ActiveEngine = PreferredEngine == TorrentEngineChoice.Libtorrent && !libtorrentAvailable
                ? TorrentEngineChoice.MonoTorrent : PreferredEngine;
    }

    private TorrentEngineChoice? ReadPreference()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            if (new FileInfo(_path).Length > 128) return null;
            return Parse(File.ReadAllText(_path).Trim());
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static TorrentEngineChoice? Parse(string value) => value.ToLowerInvariant() switch
    {
        "monotorrent" => TorrentEngineChoice.MonoTorrent,
        "libtorrent" => TorrentEngineChoice.Libtorrent,
        _ => null
    };

    public async Task SelectAsync(TorrentEngineChoice engine, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(engine)) throw new ArgumentOutOfRangeException(nameof(engine));
        if (engine == TorrentEngineChoice.Libtorrent && !IsLibtorrentAvailable)
            throw new InvalidOperationException("libtorrent недоступен в этой сборке.");
        await _saveGate.WaitAsync(ct).ConfigureAwait(false);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            await File.WriteAllTextAsync(temporary,
                engine == TorrentEngineChoice.Libtorrent ? "libtorrent" : "monotorrent", ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: true);
            PreferredEngine = engine;
        }
        finally
        {
            try { File.Delete(temporary); }
            finally { _saveGate.Release(); }
        }
    }
}
