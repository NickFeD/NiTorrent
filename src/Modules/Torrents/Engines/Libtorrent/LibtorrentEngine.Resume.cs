using System.Text.Json;
using Microsoft.Extensions.Logging;
using NiTorrent.Application.Settings;

namespace NiTorrent.Torrents.Engines.Libtorrent;

internal sealed partial class LibtorrentEngine
{
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly CancellationTokenSource _resumeStop = new();
    private Task _resumeWorker = Task.CompletedTask;
    private bool _fastResumeEnabled = true;
    private TimeSpan _resumeInterval = TimeSpan.FromMinutes(LibtorrentSettings.DefaultFastResumeIntervalMinutes);
    private long _lastPeriodicSave;

    private bool CanAutoSave => _accepting && _fastResumeEnabled && _resumeInterval > TimeSpan.Zero;

    private void ConfigureResume(bool enabled, int minutes)
    {
        var interval = TimeSpan.FromMinutes(LibtorrentSettings.FastResumeIntervals.Contains(minutes)
            ? minutes : LibtorrentSettings.DefaultFastResumeIntervalMinutes);
        if (_fastResumeEnabled == enabled && _resumeInterval == interval) return;
        if (enabled && !_fastResumeEnabled) Call("resume_reset", new());
        _fastResumeEnabled = enabled;
        _resumeInterval = interval;
        _lastPeriodicSave = _clock.GetTimestamp();
        if (!enabled)
            foreach (var id in _selectionApplied) DeleteResumeFile(TryResumePath(id));
    }

    // A single reader serializes timer and event saves. The native alert queue
    // is shared with all bridge calls, so it must also be drained on idle sessions.
    private async Task RunResumeWorkerAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    Guid[] ids;
                    lock (_gate)
                    {
                        if (!CanAutoSave || _selectionApplied.Count == 0) continue;
                        var periodic = _clock.GetElapsedTime(_lastPeriodicSave) >= _resumeInterval;
                        ids = Call("resume_candidates", new() { ["periodic"] = periodic })
                            .GetProperty("ids").EnumerateArray().Select(row => row.GetGuid()).ToArray();
                        if (periodic) _lastPeriodicSave = _clock.GetTimestamp();
                    }
                    foreach (var id in ids)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            lock (_gate)
                            {
                                if (!CanAutoSave) break;
                                if (!_selectionApplied.Contains(id) ||
                                    !Call("resume_capture", new() { ["id"] = id.ToString() }).GetProperty("started").GetBoolean())
                                    continue;
                            }
                            await SaveSnapshotsAsync([id], true, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (IsResumeFailure(ex))
                        {
                            logger.LogWarning(ex, "Unable to capture progress for {TorrentId}", id);
                        }
                    }
                }
                catch (Exception ex) when (IsResumeFailure(ex))
                {
                    logger.LogWarning(ex, "Background resume snapshot failed");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    internal bool WasResumeLoaded(Guid id) =>
        Call("status", new() { ["id"] = id.ToString() }).GetProperty("status").GetProperty("resumeLoaded").GetBoolean();

    private string? TryResumePath(Guid id)
    {
        try { return Path.GetFullPath(storage.GetCachePath(Path.Combine("Torrents", "libtorrent", "resume", $"{id:N}.fastresume"))); }
        catch (Exception ex) when (IsResumeFailure(ex))
        {
            logger.LogWarning(ex, "Fast resume cache path is unavailable for {TorrentId}", id);
            return null;
        }
    }

    private void DeleteResumeFile(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (DirectoryNotFoundException) { } // No cache has been created yet.
        catch (Exception ex) when (IsResumeFailure(ex)) { logger.LogWarning(ex, "Fast resume cache cleanup failed for {Path}", path); }
    }

    private static bool IsResumeFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException;

    private async Task SaveResumeOnStopAsync(CancellationToken ct)
    {
        await StopAcceptingWorkAsync(ct).ConfigureAwait(false);
        await _resumeWorker.WaitAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        Guid[] ids;
        lock (_gate)
        {
            if (_session is null) return;
            if (!_fastResumeEnabled)
            {
                PauseOnStop();
                return;
            }
            try
            {
                ids = Call("resume_begin", new(), false).GetProperty("ids").EnumerateArray().Select(row => row.GetGuid()).ToArray();
            }
            catch (Exception ex) when (IsResumeFailure(ex))
            {
                logger.LogWarning(ex, "Fast resume preparation failed; pausing without a snapshot");
                PauseOnStop();
                return;
            }
        }

        await SaveSnapshotsAsync(ids, false, ct).ConfigureAwait(false);
    }

    private async Task SaveSnapshotsAsync(Guid[] ids, bool background, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(4));
        var pending = new Dictionary<Guid, (string Target, string Temporary)>();
        try
        {
            foreach (var id in ids)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var target = TryResumePath(id);
                if (target is null) continue;
                try
                {
                    storage.EnsureParentDirectory(target);
                    pending.Add(id, (target, target + "." + Guid.NewGuid().ToString("N") + ".tmp"));
                }
                catch (Exception ex) when (IsResumeFailure(ex))
                {
                    logger.LogWarning(ex, "Fast resume cache is unavailable for {TorrentId}", id);
                }
            }
            while (pending.Count > 0)
            {
                foreach (var (id, paths) in pending.ToArray())
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var finished = false;
                    try
                    {
                        // Serialize polling and publication with removal and settings changes.
                        lock (_gate)
                        {
                            if (background && (!CanAutoSave || !_selectionApplied.Contains(id))) return;
                            var response = Call("resume_poll", new() { ["id"] = id.ToString(), ["path"] = paths.Temporary }, background);
                            if (!response.GetProperty("ready").GetBoolean()) continue;
                            finished = true;
                            if (response.GetProperty("saved").GetBoolean())
                            {
                                File.Move(paths.Temporary, paths.Target, overwrite: true);
                                if (background) Call("resume_committed", new()
                                {
                                    ["id"] = id.ToString(),
                                    ["bytes"] = response.GetProperty("bytes").GetInt64(),
                                    ["pieces"] = response.GetProperty("pieces").GetInt32()
                                });
                            }
                        }
                    }
                    catch (Exception ex) when (IsResumeFailure(ex))
                    {
                        finished = true;
                        logger.LogWarning(ex, "Fast resume snapshot failed for {TorrentId}", id);
                    }
                    finally
                    {
                        if (finished)
                        {
                            DeleteResumeFile(paths.Temporary);
                            pending.Remove(id);
                        }
                    }
                }
                if (pending.Count > 0) await Task.Delay(50, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Fast resume snapshot deadline expired with {Count} torrents pending", pending.Count);
        }
        finally
        {
            foreach (var paths in pending.Values) DeleteResumeFile(paths.Temporary);
        }
    }

    private void PauseOnStop()
    {
        foreach (var row in Call("status_all", new(), false).GetProperty("statuses").EnumerateArray())
            Call("pause", new() { ["id"] = row.GetProperty("id").GetString() }, false);
    }
}
