using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Infrastructure.Torrents;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class TrackerObservationTests
{
    [Fact]
    public void TypedTrackerObservationValidatesArgumentsBeforeReading()
    {
        var provider = new Provider();
        using var source = Source(provider);
        var feature = source.Trackers!;
        Assert.Throws<ArgumentException>(() => feature.Observe(Guid.Empty, (_, _) => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => feature.Observe(Guid.NewGuid(), null!));
        Assert.Empty(provider.Calls);
        Assert.Equal(0, provider.CollectionCalls);
        Assert.Equal(0, provider.PeerCalls);
    }

    [Fact]
    public async Task SharedTrackerLeasesReadOnlyTheirTorrentAndStopAfterLastDisposal()
    {
        var provider = new Provider();
        using var source = Source(provider);
        var id = Guid.NewGuid();
        var first = new Inbox();
        var second = new TypedInbox();
        var lease1 = source.Observe(new(TorrentObservationKind.Trackers, id), first.Receive);
        var feature = Assert.IsAssignableFrom<ITorrentObservationFeature<TorrentTrackersSnapshot>>(source.Trackers);
        var lease2 = feature.Observe(id, second.Receive);
        await source.StartAsync(default);
        try
        {
            var one = await first.Next(TorrentConnectionState.Connected);
            var two = await second.Next(TorrentConnectionState.Connected);
            Assert.Same(one.Trackers!.Items, two.Items);
            Assert.Equal(id, two.TorrentId);
            Assert.Equal(id, one.Trackers!.TorrentId);
            Assert.Equal(1, provider.Calls[id]);
            Assert.Equal(0, provider.CollectionCalls);
            Assert.Equal(0, provider.PeerCalls);
            provider.Items.Clear();
            Assert.Equal("http://localhost/announce", Assert.Single(one.Trackers.Items).Uri);
            lease1.Dispose();
            lease2.Dispose();
            var calls = provider.Calls[id];
            await Task.Delay(1200);
            Assert.Equal(calls, provider.Calls[id]);
        }
        finally { lease1.Dispose(); lease2.Dispose(); await source.StopAsync(default); }
    }

    [Fact]
    public async Task TrackerFailureKeepsLastRowsWhilePeersAndCollectionContinueAndRecovers()
    {
        var provider = new Provider();
        using var source = Source(provider);
        var id = Guid.NewGuid();
        var first = new TypedInbox();
        var peers = new Inbox();
        var collection = new Inbox();
        var feature = source.Trackers!;
        using var lease = feature.Observe(id, first.Receive);
        using var peerLease = source.Observe(new(TorrentObservationKind.Peers, id), peers.Receive);
        using var listLease = source.Observe(new(TorrentObservationKind.Collection), collection.Receive);
        await source.StartAsync(default);
        try
        {
            await first.Next(TorrentConnectionState.Connected);
            provider.Fail = true;
            var stale = await first.Next(TorrentConnectionState.Disconnected);
            Assert.Equal("tracker", Assert.Single(stale.Items).Key);
            Assert.Equal(id, stale.TorrentId);
            Assert.Same(feature, source.Trackers);
            await SessionFixture.UntilAsync(() => provider.PeerCalls >= 2 && provider.CollectionCalls >= 2);
            Assert.Equal(id, (await peers.Next(TorrentConnectionState.Connected)).Peers!.TorrentId);
            await collection.Next(TorrentConnectionState.Connected);
            provider.Fail = false;
            var recovered = await first.Next(TorrentConnectionState.Connected);
            Assert.Null(recovered.Message);
            Assert.Equal(id, recovered.TorrentId);
            Assert.Same(feature, source.Trackers);
        }
        finally { await source.StopAsync(default); }
    }

    [Fact]
    public async Task TrackerWrongTorrentIsRejectedAndShutdownCancelsPendingRead()
    {
        var provider = new Provider { WrongId = true };
        using var source = Source(provider);
        var inbox = new TypedInbox();
        var id = Guid.NewGuid();
        using var lease = source.Trackers!.Observe(id, inbox.Receive);
        var waiting = await inbox.Next(TorrentConnectionState.Waiting);
        Assert.Equal(id, waiting.TorrentId);
        Assert.Empty(waiting.Items);
        Assert.NotNull(waiting.Message);
        await source.StartAsync(default);
        try
        {
            var failed = await inbox.Next(TorrentConnectionState.Disconnected);
            Assert.Empty(failed.Items);
            Assert.Equal(id, failed.TorrentId);
            Assert.NotNull(failed.Message);
            provider.Block = true;
            await provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await source.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(provider.Cancelled);
        }
        finally { await source.StopAsync(default); }
    }

    [Fact]
    public async Task MissingTrackerCapabilityExplainsUnsupportedWithoutReadingCollection()
    {
        var provider = new BasicProvider();
        using var source = Source(provider);
        var inbox = new Inbox();
        using var lease = source.Observe(new(TorrentObservationKind.Trackers, Guid.NewGuid()), inbox.Receive);
        await source.StartAsync(default);
        try
        {
            var result = await inbox.Next(TorrentConnectionState.Unsupported);
            Assert.False(string.IsNullOrWhiteSpace(result.Message));
            Assert.Null(result.Trackers);
            Assert.Equal(0, provider.CollectionCalls);
        }
        finally { await source.StopAsync(default); }
    }

    private static InMemoryTorrentRuntimeStateSource Source(ITorrentRuntimeStatusProvider provider) =>
        new(provider, NullLogger<InMemoryTorrentRuntimeStateSource>.Instance);
    private class BasicProvider : ITorrentRuntimeStatusProvider
    {
        public int CollectionCalls;
        public Task<IReadOnlyList<TorrentRuntimeStatus>> GetAllAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref CollectionCalls);
            return Task.FromResult<IReadOnlyList<TorrentRuntimeStatus>>([]);
        }
        public Task<TorrentRuntimeStatus?> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Provider : BasicProvider, ITorrentTrackersProvider, ITorrentPeersProvider
    {
        public ConcurrentDictionary<Guid, int> Calls { get; } = new();
        public List<TorrentTrackerSnapshot> Items { get; } =
            [new("tracker", "http://localhost/announce", 1, TorrentTrackerStatus.Unknown, null, null, null, null)];
        public volatile bool Fail, WrongId, Block, Cancelled;
        public int PeerCalls;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<TorrentTrackersSnapshot> GetTrackersAsync(Guid id, CancellationToken ct)
        {
            Calls.AddOrUpdate(id, 1, (_, n) => n + 1);
            if (Block)
            {
                Entered.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { Cancelled = ct.IsCancellationRequested; }
            }
            if (Fail) throw new IOException("Tracker read failed");
            return new(WrongId ? Guid.NewGuid() : id, Items, TorrentConnectionState.Connected);
        }
        public Task<TorrentPeersSnapshot> GetPeersAsync(Guid id, CancellationToken ct)
        {
            Interlocked.Increment(ref PeerCalls);
            return Task.FromResult(new TorrentPeersSnapshot(id, [], TorrentConnectionState.Connected));
        }
    }
    private sealed class Inbox
    {
        private readonly Channel<TorrentObservationSnapshot> _updates = Channel.CreateUnbounded<TorrentObservationSnapshot>();
        public Task Receive(TorrentObservationSnapshot snapshot, CancellationToken ct)
        {
            _updates.Writer.TryWrite(snapshot);
            return Task.CompletedTask;
        }
        public async Task<TorrentObservationSnapshot> Next(TorrentConnectionState state)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var value = await _updates.Reader.ReadAsync(deadline.Token);
                if (value.Connection == state) return value;
            }
        }
    }
    private sealed class TypedInbox
    {
        private readonly Channel<TorrentTrackersSnapshot> _updates = Channel.CreateUnbounded<TorrentTrackersSnapshot>();
        public Task Receive(TorrentTrackersSnapshot snapshot, CancellationToken ct)
        {
            _updates.Writer.TryWrite(snapshot);
            return Task.CompletedTask;
        }
        public async Task<TorrentTrackersSnapshot> Next(TorrentConnectionState state)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (true)
            {
                var value = await _updates.Reader.ReadAsync(deadline.Token);
                if (value.Connection == state) return value;
            }
        }
    }
}
