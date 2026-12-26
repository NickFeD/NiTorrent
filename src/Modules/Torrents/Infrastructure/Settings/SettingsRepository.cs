using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using NiTorrent.Application.Abstractions;
using NiTorrent.Application.Settings;

namespace NiTorrent.Infrastructure.Settings;

public sealed class SettingsRepository(Lazy<AppJsonSettings> settings, IAppStorageService storage,
    ILogger<SettingsRepository> logger) : ISettingsRepository
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _dirty;
    private AppJsonSettings JsonSettings => settings.Value;

    public async Task<AppSettings> GetAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return Snapshot(); }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken ct, bool allowDeferredWrite = true)
    {
        var snapshot = settings.Copy();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var json = JsonSettings;
            try { await WriteAsync(snapshot, ct).ConfigureAwait(false); }
            catch (Exception ex) when (allowDeferredWrite && ex is (IOException or UnauthorizedAccessException))
            {
                _dirty = true;
                logger.LogError(ex, "Settings remain in memory and will be retried on next save");
            }
            json.MonoTorrent = snapshot.MonoTorrent;
            json.Libtorrent = snapshot.Libtorrent;
            json.CloseBehavior = snapshot.CloseBehavior;
        }
        finally { _gate.Release(); }
    }

    public async Task FlushAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { if (_dirty) await WriteAsync(Snapshot(), ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    private async Task WriteAsync(AppSettings snapshot, CancellationToken ct)
    {
        var path = storage.GetLocalPath("torrent_settings.json");
        storage.EnsureParentDirectory(path);
        var temporary = path + ".tmp";
        try
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot, Formatting.Indented));
            await using (var stream = File.Create(temporary))
            {
                await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
                await stream.FlushAsync(ct).ConfigureAwait(false);
                stream.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
            _dirty = false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { logger.LogWarning(ex, "Temporary settings cleanup failed"); }
        }
    }

    private AppSettings Snapshot()
    {
        var legacy = JsonSettings.EngineSettings ?? new MonoTorrentSettings();
        return new()
        {
            MonoTorrent = (JsonSettings.MonoTorrent ?? legacy) with { },
            Libtorrent = JsonSettings.Libtorrent is { } profile
                ? profile with { }
                : LibtorrentSettings.FromLegacy(legacy),
            CloseBehavior = JsonSettings.CloseBehavior
        };
    }
}
