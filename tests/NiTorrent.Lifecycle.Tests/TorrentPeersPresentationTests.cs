using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class TorrentPeersPresentationTests
{
    [Fact]
    public void MissingFeatureExplainsUnsupportedWithoutBecomingBusy()
    {
        var vm = new TorrentPeersViewModel(new NoFeatures(), new QueuedUi(), new());
        vm.SetTarget(Guid.NewGuid(), true);
        vm.Activate();
        Assert.False(vm.IsBusy);
        Assert.Empty(vm.Peers);
        Assert.Contains("не поддерживаются", vm.Message);
        vm.Deactivate();
    }

    private sealed class NoFeatures : IEngineFeatures { }

    [Fact]
    public async Task TabTorrentAndTrayTransitionsReleaseLeasesAndRejectLateReplies()
    {
        var source = new Observations();
        var visibility = new DesktopObservationLifetime();
        var ui = new QueuedUi();
        var vm = new TorrentPeersViewModel(source, ui, visibility);
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        vm.SetTarget(firstId, false);
        vm.Activate();
        Assert.Empty(source.Leases);
        vm.SetTarget(firstId, true);
        var first = Assert.Single(source.Leases);
        Assert.Equal(firstId, first.TorrentId);
        await first.Send(Snapshot(firstId, "first"));
        vm.SetTarget(secondId, true);
        Assert.True(first.Disposed);
        ui.Drain();
        Assert.Empty(vm.Peers);
        var second = source.Leases.Last();
        await second.Send(Snapshot(secondId, "second"));
        ui.Drain();
        Assert.Equal("second", Assert.Single(vm.Peers).Key);
        await second.Send(Snapshot(firstId, "wrong-torrent"));
        ui.Drain();
        Assert.Equal("second", Assert.Single(vm.Peers).Key);
        vm.SetTarget(secondId, false);
        Assert.True(second.Disposed);
        vm.SetTarget(secondId, true);
        var third = source.Leases.Last();
        visibility.SetVisible(false);
        Assert.True(third.Disposed);
        visibility.SetVisible(true);
        Assert.Equal(4, source.Leases.Count);
        Assert.True(vm.IsBusy);
        Assert.Equal("second", Assert.Single(vm.Peers).Key);
        vm.Deactivate();
        Assert.All(source.Leases, lease => Assert.True(lease.Disposed));
        visibility.SetVisible(false);
        visibility.SetVisible(true);
        Assert.Equal(4, source.Leases.Count);
    }

    [Fact]
    public async Task UpdatesKeepRowsAndSelectionAndDistinguishEmptyStaleAndUnsupported()
    {
        var source = new Observations();
        var ui = new QueuedUi();
        var vm = new TorrentPeersViewModel(source, ui, new());
        var id = Guid.NewGuid();
        vm.SetTarget(id, true);
        vm.Activate();
        var lease = Assert.Single(source.Leases);
        await lease.Send(Snapshot(id, "peer", 100));
        ui.Drain();
        var row = Assert.Single(vm.Peers);
        vm.SelectedPeer = row;
        await lease.Send(Snapshot(id, "peer", 200));
        ui.Drain();
        Assert.Same(row, Assert.Single(vm.Peers));
        Assert.Same(row, vm.SelectedPeer);
        Assert.Equal(SizeFormatter.FormatSpeed(200), row.DownloadSpeed);
        await lease.Send(new(id, [], TorrentConnectionState.Disconnected));
        ui.Drain();
        Assert.Same(row, Assert.Single(vm.Peers));
        Assert.Contains("последние", vm.Message);
        await lease.Send(Snapshot(id));
        ui.Drain();
        Assert.Empty(vm.Peers);
        Assert.Null(vm.SelectedPeer);
        Assert.Equal("Нет подключённых пиров", vm.Message);
        await lease.Send(new(id, [], TorrentConnectionState.Unsupported, "Движок не предоставляет пиры"));
        ui.Drain();
        Assert.Equal("Движок не предоставляет пиры", vm.Message);
        Assert.False(vm.IsBusy);
        vm.Deactivate();
    }

    [Fact]
    public void UnknownPeerValuesRemainUnknownAndFlagsDescribeTheRemotePeer()
    {
        var row = new TorrentPeerItemViewModel(new("key", "[::1]:123", null, null, null, 0, true, true, true));
        Assert.Equal("—", row.Client);
        Assert.Equal("—", row.Progress);
        Assert.Equal("—", row.DownloadSpeed);
        Assert.Equal(SizeFormatter.FormatSpeed(0), row.UploadSpeed);
        Assert.Equal("Сид, Запрашивает данные, Ограничивает передачу нам", row.Flags);
    }

    private static TorrentPeersSnapshot Snapshot(Guid id, string? key = null, long speed = 0) =>
        new(id, key is null ? [] : [new(key, "127.0.0.1:123", "client", 50, speed, 0, false, false, false)], TorrentConnectionState.Connected);

    private sealed class QueuedUi : IUiDispatcher
    {
        private readonly Queue<Action> _pending = new();
        public bool TryEnqueue(Action action) { _pending.Enqueue(action); return true; }
        public Task EnqueueAsync(Action action, CancellationToken ct = default) { _pending.Enqueue(action); return Task.CompletedTask; }
        public void Drain() { while (_pending.TryDequeue(out var action)) action(); }
    }
    private sealed class Observations : IEngineFeatures, ITorrentObservationFeature<TorrentPeersSnapshot>
    {
        public ITorrentObservationFeature<TorrentPeersSnapshot>? Peers => this;
        public EngineFeatureInfo Info { get; } = new("test.peers", "Test feature");
        public List<Lease> Leases { get; } = [];
        public IDisposable Observe(Guid torrentId, Func<TorrentPeersSnapshot, CancellationToken, Task> observer)
        {
            var lease = new Lease(torrentId, observer);
            Leases.Add(lease);
            return lease;
        }
    }
    private sealed class Lease(Guid torrentId, Func<TorrentPeersSnapshot, CancellationToken, Task> observer) : IDisposable
    {
        public Guid TorrentId { get; } = torrentId;
        public bool Disposed { get; private set; }
        public Task Send(TorrentPeersSnapshot snapshot) => observer(snapshot, default);
        public void Dispose() => Disposed = true;
    }
}
