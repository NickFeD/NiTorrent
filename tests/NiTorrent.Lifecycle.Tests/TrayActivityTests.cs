using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Application.Torrents.Enum;
using NiTorrent.Domain.Torrents;
using NiTorrent.Presentation.Tray;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class TrayActivityTests
{
    [Fact]
    public void SingleClickWaitsForTheSystemIntervalAndHideCancelsIt()
    {
        var sequence = new TrayClickSequence();
        sequence.Press();
        Assert.True(sequence.Release(1000, 650));
        Assert.Equal(1, sequence.Remaining(1649));
        Assert.Equal(0, sequence.Remaining(1650));
        sequence.Reset();
        Assert.Null(sequence.Remaining(2000));
    }

    [Fact]
    public void DoubleClickCancelsTheSingleAndIgnoresTheFinalRelease()
    {
        var sequence = new TrayClickSequence();
        Assert.True(sequence.Release(1000, 500));
        sequence.DoubleClick();
        Assert.Null(sequence.Remaining(1100));
        Assert.False(sequence.Release(1170, 500));
        Assert.Null(sequence.Remaining(1700));
        sequence.Press();
        Assert.True(sequence.Release(1900, 500));
        Assert.Equal(500, sequence.Remaining(1900));
    }

    [Fact]
    public void FreshPressIsAcceptedIfTheShellDidNotSendTheFinalRelease()
    {
        var sequence = new TrayClickSequence();
        sequence.DoubleClick();
        sequence.Press();
        Assert.True(sequence.Release(2000, 300));
        Assert.Equal(0, sequence.Remaining(2300));
    }

    [Fact]
    public void ActivityReportsObservedCompletionAndIgnoresPreexistingSeeds()
    {
        var state = new TrayActivityState();
        var downloaded = new TorrentListItem(Guid.NewGuid(), "a", "Observed download", "", 2048, TorrentDownloadStatus.Running);
        var old = new TorrentListItem(Guid.NewGuid(), "b", "Existing seed", "", 8192, TorrentDownloadStatus.Running);
        var oldStatus = new TorrentRuntimeStatus(old.Id, TorrentLifecycleState.Seeding, null, 0, 5, 100);
        var downloading = new TorrentRuntimeStatus(downloaded.Id, TorrentLifecycleState.Downloading, null, 2048, 10, 35);

        var live = state.Update([downloaded, old], Snapshot(downloading, oldStatus));
        var row = Assert.Single(live.Downloads);
        Assert.Equal("Observed download", row.Name);
        Assert.Equal(35, row.Progress);
        Assert.Null(live.RecentlyCompleted);
        Assert.True(live.CanChangeAll);
        Assert.False(live.ResumeAll);

        var completed = state.Update([downloaded, old], Snapshot(downloading with { Progress = 100, State = TorrentLifecycleState.Seeding }, oldStatus));
        Assert.Empty(completed.Downloads);
        Assert.StartsWith("Observed download", completed.RecentlyCompleted);
        Assert.Null(state.Update([old], Snapshot(oldStatus)).RecentlyCompleted);
    }

    [Fact]
    public void ActivityUsesPersistedIntentForResumeAndDisablesBulkWhenDisconnected()
    {
        var state = new TrayActivityState();
        var item = new TorrentListItem(Guid.NewGuid(), "a", "Download", "", 2048, TorrentDownloadStatus.Paused);
        var runtime = Snapshot(new TorrentRuntimeStatus(item.Id, TorrentLifecycleState.Paused, null, 0, 0, 35));
        var paused = state.Update([item], runtime);
        Assert.True(paused.CanChangeAll);
        Assert.True(paused.ResumeAll);

        var disconnected = state.Update([item], runtime with { Connection = TorrentConnectionState.Disconnected });
        Assert.False(disconnected.CanChangeAll);
        Assert.Empty(disconnected.Downloads);
        Assert.NotNull(disconnected.Message);
    }

    private static TorrentObservationSnapshot Snapshot(params TorrentRuntimeStatus[] statuses) =>
        new(statuses.ToDictionary(status => status.TorrentId), 2048, 0, TorrentConnectionState.Connected);
}
