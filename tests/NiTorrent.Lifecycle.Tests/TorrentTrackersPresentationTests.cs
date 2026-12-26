using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class TorrentTrackersPresentationTests
{
    [Fact]
    public void MissingFeatureExplainsUnsupportedWithoutBecomingBusy()
    {
        var vm = new TorrentTrackersViewModel(new NoFeatures(), new QueuedUi(), new());
        vm.SetTarget(Guid.NewGuid(), true);
        vm.Activate();
        Assert.False(vm.IsBusy);
        Assert.Empty(vm.Trackers);
        Assert.Contains("не поддерживаются", vm.Message);
        vm.Deactivate();
    }

    private sealed class NoFeatures : IEngineFeatures { }

    [Fact]
    public async Task TrackerTabTorrentAndTrayTransitionsReleaseLeasesAndRejectLateReplies()
    {
        var source = new Observations();
        var visibility = new DesktopObservationLifetime();
        var ui = new QueuedUi();
        var vm = new TorrentTrackersViewModel(source, ui, visibility);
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
        Assert.Empty(vm.Trackers);
        var second = source.Leases.Last();
        await second.Send(Snapshot(secondId, "second"));
        ui.Drain();
        Assert.Equal("second", Assert.Single(vm.Trackers).Key);
        await second.Send(Snapshot(firstId, "wrong-torrent"));
        ui.Drain();
        Assert.Equal("second", Assert.Single(vm.Trackers).Key);
        vm.SetTarget(secondId, false);
        Assert.True(second.Disposed);
        vm.SetTarget(secondId, true);
        var third = source.Leases.Last();
        visibility.SetVisible(false);
        Assert.True(third.Disposed);
        visibility.SetVisible(true);
        Assert.Equal(4, source.Leases.Count);
        Assert.True(vm.IsBusy);
        Assert.Equal("second", Assert.Single(vm.Trackers).Key);
        vm.Deactivate();
        Assert.All(source.Leases, lease => Assert.True(lease.Disposed));
        visibility.SetVisible(false);
        visibility.SetVisible(true);
        Assert.Equal(4, source.Leases.Count);
    }

    [Fact]
    public async Task TrackerRowsKeepSelectionAndDistinguishEmptyStaleAndUnsupported()
    {
        var source = new Observations();
        var ui = new QueuedUi();
        var vm = new TorrentTrackersViewModel(source, ui, new());
        var id = Guid.NewGuid();
        vm.SetTarget(id, true);
        vm.Activate();
        var lease = Assert.Single(source.Leases);
        await lease.Send(Snapshot(id, "tracker", TorrentTrackerStatus.Unknown));
        ui.Drain();
        var row = Assert.Single(vm.Trackers);
        vm.SelectedTracker = row;
        await lease.Send(Snapshot(id, "tracker", TorrentTrackerStatus.Working));
        ui.Drain();
        Assert.Same(row, Assert.Single(vm.Trackers));
        Assert.Same(row, vm.SelectedTracker);
        Assert.Equal("Работает", row.Status);
        await lease.Send(new(id, [], TorrentConnectionState.Disconnected));
        ui.Drain();
        Assert.Same(row, Assert.Single(vm.Trackers));
        Assert.Contains("последние", vm.Message);
        await lease.Send(Snapshot(id));
        ui.Drain();
        Assert.Empty(vm.Trackers);
        Assert.Null(vm.SelectedTracker);
        Assert.Equal("Трекеры не указаны", vm.Message);
        await lease.Send(new(id, [], TorrentConnectionState.Unsupported, "Движок не предоставляет трекеры"));
        ui.Drain();
        Assert.Equal("Движок не предоставляет трекеры", vm.Message);
        Assert.False(vm.IsBusy);
        vm.Deactivate();
    }

    [Fact]
    public void TrackerRowsPreserveUnknownTimesAndDistinguishWarningFailureAndDueTime()
    {
        var initial = new TorrentTrackerSnapshot("key", "http://localhost/announce", 2,
            TorrentTrackerStatus.Unknown, null, null, null, null);
        var row = new TorrentTrackerItemViewModel(initial);
        Assert.Equal("Ещё не обращались", row.Status);
        Assert.Equal("Группа 2", row.TierText);
        Assert.Equal("—", row.LastAnnounce);
        Assert.Equal("—", row.NextAnnounce);
        Assert.False(row.HasMessage);
        row.Update(initial with { Status = TorrentTrackerStatus.Working, LastAnnounceAgo = TimeSpan.FromSeconds(65),
            NextAnnounceIn = TimeSpan.Zero, Warning = "Ограниченное число пиров" });
        Assert.Equal("Работает", row.Status);
        Assert.Equal("1 мин 5 с назад", row.LastAnnounce);
        Assert.Equal("Ожидается", row.NextAnnounce);
        Assert.Equal("Ограниченное число пиров", row.Message);
        row.Update(initial with { Status = TorrentTrackerStatus.Offline, Failure = "Трекер недоступен", Warning = "Предупреждение" });
        Assert.Equal("Недоступен", row.Status);
        Assert.Equal("Трекер недоступен", row.Message);
    }

    private static TorrentTrackersSnapshot Snapshot(Guid id, string? key = null, TorrentTrackerStatus status = TorrentTrackerStatus.Working) =>
        new(id, key is null ? [] : [new(key, "http://localhost/announce", 1, status, null, null, null, null)], TorrentConnectionState.Connected);
    private sealed class QueuedUi : IUiDispatcher
    {
        private readonly Queue<Action> _pending = new();
        public bool TryEnqueue(Action action) { _pending.Enqueue(action); return true; }
        public Task EnqueueAsync(Action action, CancellationToken ct = default) { _pending.Enqueue(action); return Task.CompletedTask; }
        public void Drain() { while (_pending.TryDequeue(out var action)) action(); }
    }
    private sealed class Observations : IEngineFeatures, ITorrentObservationFeature<TorrentTrackersSnapshot>
    {
        public ITorrentObservationFeature<TorrentTrackersSnapshot>? Trackers => this;
        public EngineFeatureInfo Info { get; } = new("test.trackers", "Test feature");
        public List<Lease> Leases { get; } = [];
        public IDisposable Observe(Guid torrentId, Func<TorrentTrackersSnapshot, CancellationToken, Task> observer)
        {
            var lease = new Lease(torrentId, observer);
            Leases.Add(lease);
            return lease;
        }
    }
    private sealed class Lease(Guid torrentId, Func<TorrentTrackersSnapshot, CancellationToken, Task> observer) : IDisposable
    {
        public Guid TorrentId { get; } = torrentId;
        public bool Disposed { get; private set; }
        public Task Send(TorrentTrackersSnapshot snapshot) => observer(snapshot, default);
        public void Dispose() => Disposed = true;
    }
}
