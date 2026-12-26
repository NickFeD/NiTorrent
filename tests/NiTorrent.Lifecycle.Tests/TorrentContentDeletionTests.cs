using Microsoft.Extensions.Logging.Abstractions;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Domain.Torrents;
using NiTorrent.Infrastructure.Torrents;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class TorrentContentDeletionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConfirmationRejectsChangedCatalogOrRuntimePaths(bool changeCatalog)
    {
        await using var fixture = await DeletionFixture.CreateAsync();
        var preview = await fixture.Deletion.PrepareAsync(fixture.Id);
        Assert.Equal(3, preview.Items.Count);
        Assert.Empty(fixture.Files.Attempted);

        if (changeCatalog)
        {
            await fixture.Session.AddAsync(
                new(Guid.NewGuid(), "other", "Other", fixture.Storage.Root), new TorrentSource.Magnet("other"), default);
        }
        else
        {
            fixture.Runtime.Paths[0] = fixture.Runtime.Paths[0] with { AbsolutePath = @"C:\Changed\first" };
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Deletion.ConfirmAsync(preview.Token));
        Assert.False(fixture.Runtime.Detached);
        Assert.Empty(fixture.Files.Attempted);
        Assert.Null(await fixture.Deletion.GetReportAsync(fixture.Id));
    }

    [Fact]
    public async Task FileFailureRetainsStoppedRecordAndUnattemptedPaths()
    {
        await using var fixture = await DeletionFixture.CreateAsync();
        fixture.Files.FailIndex = 1;
        fixture.Files.BeforeRevalidate = async () =>
        {
            Assert.True(fixture.Runtime.Detached);
            var durableCatalog = new JsonTorrentRepository(fixture.Storage);
            var stored = await durableCatalog.GetByIdAsync(fixture.Id, default);
            Assert.NotNull(stored);
            Assert.Equal(TorrentDownloadStatus.Deleted, stored.Status);
            Assert.True(stored.DeleteFiles);
            Assert.NotNull(await fixture.Deletion.GetReportAsync(fixture.Id));
        };

        var preview = await fixture.Deletion.PrepareAsync(fixture.Id);
        var report = await fixture.Deletion.ConfirmAsync(preview.Token);
        Assert.Equal(new[] { 0, 1 }, fixture.Files.Attempted);
        Assert.False(report.Completed);
        Assert.Equal(new[]
        {
            TorrentContentDeletionFileState.Removed,
            TorrentContentDeletionFileState.Failed,
            TorrentContentDeletionFileState.UnknownOrUnattempted
        }, report.Files.Select(file => file.State));
        Assert.Same(report, await fixture.Deletion.GetReportAsync(fixture.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Deletion.ConfirmAsync(preview.Token));
        Assert.Equal(new[] { 0, 1 }, fixture.Files.Attempted);
    }

    [Fact]
    public async Task ReportWriteFailureStopsBeforeNextFileAndLeavesUnknownResult()
    {
        await using var fixture = await DeletionFixture.CreateAsync();
        fixture.Reports.FailWrite = 2;
        var preview = await fixture.Deletion.PrepareAsync(fixture.Id);

        await Assert.ThrowsAsync<IOException>(() => fixture.Deletion.ConfirmAsync(preview.Token));
        Assert.Equal(0, Assert.Single(fixture.Files.Attempted));
        var report = await fixture.Deletion.GetReportAsync(fixture.Id);
        Assert.NotNull(report);
        Assert.All(report.Files, file => Assert.Equal(TorrentContentDeletionFileState.UnknownOrUnattempted, file.State));
        Assert.False(report.Completed);
    }

    [Fact]
    public async Task CancellationAfterFirstFileStopsWithPartialReport()
    {
        await using var fixture = await DeletionFixture.CreateAsync();
        using var cancellation = new CancellationTokenSource();
        fixture.Files.AfterRemove = cancellation.Cancel;
        var preview = await fixture.Deletion.PrepareAsync(fixture.Id);

        var report = await fixture.Deletion.ConfirmAsync(preview.Token, cancellation.Token);
        Assert.Equal(0, Assert.Single(fixture.Files.Attempted));
        Assert.False(report.Completed);
        Assert.Equal(TorrentContentDeletionFileState.Removed, report.Files[0].State);
        Assert.All(report.Files.Skip(1),
            file => Assert.Equal(TorrentContentDeletionFileState.UnknownOrUnattempted, file.State));
        Assert.Same(report, await fixture.Deletion.GetReportAsync(fixture.Id));
    }

    [Fact]
    public async Task SuccessfulRemovalPersistsCompletedReportAndCleansCatalog()
    {
        await using var fixture = await DeletionFixture.CreateAsync();
        var preview = await fixture.Deletion.PrepareAsync(fixture.Id);
        var report = await fixture.Deletion.ConfirmAsync(preview.Token);

        Assert.True(report.Completed);
        Assert.Equal(new[] { 0, 1, 2 }, fixture.Files.Attempted);
        Assert.All(report.Files, file => Assert.Equal(TorrentContentDeletionFileState.Removed, file.State));
        Assert.Same(report, await fixture.Deletion.GetReportAsync(fixture.Id));
        var durableCatalog = new JsonTorrentRepository(fixture.Storage);
        Assert.Null(await durableCatalog.GetByIdAsync(fixture.Id, default));
    }

    private sealed class DeletionFixture : IAsyncDisposable
    {
        public Guid Id { get; } = Guid.NewGuid();
        public TemporaryStorage Storage { get; } = new();
        public TestPayloadRuntime Runtime { get; } = new();
        public TestPayloadFiles Files { get; } = new();
        public TestReportStore Reports { get; } = new();
        public TorrentSession Session { get; }
        public TorrentContentDeletion Deletion { get; }
        private readonly ITorrentRepository _repository;
        private Task _worker = Task.CompletedTask;

        private DeletionFixture()
        {
            _repository = new JsonTorrentRepository(Storage);
            Session = new(_repository, Runtime, new TestEngine(), NullLogger<TorrentSession>.Instance);
            Deletion = new(_repository, Session, Files, Reports);
        }

        public static async Task<DeletionFixture> CreateAsync()
        {
            var fixture = new DeletionFixture();
            await fixture._repository.AddAsync(new(fixture.Id, "hash", "Torrent", fixture.Storage.Root),
                new TorrentSource.Magnet("metadata"), default);
            fixture._worker = fixture.Session.RunAsync(default);
            return fixture;
        }

        public async ValueTask DisposeAsync()
        {
            Session.RequestStop();
            await _worker.WaitAsync(TimeSpan.FromSeconds(5));
            await Session.WaitForOperationsAsync(default).WaitAsync(TimeSpan.FromSeconds(5));
            Session.Dispose();
            Storage.Dispose();
        }
    }

    private sealed class TestPayloadRuntime : ITorrentRuntimeGateway, ITorrentPayloadRuntime
    {
        private readonly TestRuntime _runtime = new();

        public TorrentPayloadPath[] Paths { get; } =
            Enumerable.Range(1, 3).Select(index => new TorrentPayloadPath($"file{index}", $@"C:\Root\file{index}", index)).ToArray();
        public bool Detached { get; private set; }

        public Task<IReadOnlyList<TorrentPayloadPath>> GetPayloadPathsAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<TorrentPayloadPath>>(Paths);

        public async Task DetachPayloadAsync(Guid id, CancellationToken ct)
        {
            await _runtime.RemoveAsync(id, false, ct);
            Detached = true;
        }

        public Task<bool> ExistsByIdAsync(Guid id) => _runtime.ExistsByIdAsync(id);
        public Task AddAsync(Guid id, TorrentSource source, string path, CancellationToken ct) => _runtime.AddAsync(id, source, path, ct);
        public Task UpdateFileSelectionAsync(Guid id, List<TorrentFileEntry> files, CancellationToken ct) =>
            _runtime.UpdateFileSelectionAsync(id, files, ct);
        public Task StartAsync(Guid id, CancellationToken ct) => _runtime.StartAsync(id, ct);
        public Task PauseAsync(Guid id, CancellationToken ct) => _runtime.PauseAsync(id, ct);
        public Task RemoveAsync(Guid id, bool deleteFiles, CancellationToken ct) => _runtime.RemoveAsync(id, deleteFiles, ct);
    }

    private sealed class TestPayloadFiles : ITorrentPayloadFiles
    {
        public int FailIndex { get; set; } = -1;
        public Func<Task>? BeforeRevalidate { get; set; }
        public Action? AfterRemove { get; set; }
        public List<int> Attempted { get; } = [];

        public Task<IPreparedTorrentPayload> PrepareAsync(StoredTorrent target, IReadOnlyList<StoredTorrent> others,
            IReadOnlyList<TorrentPayloadPath> paths, CancellationToken ct) =>
            Task.FromResult<IPreparedTorrentPayload>(new Plan(this,
                paths.Select(path => new TorrentContentDeletionItem(path.AbsolutePath, path.Length)).ToArray()));

        private sealed class Plan(TestPayloadFiles owner, IReadOnlyList<TorrentContentDeletionItem> items) : IPreparedTorrentPayload
        {
            public IReadOnlyList<TorrentContentDeletionItem> Items => items;
            public async Task<IPreparedTorrentPayloadLease> RevalidateAsync(CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                if (owner.BeforeRevalidate is not null) await owner.BeforeRevalidate();
                return new Lease(owner);
            }
        }

        private sealed class Lease(TestPayloadFiles owner) : IPreparedTorrentPayloadLease
        {
            public void Remove(int index)
            {
                owner.Attempted.Add(index);
                if (index == owner.FailIndex) throw new IOException("Simulated file failure.");
                owner.AfterRemove?.Invoke();
            }

            public void Dispose() { }
        }
    }

    private sealed class TestReportStore : ITorrentDeletionReportStore
    {
        public int FailWrite { get; set; } = -1;
        private int _writes;
        private TorrentContentDeletionReport? _report;

        public Task SaveAsync(TorrentContentDeletionReport report, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (++_writes == FailWrite) throw new IOException("Simulated report write failure.");
            _report = report;
            return Task.CompletedTask;
        }

        public Task<TorrentContentDeletionReport?> GetAsync(Guid torrentId, CancellationToken ct) =>
            Task.FromResult(_report?.TorrentId == torrentId ? _report : null);
    }
}
