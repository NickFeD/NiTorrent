using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NiTorrent.Application.Abstractions;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Application.Torrents.Enum;
using NiTorrent.Domain.Torrents;

namespace NiTorrent.Torrents.Engines.Libtorrent;

/// <summary>Owns one in-process session. The gate protects native lifetime and command ordering.</summary>
internal sealed partial class LibtorrentEngine(IAppStorageService storage, ILogger<LibtorrentEngine> logger, TimeProvider? timeProvider = null)
    : ITorrentEngineLifecycle, ITorrentRuntimeGateway, ITorrentMetadataProvider, ITorrentRuntimeStatusProvider,
      ITorrentWorkspaceRuntime, ITorrentPayloadRuntime, IDisposable
{
    private readonly object _gate = new();
    private readonly HashSet<Guid> _selectionApplied = [];
    private LibtorrentSessionHandle? _session;
    private bool _accepting;
    private bool _disposed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is not null) return Task.CompletedTask;
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new PlatformNotSupportedException("The libtorrent adapter currently requires Windows x64.");
            _session = NativeMethods.Create();
            if (_session.IsInvalid)
            {
                _session.Dispose();
                _session = null;
                throw new InvalidOperationException("Could not create the native libtorrent session.");
            }
            _accepting = true;
            _lastPeriodicSave = _clock.GetTimestamp();
            _resumeWorker = RunResumeWorkerAsync(_resumeStop.Token);
            logger.LogInformation("Embedded libtorrent session started (Windows x64)");
        }
        return Task.CompletedTask;
    }

    public Task StopAcceptingWorkAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _accepting = false;
            if (!_disposed) _resumeStop.Cancel();
        }
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => SaveResumeOnStopAsync(cancellationToken);

    public void DisposeRuntime() => Dispose();

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _accepting = false;
            _disposed = true;
            _resumeStop.Cancel();
            _session?.Dispose();
            _session = null;
            _selectionApplied.Clear();
        }
        _resumeWorker.GetAwaiter().GetResult();
        _resumeStop.Dispose();
    }

    private JsonElement Call(string operation, JsonObject request, bool requireAdmission = true)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_session is null) throw new InvalidOperationException("Libtorrent is not initialized.");
            if (requireAdmission && !_accepting) throw new InvalidOperationException("Application is stopping.");
            var pointer = NativeMethods.Invoke(_session, operation, request.ToJsonString());
            if (pointer == 0) throw new InvalidOperationException("The native bridge could not allocate a response.");
            try
            {
                using var document = JsonDocument.Parse(Marshal.PtrToStringUTF8(pointer)!);
                var response = document.RootElement;
                if (!response.GetProperty("ok").GetBoolean())
                    throw new InvalidOperationException(response.GetProperty("error").GetString());
                return response.Clone();
            }
            finally { NativeMethods.FreeString(pointer); }
        }
    }

    private string TemporaryPath(string suffix)
    {
        var root = storage.GetCachePath(Path.Combine("Torrents", "libtorrent", "metadata"));
        storage.EnsureDirectory(root);
        return Path.Combine(root, Guid.NewGuid().ToString("N") + suffix);
    }

    private async Task<(string Source, string? TemporaryFile)> PrepareSourceAsync(TorrentSource source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (source)
        {
            case TorrentSource.Magnet magnet: return (magnet.Uri, null);
            case TorrentSource.TorrentFile file: return (Path.GetFullPath(file.Path), null);
            case TorrentSource.TorrentBytes bytes:
                var path = TemporaryPath(".torrent");
                try { await File.WriteAllBytesAsync(path, bytes.Bytes, ct).ConfigureAwait(false); }
                catch { File.Delete(path); throw; }
                return (path, path);
            default: throw new ArgumentOutOfRangeException(nameof(source));
        }
    }

    public async Task<TorrentMetadata> ExtractAsync(TorrentSource source, CancellationToken ct)
    {
        var metadataPath = TemporaryPath(".torrent");
        var prepared = await PrepareSourceAsync(source, ct).ConfigureAwait(false);
        var id = Guid.NewGuid();
        var begun = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            // Cleanup is idempotent even if native registration succeeds but its response fails.
            begun = true;
            Call("metadata_begin", new() { ["id"] = id.ToString(), ["source"] = prepared.Source,
                ["savePath"] = Path.GetDirectoryName(metadataPath), ["metadataPath"] = metadataPath });
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var result = Call("metadata_poll", new() { ["id"] = id.ToString() });
                if (result.GetProperty("ready").GetBoolean())
                {
                    var files = result.GetProperty("files").EnumerateArray()
                        .Where(f => !f.GetProperty("pad").GetBoolean())
                        .Select(f => new TorrentFileEntry(f.GetProperty("path").GetString()!, f.GetProperty("size").GetInt64(), true)).ToList();
                    var bytes = await File.ReadAllBytesAsync(result.GetProperty("torrentFile").GetString()!, ct).ConfigureAwait(false);
                    return new(result.GetProperty("infoHash").GetString()!, result.GetProperty("name").GetString()!, files.Sum(f => f.SizeByte), files)
                    { Source = new TorrentSource.TorrentBytes(bytes) };
                }
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            try
            {
                if (begun)
                {
                    lock (_gate)
                        if (_session is not null) Call("metadata_end", new() { ["id"] = id.ToString() }, false);
                }
            }
            finally
            {
                try { File.Delete(metadataPath); }
                finally { if (prepared.TemporaryFile is not null) File.Delete(prepared.TemporaryFile); }
            }
        }
    }

    public async Task AddAsync(Guid id, TorrentSource source, string savePath, CancellationToken ct)
    {
        var prepared = await PrepareSourceAsync(source, ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            var resumePath = TryResumePath(id);
            lock (_gate)
            {
                var request = new JsonObject { ["id"] = id.ToString(), ["source"] = prepared.Source, ["savePath"] = Path.GetFullPath(savePath) };
                if (_fastResumeEnabled && source is not TorrentSource.Magnet && resumePath is not null && File.Exists(resumePath))
                    request["resumePath"] = resumePath;
                var result = Call("add", request);
                _selectionApplied.Remove(id);
                // Keep the last usable checkpoint across another unexpected exit.
                if (!result.TryGetProperty("resumeLoaded", out var loaded) || !loaded.GetBoolean())
                    DeleteResumeFile(resumePath);
            }
        }
        finally { if (prepared.TemporaryFile is not null) File.Delete(prepared.TemporaryFile); }
    }

    public Task<bool> ExistsByIdAsync(Guid id)
    {
        lock (_gate)
        {
            if (_session is null) return Task.FromResult(false);
            var exists = Call("status_all", new(), false).GetProperty("statuses").EnumerateArray()
                .Any(r => r.GetProperty("id").GetGuid() == id);
            return Task.FromResult(exists);
        }
    }

    public async Task UpdateFileSelectionAsync(Guid id, List<TorrentFileEntry> torrentFiles, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var files = new JsonArray(torrentFiles.Select(f => (JsonNode)new JsonObject
        { ["path"] = f.FullPath.Replace('\\', '/'), ["priority"] = (int)f.Priority }).ToArray());
        lock (_gate)
        {
            Call("selection", new() { ["id"] = id.ToString(), ["files"] = files });
            _selectionApplied.Remove(id);
        }
        // File priorities may require asynchronous disk work. Keep upload mode until confirmed.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (Call("selection_ready", new() { ["id"] = id.ToString() }).GetProperty("ready").GetBoolean())
                {
                    _selectionApplied.Add(id);
                    return;
                }
            }
            await Task.Delay(25, ct).ConfigureAwait(false);
        }
    }

    public Task StartAsync(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_selectionApplied.Contains(id)) throw new InvalidOperationException("Apply file selection before starting the torrent.");
            Call("start", new() { ["id"] = id.ToString() });
        }
        return Task.CompletedTask;
    }

    public Task PauseAsync(Guid torrentId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Call("pause", new() { ["id"] = torrentId.ToString() });
        return Task.CompletedTask;
    }

    public Task RemoveAsync(Guid torrentId, bool deleteFiles, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            Call("remove", new() { ["id"] = torrentId.ToString(), ["deleteFiles"] = deleteFiles });
            _selectionApplied.Remove(torrentId);
            DeleteResumeFile(TryResumePath(torrentId));
        }
        return Task.CompletedTask;
    }

    public Task DetachPayloadAsync(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            Call("detach_payload", new() { ["id"] = id.ToString() });
            _selectionApplied.Remove(id);
            DeleteResumeFile(TryResumePath(id));
        }
        ct.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TorrentPayloadPath>> GetPayloadPathsAsync(Guid id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = Call("payload_paths", new() { ["id"] = id.ToString() }).GetProperty("files");
        var paths = rows.EnumerateArray().Select(row => new TorrentPayloadPath(
            row.GetProperty("path").GetString()!, row.GetProperty("file").GetString()!,
            row.GetProperty("size").GetInt64())).ToArray();
        return Task.FromResult<IReadOnlyList<TorrentPayloadPath>>(Array.AsReadOnly(paths));
    }

    public Task<IReadOnlyList<TorrentRuntimeStatus>> GetAllAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_session is null) return Task.FromResult<IReadOnlyList<TorrentRuntimeStatus>>([]);
            var rows = Call("status_all", new(), false).GetProperty("statuses").EnumerateArray().Select(MapStatus).ToArray();
            return Task.FromResult<IReadOnlyList<TorrentRuntimeStatus>>(rows);
        }
    }

    public async Task<TorrentRuntimeStatus?> GetAsync(Guid torrentId, CancellationToken ct) =>
        (await GetAllAsync(ct).ConfigureAwait(false)).FirstOrDefault(r => r.TorrentId == torrentId);

    private static TorrentRuntimeStatus MapStatus(JsonElement row) => new(row.GetProperty("id").GetGuid(),
        row.GetProperty("state").GetString() switch
        {
            "checking" => TorrentLifecycleState.Checking,
            "downloading" => TorrentLifecycleState.Downloading,
            "seeding" => TorrentLifecycleState.Seeding,
            "paused" => TorrentLifecycleState.Paused,
            "error" => TorrentLifecycleState.Error,
            _ => TorrentLifecycleState.Preparing
        }, row.GetProperty("error").GetString(), row.GetProperty("downloadSpeed").GetInt64(),
        row.GetProperty("uploadSpeed").GetInt64(), row.GetProperty("progress").GetDouble());

    internal void ApplySettings(JsonObject request, CancellationToken ct, bool? autoSaveLoadFastResume = null, int? intervalMinutes = null)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            Call("settings", request);
            if (autoSaveLoadFastResume is { } enabled && intervalMinutes is { } minutes)
                ConfigureResume(enabled, minutes);
        }
    }

    internal (int Registrations, int MetadataRegistrations) GetResourceCounts()
    {
        var response = Call("diagnostics", new(), false);
        return (response.GetProperty("registrations").GetInt32(), response.GetProperty("metadataRegistrations").GetInt32());
    }

    internal (int Sessions, int OutstandingResponses) GetAllocationCounts()
    {
        var response = Call("diagnostics", new(), false);
        return (response.GetProperty("liveSessions").GetInt32(), response.GetProperty("outstandingResponses").GetInt32());
    }
}
