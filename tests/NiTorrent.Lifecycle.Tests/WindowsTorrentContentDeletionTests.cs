using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MonoTorrent.BEncoding;
using NiTorrent.Application.Abstractions;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Domain.Torrents;
using NiTorrent.Infrastructure.DI;
using NiTorrent.Torrents.Contracts;
using NiTorrent.Torrents.Engines.Libtorrent;
using NiTorrent.Torrents.Engines.MonoTorrent;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class WindowsTorrentContentDeletionTests
{
    [Fact]
    public Task MonoTorrentRemovesOnlyConfirmedFiles() => RemoveConfirmedFilesAsync(libtorrent: false);

    [NativeLibtorrentFact]
    public Task LibtorrentRemovesOnlyConfirmedFiles() => RemoveConfirmedFilesAsync(libtorrent: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewRejectsWrongContentsOrPathsClaimedByAnotherTorrent(bool shared)
    {
        using var storage = new TemporaryStorage();
        using var files = new TestPayload();
        using var host = CreateHost(storage, libtorrent: false);
        var repository = host.Services.GetRequiredService<ITorrentRepository>();
        var session = host.Services.GetRequiredService<ITorrentSession>();
        var item = await SeedCatalogAsync(repository, files.Root);
        if (shared) await SeedCatalogAsync(repository, files.Root, other: true);
        else await File.WriteAllBytesAsync(files.First, [41]);

        await host.StartAsync();
        try
        {
            await ReadyAsync(session, item.Id);
            var deletion = host.Services.GetRequiredService<ITorrentContentDeletion>();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => deletion.PrepareAsync(item.Id));

            Assert.Contains(shared ? "другой раздачей" : "не совпадают", error.Message);
            Assert.True(await host.Services.GetRequiredService<ITorrentRuntimeGateway>().ExistsByIdAsync(item.Id));
            Assert.Equal(new byte[] { shared ? (byte)42 : (byte)41 }, await File.ReadAllBytesAsync(files.First));
            Assert.Equal(new byte[] { 43, 44 }, await File.ReadAllBytesAsync(files.Second));
            Assert.Null(await deletion.GetReportAsync(item.Id));
        }
        finally { await host.StopAsync(); }
    }

    private static async Task RemoveConfirmedFilesAsync(bool libtorrent)
    {
        using var storage = new TemporaryStorage();
        using var files = new TestPayload();
        using var host = CreateHost(storage, libtorrent);
        var repository = host.Services.GetRequiredService<ITorrentRepository>();
        var session = host.Services.GetRequiredService<ITorrentSession>();
        var deletion = host.Services.GetRequiredService<ITorrentContentDeletion>();
        var item = await SeedCatalogAsync(repository, files.Root);
        await host.StartAsync();
        try
        {
            await ReadyAsync(session, item.Id);
            var preview = await deletion.PrepareAsync(item.Id);
            Assert.Equal(new[] { files.First, files.Second }, preview.Items.Select(file => file.Path));
            Assert.Equal(new long[] { 1, 2 }, preview.Items.Select(file => file.Length));
            Assert.True(File.Exists(files.First));
            Assert.True(File.Exists(files.Second));
            Assert.Null(await deletion.GetReportAsync(item.Id));

            var result = await deletion.ConfirmAsync(preview.Token);

            Assert.True(result.Completed, result.Error);
            Assert.All(result.Files, file => Assert.Equal(TorrentContentDeletionFileState.Removed, file.State));
            Assert.False(File.Exists(files.First));
            Assert.False(File.Exists(files.Second));
            Assert.Equal(new byte[] { 7 }, await File.ReadAllBytesAsync(files.Neighbor));
            Assert.Null(await repository.GetByIdAsync(item.Id, default));
            var durable = await deletion.GetReportAsync(item.Id);
            Assert.True(durable!.Completed);
            Assert.Equal(result.Files, durable.Files);
        }
        finally { await host.StopAsync(); }
    }

    [Fact]
    public async Task FileRecreatedAfterConfirmationIsPreservedAcrossRestart()
    {
        using var storage = new TemporaryStorage();
        using var files = new TestPayload();
        Guid id;
        using (var host = CreateHost(storage, libtorrent: false))
        {
            var repository = host.Services.GetRequiredService<ITorrentRepository>();
            var session = host.Services.GetRequiredService<ITorrentSession>();
            var deletion = host.Services.GetRequiredService<ITorrentContentDeletion>();
            var item = await SeedCatalogAsync(repository, files.Root);
            id = item.Id;
            await host.StartAsync();
            try
            {
                await ReadyAsync(session, id);
                var preview = await deletion.PrepareAsync(id);
                var moved = files.First + ".original";
                File.Move(files.First, moved);
                await File.WriteAllBytesAsync(files.First, [42]);

                var failed = await deletion.ConfirmAsync(preview.Token);

                Assert.False(failed.Completed);
                Assert.NotNull(failed.Error);
                Assert.All(failed.Files, file => Assert.Equal(TorrentContentDeletionFileState.UnknownOrUnattempted, file.State));
                Assert.True(File.Exists(moved));
                Assert.Equal(new byte[] { 42 }, await File.ReadAllBytesAsync(files.First));
            }
            finally { await host.StopAsync(); }
        }
        using var restored = CreateHost(storage, libtorrent: false);
        await restored.StartAsync();
        try
        {
            var session = restored.Services.GetRequiredService<ITorrentSession>();
            await SessionFixture.UntilAsync(() => session.GetPreparations().TryGetValue(id, out var state) &&
                state.State == TorrentPreparationState.Failed);
            Assert.False(await restored.Services.GetRequiredService<ITorrentRuntimeGateway>().ExistsByIdAsync(id));
            Assert.NotNull(await restored.Services.GetRequiredService<ITorrentContentDeletion>().GetReportAsync(id));
            Assert.Equal(new byte[] { 42 }, await File.ReadAllBytesAsync(files.First));
            Assert.Equal(new byte[] { 43, 44 }, await File.ReadAllBytesAsync(files.Second));
        }
        finally { await restored.StopAsync(); }
    }

    private static IHost CreateHost(TemporaryStorage storage, bool libtorrent)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddTorrentPayloadMetadataReader();
        if (libtorrent) builder.Services.AddLibtorrentEngine();
        else builder.Services.AddMonoTorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        builder.Services.AddSingleton<ISettingsRepository>(new MemorySettings(new()
        {
            MonoTorrent = new() { AllowDht = false, AllowPortForwarding = false, AllowLocalPeerDiscovery = false },
            Libtorrent = new() { AllowDht = false, AllowPortForwarding = false, AllowLocalPeerDiscovery = false }
        }));
        return builder.Build();
    }

    private static async Task<TorrentDownload> SeedCatalogAsync(ITorrentRepository repository, string root, bool other = false)
    {
        static BEncodedDictionary Row(string name, int length) => new()
        {
            ["path"] = new BEncodedList { new BEncodedString(name) }, ["length"] = new BEncodedNumber(length)
        };
        var bytes = new BEncodedDictionary
        {
            ["info"] = new BEncodedDictionary
            {
                ["name"] = new BEncodedString("Bundle"), ["piece length"] = new BEncodedNumber(16384),
                ["pieces"] = new BEncodedString(System.Security.Cryptography.SHA1.HashData([42, 43, 44])),
                ["files"] = new BEncodedList { Row("first.bin", 1), Row("second.bin", 2) },
                ["private"] = new BEncodedNumber(other ? 1 : 0)
            }
        }.Encode();
        var metadata = MonoTorrent.Torrent.Load(bytes);
        var item = new TorrentDownload(Guid.NewGuid(), metadata.InfoHashes.V1OrV2.ToHex(), metadata.Name, root)
        {
            Status = other ? TorrentDownloadStatus.Deleted : TorrentDownloadStatus.Paused,
            DeleteFiles = other,
            FileEntries = metadata.Files.Select(file => new TorrentFileEntry(file.Path, file.Length, true)).ToList()
        };
        await repository.AddAsync(item, new TorrentSource.TorrentBytes(bytes), default);
        return item;
    }

    private static Task ReadyAsync(ITorrentSession session, Guid id) => SessionFixture.UntilAsync(() =>
        session.GetPreparations().TryGetValue(id, out var state) && state.State == TorrentPreparationState.Ready);

    private sealed class TestPayload : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!,
            "payload-" + Guid.NewGuid().ToString("N"));
        public string First => Path.Combine(Root, "Bundle", "first.bin");
        public string Second => Path.Combine(Root, "Bundle", "second.bin");
        public string Neighbor => Path.Combine(Root, "Bundle", "neighbor.bin");

        public TestPayload()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(First)!);
            File.WriteAllBytes(First, [42]);
            File.WriteAllBytes(Second, [43, 44]);
            File.WriteAllBytes(Neighbor, [7]);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
