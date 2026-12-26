using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using MonoTorrent.BEncoding;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Enum;
using NiTorrent.Domain.Torrents;
using NiTorrent.Torrents.Engines.Libtorrent;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed partial class LibtorrentAdapterTests
{
    [NativeLibtorrentFact]
    public async Task FastResumeRestoresCheckedDataAndRetainsLastGoodSnapshot()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var bytes = FastResumeTorrent("resume.bin");
        await SaveCheckedResume(storage, id, "resume.bin", bytes);
        var cache = ResumeCache(storage, id);
        Assert.True(File.Exists(cache));
        Assert.NotEqual(0, new FileInfo(cache).Length);
        var source = Path.Combine(storage.Root, "source.torrent");
        await File.WriteAllBytesAsync(source, bytes);

        using var restored = CreateEngine(storage);
        await restored.StartAsync(default);
        var saved = await File.ReadAllBytesAsync(cache);
        await restored.ExtractAsync(new TorrentSource.TorrentBytes(bytes), default);
        Assert.Equal(saved, await File.ReadAllBytesAsync(cache));
        await restored.AddAsync(id, new TorrentSource.TorrentFile(source), storage.Root, default);

        Assert.True(restored.WasResumeLoaded(id));
        Assert.Equal(saved, await File.ReadAllBytesAsync(cache));
        await UntilAsync(async () => (await restored.GetAsync(id, default))?.Progress == 100);
        Assert.Equal(TorrentLifecycleState.Paused, (await restored.GetAsync(id, default))!.State);
        await restored.UpdateFileSelectionAsync(id, [new("resume.bin", 3, true)], default);
        await restored.StartAsync(id, default);
        await UntilAsync(async () => (await restored.GetAsync(id, default))?.State == TorrentLifecycleState.Seeding);
        Assert.Equal(new byte[] { 42, 43, 44 }, await File.ReadAllBytesAsync(Path.Combine(storage.Root, "resume.bin")));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(cache)!, "*.tmp"));
    }

    [NativeLibtorrentFact]
    public async Task FastResumeFailedAddPreservesCacheUntilSuccessfulRetry()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var cache = ResumeCache(storage, id);
        storage.EnsureParentDirectory(cache);
        await File.WriteAllTextAsync(cache, "old cache");
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.AddAsync(id, new TorrentSource.TorrentBytes([1]), storage.Root, default));

        Assert.Equal("old cache", await File.ReadAllTextAsync(cache));
        await engine.AddAsync(id, new TorrentSource.TorrentBytes(FastResumeTorrent("retry.bin")), storage.Root, default);
        Assert.False(engine.WasResumeLoaded(id));
        Assert.False(File.Exists(cache));
    }

    [NativeLibtorrentFact]
    public async Task FastResumeDisabledProfileSkipsLoadingAndSavingAndDiscardsOldCache()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var bytes = FastResumeTorrent("disabled.bin");
        await SaveCheckedResume(storage, id, "disabled.bin", bytes);
        Assert.True(File.Exists(ResumeCache(storage, id)));
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        var settings = new LibtorrentSettingsService(engine, new AppSettingsService(new MemorySettings()),
            NullLogger<LibtorrentSettingsService>.Instance);
        await settings.ApplySettingsAsync(new LibtorrentSettings
        {
            AutoSaveLoadFastResume = false, AllowDht = false, AllowPortForwarding = false, AllowLocalPeerDiscovery = false
        }, default);

        await engine.AddAsync(id, new TorrentSource.TorrentBytes(bytes), storage.Root, default);
        Assert.False(engine.WasResumeLoaded(id));
        Assert.False(File.Exists(ResumeCache(storage, id)));
        await CheckResumeTorrent(engine, id, "disabled.bin");
        await engine.StopAcceptingWorkAsync(default);
        await engine.StopAsync(default);

        Assert.False(File.Exists(ResumeCache(storage, id)));
        Assert.Equal(TorrentLifecycleState.Paused, (await engine.GetAsync(id, default))!.State);
    }

    [NativeLibtorrentFact]
    public async Task FastResumeCorruptCacheFallsBackToRegularCheckingAndIsConsumed()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var bytes = FastResumeTorrent("corrupt.bin");
        var cache = ResumeCache(storage, id);
        storage.EnsureParentDirectory(cache);
        await File.WriteAllTextAsync(cache, "invalid resume data");
        storage.EnsureDirectory(storage.Root);
        await File.WriteAllBytesAsync(Path.Combine(storage.Root, "corrupt.bin"), [42, 43, 44]);
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);

        await engine.AddAsync(id, new TorrentSource.TorrentBytes(bytes), storage.Root, default);

        Assert.False(engine.WasResumeLoaded(id));
        Assert.False(File.Exists(cache));
        await CheckResumeTorrent(engine, id, "corrupt.bin");
        Assert.Equal(100, (await engine.GetAsync(id, default))!.Progress);
    }

    [NativeLibtorrentFact]
    public async Task FastResumeChangedFileInvalidatesSnapshotAndRechecksActualData()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var bytes = FastResumeTorrent("changed.bin");
        await SaveCheckedResume(storage, id, "changed.bin", bytes);
        var payload = Path.Combine(storage.Root, "changed.bin");
        await File.WriteAllBytesAsync(payload, [1, 2, 3]);
        File.SetLastWriteTimeUtc(payload, DateTime.UtcNow.AddMinutes(1));
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);

        await engine.AddAsync(id, new TorrentSource.TorrentBytes(bytes), storage.Root, default);

        Assert.False(engine.WasResumeLoaded(id));
        Assert.False(File.Exists(ResumeCache(storage, id)));
        await engine.UpdateFileSelectionAsync(id, [new("changed.bin", 3, true)], default);
        await engine.StartAsync(id, default);
        await UntilAsync(async () => (await engine.GetAsync(id, default))?.State == TorrentLifecycleState.Downloading);
        Assert.Equal(0, (await engine.GetAsync(id, default))!.Progress);
    }

    [NativeLibtorrentFact]
    public async Task FastResumeRemovalClearsCacheWithAndWithoutPayloadDeletion()
    {
        using var storage = new TemporaryStorage();
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        foreach (var deleteFiles in new[] { false, true })
        {
            var id = Guid.NewGuid();
            await engine.AddAsync(id, new TorrentSource.TorrentBytes(FastResumeTorrent("remove.bin")), storage.Root, default);
            var cache = ResumeCache(storage, id);
            storage.EnsureParentDirectory(cache);
            await File.WriteAllTextAsync(cache, "stale cache");

            await engine.RemoveAsync(id, deleteFiles, default);

            Assert.False(File.Exists(cache));
            Assert.False(await engine.ExistsByIdAsync(id));
        }
    }

    [NativeLibtorrentFact]
    public async Task FastResumeUnavailableDirectoryDoesNotPreventAddOrShutdown()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var cache = ResumeCache(storage, id);
        storage.EnsureParentDirectory(Path.GetDirectoryName(cache)!);
        await File.WriteAllTextAsync(Path.GetDirectoryName(cache)!, "blocked directory");
        var bytes = FastResumeTorrent("unwritable.bin");
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        await AddCheckedResumeTorrent(engine, storage, id, "unwritable.bin", bytes);

        await engine.StopAcceptingWorkAsync(default);
        await engine.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(6));

        Assert.Equal(TorrentLifecycleState.Paused, (await engine.GetAsync(id, default))!.State);
        Assert.False(File.Exists(cache));
        Assert.Equal("blocked directory", await File.ReadAllTextAsync(Path.GetDirectoryName(cache)!));
    }

    [NativeLibtorrentFact]
    public async Task FastResumeOneFailedReplacementDoesNotPreventOtherSnapshotsOrLeaveTemporaryFiles()
    {
        using var storage = new TemporaryStorage();
        var blockedId = Guid.NewGuid();
        var goodId = Guid.NewGuid();
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        await AddCheckedResumeTorrent(engine, storage, blockedId, "blocked.bin", FastResumeTorrent("blocked.bin"));
        await AddCheckedResumeTorrent(engine, storage, goodId, "good.bin", FastResumeTorrent("good.bin"));
        Directory.CreateDirectory(ResumeCache(storage, blockedId));

        await engine.StopAcceptingWorkAsync(default);
        await engine.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(6));

        Assert.True(File.Exists(ResumeCache(storage, goodId)));
        Assert.True(Directory.Exists(ResumeCache(storage, blockedId)));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(ResumeCache(storage, goodId))!, "*.tmp"));
    }

    [NativeLibtorrentFact]
    public async Task FastResumeCompletionSurvivesUncleanExitAndIdleTicksDoNotRewriteIt()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var bytes = FastResumeTorrent("complete.bin");
        var cache = ResumeCache(storage, id);
        var clock = new ResumeClock();
        using (var engine = new LibtorrentEngine(storage, NullLogger<LibtorrentEngine>.Instance, clock))
        {
            await engine.StartAsync(default);
            storage.EnsureDirectory(storage.Root);
            await File.WriteAllBytesAsync(Path.Combine(storage.Root, "complete.bin"), [42, 43, 44]);
            await engine.AddAsync(id, new TorrentSource.TorrentBytes(bytes), storage.Root, default);
            await engine.UpdateFileSelectionAsync(id, [new("complete.bin", 3, true)], default);
            await engine.StartAsync(id, default);
            await UntilAsync(() => Task.FromResult(File.Exists(cache)));
            Assert.Equal(TorrentLifecycleState.Seeding, (await engine.GetAsync(id, default))!.State);
            File.SetLastWriteTimeUtc(cache, DateTime.UtcNow.AddDays(-1));
            var published = File.GetLastWriteTimeUtc(cache);
            clock.Advance(5);
            await clock.WaitForReadAsync();
            await Task.Delay(200);
            Assert.Equal(published, File.GetLastWriteTimeUtc(cache));
            // Dispose without StopAsync. No shutdown snapshot can mask a failed background save.
        }
        using var restored = CreateEngine(storage);
        await restored.StartAsync(default);
        await restored.AddAsync(id, new TorrentSource.TorrentBytes(bytes), storage.Root, default);
        Assert.True(restored.WasResumeLoaded(id));
        await UntilAsync(async () => (await restored.GetAsync(id, default))?.Progress == 100);
        Assert.Equal(TorrentLifecycleState.Paused, (await restored.GetAsync(id, default))!.State);
    }

    [NativeLibtorrentFact]
    public async Task FastResumeIntervalRetriesUnpublishedChangesAndRemovalWins()
    {
        using var storage = new TemporaryStorage();
        var clock = new ResumeClock();
        using var engine = new LibtorrentEngine(storage, NullLogger<LibtorrentEngine>.Instance, clock);
        var id = Guid.NewGuid();
        var cache = ResumeCache(storage, id);
        await engine.StartAsync(default);
        await ApplyInterval(engine, 10);
        Directory.CreateDirectory(cache);
        await AddCheckedResumeTorrent(engine, storage, id, "retry-live.bin", FastResumeTorrent("retry-live.bin"));
        // Allow the event's replacement to fail because the destination is a directory.
        await clock.WaitForReadAsync();
        await clock.WaitForReadAsync();
        Directory.Delete(cache);
        clock.Advance(9);
        await clock.WaitForReadAsync();
        Assert.False(File.Exists(cache));
        clock.Advance(1);
        await UntilAsync(() => Task.FromResult(File.Exists(cache)));
        Assert.Equal(TorrentLifecycleState.Paused, (await engine.GetAsync(id, default))!.State);
        await engine.RemoveAsync(id, false, default);
        await engine.StopAsync(default);
        Assert.False(File.Exists(cache));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(cache)!, "*.tmp"));
    }

    [NativeLibtorrentFact]
    public async Task FastResumeShutdownOnlySuppressesEventsAndStillPublishesOnStop()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var cache = ResumeCache(storage, id);
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        await ApplyInterval(engine, 0);
        await AddCheckedResumeTorrent(engine, storage, id, "exit.bin", FastResumeTorrent("exit.bin"));
        await Task.Delay(1500);
        Assert.False(File.Exists(cache));
        await engine.StopAsync(default);
        Assert.True(File.Exists(cache));
    }

    [NativeLibtorrentFact]
    public async Task FastResumeLiveDisableClearsSnapshotAndReenableResavesUnchangedProgress()
    {
        using var storage = new TemporaryStorage();
        var id = Guid.NewGuid();
        var cache = ResumeCache(storage, id);
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        await AddCheckedResumeTorrent(engine, storage, id, "pause.bin", FastResumeTorrent("pause.bin"));
        await UntilAsync(() => Task.FromResult(File.Exists(cache)));
        await ApplyInterval(engine, 5, false);
        Assert.False(File.Exists(cache));
        await engine.StartAsync(id, default);
        await engine.PauseAsync(id, default);
        await Task.Delay(1500);
        Assert.False(File.Exists(cache));
        await ApplyInterval(engine, 5);
        await UntilAsync(() => Task.FromResult(File.Exists(cache)));
        await ApplyInterval(engine, 5, false);
        await engine.StopAsync(default);
        Assert.False(File.Exists(cache));
    }

    private static Task ApplyInterval(LibtorrentEngine engine, int minutes, bool enabled = true) =>
        new LibtorrentSettingsService(engine, new AppSettingsService(new MemorySettings()),
            NullLogger<LibtorrentSettingsService>.Instance).ApplySettingsAsync(new LibtorrentSettings
            {
                AutoSaveLoadFastResume = enabled, FastResumeIntervalMinutes = minutes,
                AllowDht = false, AllowPortForwarding = false, AllowLocalPeerDiscovery = false
            }, default);

    private sealed class ResumeClock : TimeProvider
    {
        private long _ticks;
        private int _reads;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp()
        {
            Interlocked.Increment(ref _reads);
            return Interlocked.Read(ref _ticks);
        }
        public void Advance(int minutes) => Interlocked.Add(ref _ticks, TimeSpan.FromMinutes(minutes).Ticks);
        public Task WaitForReadAsync()
        {
            var reads = Volatile.Read(ref _reads);
            return UntilAsync(() => Task.FromResult(Volatile.Read(ref _reads) > reads));
        }
    }

    private static string ResumeCache(TemporaryStorage storage, Guid id) =>
        storage.GetCachePath(Path.Combine("Torrents", "libtorrent", "resume", $"{id:N}.fastresume"));

    private static byte[] FastResumeTorrent(string name) => new BEncodedDictionary
    {
        ["info"] = new BEncodedDictionary
        {
            ["name"] = new BEncodedString(name), ["length"] = new BEncodedNumber(3),
            ["piece length"] = new BEncodedNumber(16384),
            ["pieces"] = new BEncodedString(SHA1.HashData([42, 43, 44]))
        }
    }.Encode();

    private static async Task SaveCheckedResume(TemporaryStorage storage, Guid id, string name, byte[] bytes)
    {
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        await AddCheckedResumeTorrent(engine, storage, id, name, bytes);
        await engine.StopAcceptingWorkAsync(default);
        await engine.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(6));
    }

    private static async Task AddCheckedResumeTorrent(LibtorrentEngine engine, TemporaryStorage storage,
        Guid id, string name, byte[] bytes)
    {
        storage.EnsureDirectory(storage.Root);
        await File.WriteAllBytesAsync(Path.Combine(storage.Root, name), [42, 43, 44]);
        await engine.AddAsync(id, new TorrentSource.TorrentBytes(bytes), storage.Root, default);
        await CheckResumeTorrent(engine, id, name);
    }

    private static async Task CheckResumeTorrent(LibtorrentEngine engine, Guid id, string name)
    {
        await engine.UpdateFileSelectionAsync(id, [new(name, 3, true)], default);
        await engine.StartAsync(id, default);
        await UntilAsync(async () => (await engine.GetAsync(id, default))?.State == TorrentLifecycleState.Seeding);
        await engine.PauseAsync(id, default);
    }
}
