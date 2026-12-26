using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.Enum;
using NiTorrent.Domain.Torrents;
using NiTorrent.Infrastructure.Torrents;
using NiTorrent.Torrents.Contracts;
using NiTorrent.Torrents.Engines.Libtorrent;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class LibtorrentObservationTests
{
    [Fact]
    public void PeerMappingPreservesEndpointIdentityUnknownValuesAndRemoteFlags()
    {
        var id = Guid.NewGuid();
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            id, items = new object[]
            {
                new { endpoint = "[::1]:6881", client = (string?)null, progressPercent = (double?)null,
                    downloadSpeed = 12345678901L, uploadSpeed = 2L, isSeeder = false, isInterested = true, isChoking = false },
                new { endpoint = "127.0.0.1:6882", client = "Client", progressPercent = (double?)100,
                    downloadSpeed = 0L, uploadSpeed = 3L, isSeeder = true, isInterested = false, isChoking = true }
            }
        }));

        var rows = LibtorrentEngine.MapPeers(id, json.RootElement);

        Assert.Equal(new TorrentPeerSnapshot("[::1]:6881", "[::1]:6881", null, null,
            12345678901L, 2, false, true, false), rows[0]);
        Assert.Equal(new TorrentPeerSnapshot("127.0.0.1:6882", "127.0.0.1:6882", "Client", 100,
            0, 3, true, false, true), rows[1]);
    }

    [Theory]
    [InlineData("unknown", TorrentTrackerStatus.Unknown)]
    [InlineData("connecting", TorrentTrackerStatus.Connecting)]
    [InlineData("working", TorrentTrackerStatus.Working)]
    [InlineData("offline", TorrentTrackerStatus.Offline)]
    [InlineData("invalidResponse", TorrentTrackerStatus.InvalidResponse)]
    public void TrackerMappingPreservesStatusTierMessagesAndNullableTiming(string status, TorrentTrackerStatus expected)
    {
        var id = Guid.NewGuid();
        using var json = Trackers(id,
            Tracker("http://localhost/announce", 3, status, 0, "failure", "warning"),
            Tracker("udp://localhost:80/announce", 1));

        var rows = LibtorrentEngine.MapTrackers(id, json.RootElement);

        Assert.Equal(2, rows.Count);
        Assert.Equal("http://localhost/announce", rows[0].Uri);
        Assert.Equal(3, rows[0].Tier);
        Assert.Equal(expected, rows[0].Status);
        Assert.Equal(TimeSpan.Zero, rows[0].NextAnnounceIn);
        Assert.Null(rows[0].LastAnnounceAgo);
        Assert.Equal("failure", rows[0].Failure);
        Assert.Equal("warning", rows[0].Warning);
        Assert.Null(rows[1].NextAnnounceIn);
        Assert.Null(rows[1].LastAnnounceAgo);
        Assert.Null(rows[1].Failure);
        Assert.Null(rows[1].Warning);
    }

    [Fact]
    public void TrackerKeysRemainStableAcrossReorderingAndDistinguishDuplicateEntries()
    {
        var id = Guid.NewGuid();
        var first = Tracker("http://localhost/a", 1, next: 42);
        var second = Tracker("http://localhost/b", 1);
        var otherTier = Tracker("http://localhost/a", 2);
        using var original = Trackers(id, first, second, otherTier, first);
        using var reordered = Trackers(id, otherTier, second, first, first);

        var originalRows = LibtorrentEngine.MapTrackers(id, original.RootElement);
        var reorderedRows = LibtorrentEngine.MapTrackers(id, reordered.RootElement);

        Assert.Equal(4, originalRows.Select(row => row.Key).Distinct().Count());
        Assert.Equal(originalRows.Select(row => row.Key).Order(), reorderedRows.Select(row => row.Key).Order());
        Assert.Equal(originalRows[1].Key, reorderedRows[1].Key);
        Assert.Equal(originalRows[2].Key, reorderedRows[0].Key);
        Assert.Equal(TimeSpan.FromSeconds(42), originalRows[0].NextAnnounceIn);
    }

    [Fact]
    public void MappingRejectsWrongTorrentIdEvenForEmptyResponses()
    {
        var expected = Guid.NewGuid();
        using var response = Trackers(Guid.NewGuid());

        Assert.Throws<InvalidOperationException>(() => LibtorrentEngine.MapPeers(expected, response.RootElement));
        Assert.Throws<InvalidOperationException>(() => LibtorrentEngine.MapTrackers(expected, response.RootElement));
        Assert.Empty(LibtorrentEngine.MapPeers(response.RootElement.GetProperty("id").GetGuid(), response.RootElement));
        Assert.Empty(LibtorrentEngine.MapTrackers(response.RootElement.GetProperty("id").GetGuid(), response.RootElement));
    }

    [Theory]
    [InlineData("missing", TorrentConnectionState.Connected, "Торрент удалён")]
    [InlineData("deleted", TorrentConnectionState.Connected, "Торрент удалён")]
    [InlineData("engineFailed", TorrentConnectionState.Disconnected, "engine failure")]
    [InlineData("preparationFailed", TorrentConnectionState.Disconnected, "preparation failure")]
    [InlineData("waiting", TorrentConnectionState.Waiting, "Торрент подготавливается")]
    [InlineData("preparing", TorrentConnectionState.Waiting, "Торрент подготавливается")]
    [InlineData("runtimeMissing", TorrentConnectionState.Waiting, "Торрент подготавливается")]
    public async Task ObservationStatesMatchSessionWithoutLoadingNativeRuntime(string scenario,
        TorrentConnectionState expectedState, string expectedMessage)
    {
        using var storage = new TemporaryStorage();
        var repository = new JsonTorrentRepository(storage);
        var id = Guid.NewGuid();
        if (scenario != "missing")
            await repository.AddAsync(new(id, "hash", "Test", storage.Root)
            {
                Status = scenario == "deleted" ? TorrentDownloadStatus.Deleted : TorrentDownloadStatus.Paused
            }, new TorrentSource.TorrentBytes([1]), default);
        var session = new ObservationSession();
        if (scenario is "missing" or "deleted" or "engineFailed") session.Error = "engine failure";
        if (scenario is "engineFailed" or "preparationFailed")
            session.Preparations[id] = new(TorrentPreparationState.Failed, "preparation failure");
        if (scenario == "preparing") session.Preparations[id] = new(TorrentPreparationState.Preparing);
        if (scenario == "runtimeMissing") session.Preparations[id] = new(TorrentPreparationState.Ready);
        using var engine = new LibtorrentEngine(storage, NullLogger<LibtorrentEngine>.Instance);
        var provider = new LibtorrentStatusProvider(engine, repository, session);

        var peers = await provider.GetPeersAsync(id, default);
        var trackers = await provider.GetTrackersAsync(id, default);

        Assert.Equal(id, peers.TorrentId);
        Assert.Equal(id, trackers.TorrentId);
        Assert.Equal(expectedState, peers.Connection);
        Assert.Equal(expectedState, trackers.Connection);
        Assert.Equal(expectedMessage, peers.Message);
        Assert.Equal(expectedMessage, trackers.Message);
        Assert.Empty(peers.Items);
        Assert.Empty(trackers.Items);
    }

    [Theory]
    [InlineData(false, TorrentLifecycleState.Deleting)]
    [InlineData(true, TorrentLifecycleState.Error)]
    public async Task CollectionDistinguishesBlockedLegacyDeletionFromRemovalInProgress(bool deleteFiles,
        TorrentLifecycleState expected)
    {
        using var storage = new TemporaryStorage();
        var repository = new JsonTorrentRepository(storage);
        var id = Guid.NewGuid();
        await repository.AddAsync(new(id, "hash", "Test", storage.Root)
        {
            Status = TorrentDownloadStatus.Deleted,
            DeleteFiles = deleteFiles
        }, new TorrentSource.TorrentBytes([1]), default);
        var session = new ObservationSession();
        session.Preparations[id] = deleteFiles
            ? new(TorrentPreparationState.Failed, "Legacy file deletion blocked.")
            : new(TorrentPreparationState.Deleting);
        using var engine = new LibtorrentEngine(storage, NullLogger<LibtorrentEngine>.Instance);
        var provider = new LibtorrentStatusProvider(engine, repository, session);

        var item = Assert.Single(await provider.GetAllAsync(default));

        Assert.Equal(id, item.TorrentId);
        Assert.Equal(expected, item.State);
        Assert.Equal(session.Preparations[id].Error, item.ErrorMessage);
    }

    [Fact]
    public async Task CancellationPrecedesStorageAndNativeReads()
    {
        using var storage = new TemporaryStorage();
        using var engine = new LibtorrentEngine(storage, NullLogger<LibtorrentEngine>.Instance);
        var provider = new LibtorrentStatusProvider(engine, new JsonTorrentRepository(storage), new ObservationSession());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetPeersAsync(Guid.NewGuid(), cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetTrackersAsync(Guid.NewGuid(), cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => engine.ReadPeers(Guid.NewGuid(), cancellation.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => engine.ReadTrackers(Guid.NewGuid(), cancellation.Token));
        Assert.False(Directory.Exists(storage.Root));
    }

    private static object Tracker(string uri, int tier, string status = "unknown", long? next = null,
        string? failure = null, string? warning = null) =>
        new { uri, tier, status, nextAnnounceInSeconds = next, failure, warning };

    private static JsonDocument Trackers(Guid id, params object[] items) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new { id, items }));

    private sealed class ObservationSession : ITorrentSession
    {
        public string? Error;
        public Dictionary<Guid, TorrentPreparation> Preparations { get; } = [];
        public event Action? EngineStateChanged { add { } remove { } }
        public bool IsEngineReady => false;
        public string? EngineError => Error;
        public IReadOnlyDictionary<Guid, TorrentPreparation> GetPreparations() => Preparations;
        public Task WaitForEngineAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<T> UseEngineAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken ct) => throw new NotSupportedException();
        public Task AddAsync(TorrentDownload item, TorrentSource source, CancellationToken ct) => throw new NotSupportedException();
        public Task SetStateAsync(Guid id, TorrentDownloadStatus state, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteAsync(Guid id, bool deleteFiles, CancellationToken ct) => throw new NotSupportedException();
        public void Schedule(Guid id, bool priority = true) => throw new NotSupportedException();
        public void Retry(Guid id) => throw new NotSupportedException();
        public void RequestStop() => throw new NotSupportedException();
    }
}
