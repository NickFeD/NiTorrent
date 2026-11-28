using System.Security.Cryptography;
using MonoTorrent;
using MonoTorrent.BEncoding;
using MonoTorrent.Client;
using MonoTorrent.Connections.Tracker;
using MonoTorrent.Trackers;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Infrastructure.Torrents;
using NiTorrent.Torrents.Contracts;
using ReusableTasks;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class MonoTorrentTrackerTests
{
    [Fact]
    public async Task TrackerReadReportsUnpreparedMissingFailedAndCancellationWithoutStartingEngine()
    {
        await using var f = new SessionFixture();
        var item = await f.AddAsync();
        var coordinator = new TorrentEngineCoordinator();
        var provider = new TorrentRuntimeStatusProvider(coordinator, f.Repository, f.Session);
        Assert.Equal(TorrentConnectionState.Waiting, (await provider.GetTrackersAsync(item.Id, default)).Connection);
        Assert.Equal("Торрент удалён", (await provider.GetTrackersAsync(Guid.NewGuid(), default)).Message);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetTrackersAsync(item.Id, cancelled.Token));
        f.Runtime.FailSelection = _ => true;
        await f.Host.StartAsync();
        await SessionFixture.UntilAsync(() => f.Session.GetPreparations().TryGetValue(item.Id, out var p) && p.State == TorrentPreparationState.Failed);
        var failed = await provider.GetTrackersAsync(item.Id, default);
        Assert.Equal(TorrentConnectionState.Disconnected, failed.Connection);
        Assert.False(string.IsNullOrWhiteSpace(failed.Message));
        Assert.False(coordinator.IsInitialized);
    }

    [Fact]
    public async Task RealMonoTorrentTrackerStateIsDetachedAndReadingNeverAnnounces()
    {
        await using var f = new SessionFixture();
        var item = await f.AddAsync();
        await f.Host.StartAsync();
        await SessionFixture.UntilAsync(() => f.Session.GetPreparations().TryGetValue(item.Id, out var p) && p.State == TorrentPreparationState.Ready);
        var coordinator = new TorrentEngineCoordinator();
        await coordinator.InitializeAsync(new EngineSettingsBuilder
        {
            CacheDirectory = Path.Combine(f.Storage.Root, "tracker-cache"),
            DhtEndPoint = null, AllowLocalPeerDiscovery = false, AllowPortForwarding = false,
            AutoSaveLoadDhtCache = false, AutoSaveLoadFastResume = false, AutoSaveLoadMagnetLinkMetadata = false,
            ListenEndPoints = new()
        }.ToSettings(), default);
        try
        {
            var torrent = Torrent.Load(new BEncodedDictionary
            {
                ["info"] = new BEncodedDictionary
                {
                    ["name"] = new BEncodedString("test.bin"), ["length"] = new BEncodedNumber(1),
                    ["piece length"] = new BEncodedNumber(16384), ["pieces"] = new BEncodedString(SHA1.HashData([42]))
                }
            }.Encode());
            var manager = await coordinator.Engine.AddAsync(torrent, f.Storage.Root);
            coordinator.AddTorrent(item.Id, manager);
            var provider = new TorrentRuntimeStatusProvider(coordinator, f.Repository, f.Session);
            Assert.Empty((await provider.GetTrackersAsync(item.Id, default)).Items);
            var connection = new CountingConnection("http://127.0.0.1:1/announce");
            var first = new Tracker(connection);
            await manager.TrackerManager.AddTrackerAsync(first);
            var backup = new Tracker(new CountingConnection("http://127.0.0.1:2/announce"));
            await manager.TrackerManager.AddTrackerAsync(backup);
            var initial = await provider.GetTrackersAsync(item.Id, default);
            Assert.Equal(2, initial.Items.Count);
            Assert.Equal(new[] { 1, 2 }, initial.Items.Select(t => t.Tier));
            Assert.All(initial.Items, row =>
            {
                Assert.Equal(TorrentTrackerStatus.Unknown, row.Status);
                Assert.Null(row.LastAnnounceAgo);
                Assert.Null(row.NextAnnounceIn);
            });
            Assert.Equal(0, connection.Calls);

            var announce = manager.TrackerManager.AnnounceAsync(first, default).AsTask();
            await connection.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var connecting = (await provider.GetTrackersAsync(item.Id, default)).Items.First();
            Assert.Equal(TorrentTrackerStatus.Connecting, connecting.Status);
            Assert.Null(connecting.NextAnnounceIn);
            connection.Release.SetResult();
            await announce.WaitAsync(TimeSpan.FromSeconds(5));
            var success = (await provider.GetTrackersAsync(item.Id, default)).Items.First();
            Assert.Equal(TorrentTrackerStatus.Working, success.Status);
            Assert.Equal("Tracker warning", success.Warning);
            Assert.NotNull(success.LastAnnounceAgo);
            Assert.Null(success.NextAnnounceIn); // The torrent remains stopped.
            var scheduled = TorrentRuntimeStatusProvider.MapTracker(first, manager.TrackerManager.Tiers[0], 0, 0, true);
            Assert.NotNull(scheduled.NextAnnounceIn);
            Assert.True(scheduled.NextAnnounceIn >= TimeSpan.Zero);
            Assert.Null(TorrentRuntimeStatusProvider.MapTracker(backup, manager.TrackerManager.Tiers[0], 0, 1, true).NextAnnounceIn);
            await provider.GetTrackersAsync(item.Id, default);
            await provider.GetTrackersAsync(item.Id, default);
            Assert.Equal(1, connection.Calls);
            Assert.Equal(TorrentTrackerStatus.Unknown, initial.Items.First().Status);

            connection.Fail = true;
            await manager.TrackerManager.AnnounceAsync(first, default);
            var failure = (await provider.GetTrackersAsync(item.Id, default)).Items.First();
            Assert.Equal(TorrentTrackerStatus.Offline, failure.Status);
            Assert.Equal("Tracker offline", failure.Failure);
            Assert.Equal(2, connection.Calls);
            Assert.Equal(TorrentTrackerStatus.Working, success.Status);
        }
        finally { coordinator.DisposeRuntime(); }
    }

    private sealed class CountingConnection(string uri) : ITrackerConnection
    {
        public Uri Uri { get; } = new(uri);
        public bool CanScrape => false;
        public int Calls;
        public bool Fail;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async ReusableTask<AnnounceResponse> AnnounceAsync(AnnounceRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            Entered.TrySetResult();
            await Release.Task.WaitAsync(ct);
            return new(Fail ? TrackerState.Offline : TrackerState.Ok, warningMessage: Fail ? "" : "Tracker warning", failureMessage: Fail ? "Tracker offline" : "");
        }
        public ReusableTask<ScrapeResponse> ScrapeAsync(ScrapeRequest request, CancellationToken ct) => throw new NotSupportedException();
    }
}
