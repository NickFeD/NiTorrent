using NiTorrent.Presentation.Features.Torrents;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class WorkspacePresentationTests
{
    [Fact]
    public void SplitterUsesContinuousWidthAndPreservesPreferenceWhenConstrained()
    {
        var state = new WorkspaceState();
        Assert.Equal(360, state.PreferredWidth);
        state.Resize(1392, true, -137);
        Assert.Equal(497, state.PreferredWidth);
        Assert.Equal(360, WorkspaceState.Limit(1008, true, state.PreferredWidth));
        Assert.Equal(497, WorkspaceState.Limit(1392, true, state.PreferredWidth));
        state.Resize(768, false, 48);
        Assert.Equal(449, state.PreferredWidth);
        state.Resize(768, false, 500);
        Assert.Equal(320, state.PreferredWidth);
        state.RestoreWidth(double.NaN);
        Assert.Equal(320, state.PreferredWidth);
        Assert.Equal(272, WorkspaceState.Limit(280, false, 360));
    }

    [Fact]
    public void ColumnDragTransfersSpaceAcrossOnlyVisibleColumnsAndResets()
    {
        var layout = new TableLayout<int>(0, new("Name", 200, 100, n => n),
            new("Rate", 120, 80, n => n, true), new("Progress", 130, 90, n => n));
        layout.Fit(500, false);
        Assert.Equal(new double[] { 250, 120, 130 }, layout.Widths);
        layout.Resize(0, 60);
        Assert.Equal(new double[] { 290, 80, 130 }, layout.Widths);
        layout.Fit(400, true);
        layout.Resize(0, -30);
        Assert.Equal(new double[] { 240, 0, 160 }, layout.Widths);
        layout.Fit(500, false);
        Assert.Equal(new double[] { 260, 80, 160 }, layout.Widths);
        layout.ResetWidths();
        layout.Fit(500, false);
        Assert.Equal(new double[] { 250, 120, 130 }, layout.Widths);
    }

    [Fact]
    public void SortingUsesRawNumbersKeepsTiesStableAndRestoresSourceOrder()
    {
        var layout = new TableLayout<(string Name, long? Size)>(0,
            new TableColumn<(string Name, long? Size)>("Size", 150, 80, item => item.Size));
        (string Name, long? Size)[] rows = [("a", 100), ("b", null), ("c", 2), ("d", 100)];
        string Names() => string.Concat(layout.Order(rows).Select(item => item.Name));
        layout.CycleSort(0);
        Assert.Equal("cadb", Names());
        layout.CycleSort(0);
        Assert.Equal("adcb", Names());
        layout.CycleSort(0);
        Assert.Equal("abcd", Names());
    }

    [Fact]
    public void SpeedWindowsKeepGapsReplaceSameSecondAndUseBothSeries()
    {
        var history = new SpeedHistory();
        for (int t = 0; t < 300; t++) history.Add(t, 1024, 0);
        history.Add(310, 1, 1);
        history.Add(310, 10, 6000);
        var minute = history.Window(310, 60);
        Assert.Equal(51, minute.Length);
        Assert.Equal(291, history.Window(310, 300).Length);
        Assert.Equal(6000, minute[^1].Up);
        Assert.Equal(10000, SpeedHistory.Scale(minute));
        Assert.Empty(history.Window(700, 300));
        Assert.True(SpeedHistory.Scale([]) > 0);
    }
}
