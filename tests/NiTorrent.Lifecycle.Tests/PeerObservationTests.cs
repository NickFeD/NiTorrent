using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Infrastructure.Torrents;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class PeerObservationTests
{
    [Fact]
    public async Task PeerOnlyDiscoveryIsLazyAndEmptyConnectedIsSupported()
    {
        var provider = new Provider();
        provider.Items.Clear();
        using var source = new InMemoryTorrentRuntimeStateSource(provider, NullLogger<InMemoryTorrentRuntimeStateSource>.Instance);
        var feature = Assert.IsAssignableFrom<ITorrentObservationFeature<TorrentPeersSnapshot>>(source.Peers);
        Assert.Null(source.Trackers);
        Assert.Empty(provider.Calls);
        Assert.Equal(0, provider.CollectionCalls);
        Assert.Throws<ArgumentException>(() => feature.Observe(Guid.Empty, (_, _) => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => feature.Observe(Guid.NewGuid(), null!));
        Assert.Empty(provider.Calls);
        var id = Guid.NewGuid();
        var inbox = new TypedInbox();
        using var lease = feature.Observe(id, inbox.Receive);
        var waiting = await inbox.Next(TorrentConnectionState.Waiting);
        Assert.Equal(id, waiting.TorrentId);
        Assert.Empty(waiting.Items);
        Assert.Empty(provider.Calls);
        await source.StartAsync(default);
        try
        {
            var empty = await inbox.Next(TorrentConnectionState.Connected);
            Assert.Equal(id, empty.TorrentId);
            Assert.Empty(empty.Items);
            Assert.Same(feature, source.Peers);
            Assert.Null(source.Trackers);
        }
        finally { await source.StopAsync(default); }
        Assert.Throws<ObjectDisposedException>(() => feature.Observe(id, inbox.Receive));
    }

    [Fact]
    public async Task SharedPeerLeasesReadOnlyTheirTorrentAndStopAfterLastDisposal()
    {
        var provider = new Provider();
        using var source = new InMemoryTorrentRuntimeStateSource(provider, NullLogger<InMemoryTorrentRuntimeStateSource>.Instance);
        var id = Guid.NewGuid();
        var first = new Inbox();
        var second = new TypedInbox();
        var lease1 = source.Observe(new(TorrentObservationKind.Peers, id), first.Receive);
        var feature = Assert.IsAssignableFrom<ITorrentObservationFeature<TorrentPeersSnapshot>>(source.Peers);
        var lease2 = feature.Observe(id, second.Receive);
        await source.StartAsync(default);
        try
        {
            var one = await first.Next(TorrentConnectionState.Connected);
            var two = await second.Next(TorrentConnectionState.Connected);
            Assert.Same(one.Peers!.Items, two.Items);
            Assert.Equal(id, two.TorrentId);
            Assert.Equal(id, one.Peers!.TorrentId);
            Assert.Equal(1, provider.Calls[id]);
            Assert.Equal(0, provider.CollectionCalls);
            Assert.Equal("peer", Assert.Single(one.Peers.Items).Key);
            provider.Items.Clear();
            Assert.Single(one.Peers.Items);
            lease1.Dispose();
            lease2.Dispose();
            var calls = provider.Calls[id];
            await Task.Delay(1200);
            Assert.Equal(calls, provider.Calls[id]);
        }
        finally { lease1.Dispose(); lease2.Dispose(); await source.StopAsync(default); }
    }

    [Fact]
    public async Task PeerFailureKeepsLastRowsWhileOtherTorrentAndCollectionContinueThenRecovers()
    {
        var provider = new Provider();
        using var source = new InMemoryTorrentRuntimeStateSource(provider, NullLogger<InMemoryTorrentRuntimeStateSource>.Instance);
        var id = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var first = new TypedInbox();
        var other = new Inbox();
        var collection = new Inbox();
        var feature = source.Peers!;
        using var lease = feature.Observe(id, first.Receive);
        using var otherLease = source.Observe(new(TorrentObservationKind.Peers, otherId), other.Receive);
        using var listLease = source.Observe(new(TorrentObservationKind.Collection), collection.Receive);
        await source.StartAsync(default);
        try
        {
            await first.Next(TorrentConnectionState.Connected);
            Assert.Same(feature, source.Peers);
            provider.FailingId = id;
            var stale = await first.Next(TorrentConnectionState.Disconnected);
            Assert.Equal("peer", Assert.Single(stale.Items).Key);
            Assert.Equal(id, stale.TorrentId);
            Assert.Same(feature, source.Peers);
            Assert.Equal(otherId, (await other.Next(TorrentConnectionState.Connected)).Peers!.TorrentId);
            await collection.Next(TorrentConnectionState.Connected);
            await SessionFixture.UntilAsync(() => provider.CollectionCalls >= 2 && provider.Calls.GetValueOrDefault(otherId) >= 2);
            provider.FailingId = null;
            var recovered = await first.Next(TorrentConnectionState.Connected);
            Assert.Null(recovered.Message);
            Assert.Equal(id, recovered.TorrentId);
            Assert.Same(feature, source.Peers);
        }
        finally { await source.StopAsync(default); }
    }

    [Fact]
    public async Task WrongTorrentResultIsRejectedAndShutdownCancelsPendingPeerRead()
    {
        var provider = new Provider { WrongId = true };
        using var source = new InMemoryTorrentRuntimeStateSource(provider, NullLogger<InMemoryTorrentRuntimeStateSource>.Instance);
        var inbox = new TypedInbox();
        var id = Guid.NewGuid();
        using var lease = source.Peers!.Observe(id, inbox.Receive);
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

    private sealed class Provider : ITorrentRuntimeStatusProvider, ITorrentPeersProvider
    {
        public ConcurrentDictionary<Guid, int> Calls { get; } = new();
        public List<TorrentPeerSnapshot> Items { get; } = [new("peer", "127.0.0.1:1", "client", 50, 1, 2, false, false, false)];
        public Guid? FailingId;
        public volatile bool WrongId, Block, Cancelled;
        public int CollectionCalls;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<TorrentPeersSnapshot> GetPeersAsync(Guid id, CancellationToken ct)
        {
            Calls.AddOrUpdate(id, 1, (_, n) => n + 1);
            if (Block)
            {
                Entered.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { Cancelled = ct.IsCancellationRequested; }
            }
            if (FailingId == id) throw new IOException("Peer read failed");
            return new(WrongId ? Guid.NewGuid() : id, Items, TorrentConnectionState.Connected);
        }
        public Task<IReadOnlyList<TorrentRuntimeStatus>> GetAllAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref CollectionCalls);
            return Task.FromResult<IReadOnlyList<TorrentRuntimeStatus>>([]);
        }
        public Task<TorrentRuntimeStatus?> GetAsync(Guid id, CancellationToken ct) => throw new NotSupportedException();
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
        private readonly Channel<TorrentPeersSnapshot> _updates = Channel.CreateUnbounded<TorrentPeersSnapshot>();
        public Task Receive(TorrentPeersSnapshot snapshot, CancellationToken ct)
        {
            _updates.Writer.TryWrite(snapshot);
            return Task.CompletedTask;
        }
        public async Task<TorrentPeersSnapshot> Next(TorrentConnectionState state)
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
