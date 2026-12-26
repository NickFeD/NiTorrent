using NiTorrent.App.Services;
using NiTorrent.Desktop.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class TorrentEngineSelectionTests
{
    [Theory]
    [InlineData(false, TorrentEngineChoice.MonoTorrent)]
    [InlineData(true, TorrentEngineChoice.Libtorrent)]
    public void MissingPreferenceUsesAvailableEngineWithoutWriting(bool available, TorrentEngineChoice expected)
    {
        using var storage = new TemporaryStorage();
        var selection = new TorrentEngineSelectionService(storage, available, null);
        Assert.Equal(expected, selection.ActiveEngine);
        Assert.Equal(expected, selection.PreferredEngine);
        Assert.False(Directory.Exists(storage.Root));
    }

    [Fact]
    public async Task SelectionPersistsBothWaysAndOnlyChangesActiveEngineOnNextStartup()
    {
        using var storage = new TemporaryStorage();
        Directory.CreateDirectory(storage.Root);
        var existingSettings = storage.GetLocalPath("torrent_settings.json");
        await File.WriteAllTextAsync(existingSettings, "existing settings must remain intact");
        var first = new TorrentEngineSelectionService(storage, true, null);
        await first.SelectAsync(TorrentEngineChoice.MonoTorrent);
        Assert.Equal(TorrentEngineChoice.Libtorrent, first.ActiveEngine);
        Assert.Equal(TorrentEngineChoice.MonoTorrent, first.PreferredEngine);
        var second = new TorrentEngineSelectionService(storage, true, null);
        Assert.Equal(TorrentEngineChoice.MonoTorrent, second.ActiveEngine);
        await second.SelectAsync(TorrentEngineChoice.Libtorrent);
        Assert.Equal(TorrentEngineChoice.MonoTorrent, second.ActiveEngine);
        Assert.Equal(TorrentEngineChoice.Libtorrent, new TorrentEngineSelectionService(storage, true, null).ActiveEngine);
        Assert.Equal("existing settings must remain intact", await File.ReadAllTextAsync(existingSettings));
        Assert.Empty(Directory.EnumerateFiles(storage.Root, "*.tmp"));
    }

    [Fact]
    public async Task EnvironmentOverrideWinsUntilRemovedButPreservesSavedChoice()
    {
        using var storage = new TemporaryStorage();
        var selection = new TorrentEngineSelectionService(storage, true, "libtorrent");
        await selection.SelectAsync(TorrentEngineChoice.MonoTorrent);
        var overridden = new TorrentEngineSelectionService(storage, true, "LIBTORRENT");
        Assert.True(overridden.IsEnvironmentOverride);
        Assert.Equal(TorrentEngineChoice.Libtorrent, overridden.ActiveEngine);
        Assert.Equal(TorrentEngineChoice.MonoTorrent, overridden.PreferredEngine);
        var normal = new TorrentEngineSelectionService(storage, true, null);
        Assert.False(normal.IsEnvironmentOverride);
        Assert.Equal(TorrentEngineChoice.MonoTorrent, normal.ActiveEngine);
    }

    [Fact]
    public async Task UnavailableLibtorrentFallsBackAndCannotBeSelected()
    {
        using var storage = new TemporaryStorage();
        await new TorrentEngineSelectionService(storage, true, null).SelectAsync(TorrentEngineChoice.Libtorrent);
        var selection = new TorrentEngineSelectionService(storage, false, null);
        Assert.Equal(TorrentEngineChoice.MonoTorrent, selection.ActiveEngine);
        Assert.Equal(TorrentEngineChoice.Libtorrent, selection.PreferredEngine);
        await Assert.ThrowsAsync<InvalidOperationException>(() => selection.SelectAsync(TorrentEngineChoice.Libtorrent));
        await selection.SelectAsync(TorrentEngineChoice.MonoTorrent);
        Assert.Equal(TorrentEngineChoice.MonoTorrent, new TorrentEngineSelectionService(storage, true, null).ActiveEngine);
    }

    [Fact]
    public async Task FailedSaveKeepsPreferenceAndCleansTemporaryFile()
    {
        using var storage = new TemporaryStorage();
        Directory.CreateDirectory(storage.GetLocalPath("torrent-engine.txt"));
        var selection = new TorrentEngineSelectionService(storage, true, null);
        var error = await Record.ExceptionAsync(() => selection.SelectAsync(TorrentEngineChoice.MonoTorrent));
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString() ?? "Save unexpectedly succeeded.");
        Assert.Equal(TorrentEngineChoice.Libtorrent, selection.PreferredEngine);
        Assert.Equal(TorrentEngineChoice.Libtorrent, selection.ActiveEngine);
        Assert.Empty(Directory.EnumerateFiles(storage.Root));
    }

    [Fact]
    public async Task CancelledSaveDoesNotCreatePreference()
    {
        using var storage = new TemporaryStorage();
        var selection = new TorrentEngineSelectionService(storage, true, null);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => selection.SelectAsync(TorrentEngineChoice.MonoTorrent, cancelled.Token));
        Assert.Equal(TorrentEngineChoice.Libtorrent, selection.PreferredEngine);
        Assert.False(Directory.Exists(storage.Root));
    }
}
