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
using NiTorrent.Infrastructure.Torrents;
using NiTorrent.Torrents.Engines.MonoTorrent;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class MonoTorrentLifecycleTests
{
    [Fact]
    public async Task SettingsAdapterUsesMonoTorrentProfileAndRejectsLibtorrentProfile()
    {
        using var storage = new TemporaryStorage();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddMonoTorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        builder.Services.AddSingleton<ISettingsRepository>(new MemorySettings(new()
        {
            MonoTorrent = new()
            {
                MaximumDownloadRate = 1234, MaximumUploadRate = 2345,
                MaximumConnections = 45, MaximumOpenFiles = 67,
                MaximumDiskReadRate = 3456, MaximumDiskWriteRate = 4567,
                AllowDht = false, AllowLocalPeerDiscovery = false, AllowPortForwarding = false,
                AutoSaveLoadFastResume = false, AutoSaveLoadMagnetLinkMetadata = false
            },
            Libtorrent = new() { MaximumDownloadRate = 9876 }
        }));
        using var host = builder.Build();
        await host.Services.GetRequiredService<AppSettingsService>().InitializeAsync();
        var adapter = host.Services.GetRequiredService<IEngineSettingsService>();
        var coordinator = host.Services.GetRequiredService<TorrentEngineCoordinator>();
        Assert.Equal(EngineProfile.MonoTorrent, adapter.ActiveProfile);
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.ApplySettingsAsync(new LibtorrentSettings(), default));
        Assert.False(coordinator.IsInitialized);
        try
        {
            await adapter.InitializeAsync(default);
            var settings = coordinator.Engine.Settings;
            Assert.Equal(1234, settings.MaximumDownloadRate);
            Assert.Equal(2345, settings.MaximumUploadRate);
            Assert.Equal(45, settings.MaximumConnections);
            Assert.Equal(67, settings.MaximumOpenFiles);
            Assert.Equal(3456, settings.MaximumDiskReadRate);
            Assert.Equal(4567, settings.MaximumDiskWriteRate);
            Assert.Null(settings.DhtEndPoint);
            Assert.False(settings.AllowLocalPeerDiscovery);
            Assert.False(settings.AllowPortForwarding);
            Assert.False(settings.AutoSaveLoadFastResume);
            Assert.False(settings.AutoSaveLoadMagnetLinkMetadata);
            await adapter.ApplySettingsAsync(new MonoTorrentSettings
            {
                MaximumDownloadRate = 345, AllowDht = false,
                AllowLocalPeerDiscovery = false, AllowPortForwarding = false
            }, default);
            Assert.Equal(345, coordinator.Engine.Settings.MaximumDownloadRate);
        }
        finally { coordinator.DisposeRuntime(); }
    }

    [Fact]
    public async Task MissingMagnetMetadataCannotStartTransferWithoutApplyingFileSelection()
    {
        using var storage = new TemporaryStorage();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddMonoTorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        builder.Services.AddSingleton<ISettingsRepository>(new MemorySettings(new()
        {
            MonoTorrent = new() { AllowDht = false, AllowLocalPeerDiscovery = false, AllowPortForwarding = false }
        }));
        using var host = builder.Build();
        var repository = host.Services.GetRequiredService<ITorrentRepository>();
        var session = host.Services.GetRequiredService<ITorrentSession>();
        var hash = "1234567890123456789012345678901234567890";
        var item = new TorrentDownload(Guid.NewGuid(), hash, "Legacy magnet", storage.Root)
        {
            Status = TorrentDownloadStatus.Running,
            FileEntries = [new("test.bin", 1, false)]
        };
        await repository.AddAsync(item, new TorrentSource.Magnet("magnet:?xt=urn:btih:" + hash), default);
        await host.StartAsync();
        try
        {
            await SessionFixture.UntilAsync(() => session.GetPreparations().TryGetValue(item.Id, out var p) && p.State == TorrentPreparationState.Failed);
            Assert.Contains("Метаданные", session.GetPreparations()[item.Id].Error);
            Assert.Empty(host.Services.GetRequiredService<TorrentEngineCoordinator>().GetTorrentMap());
            var saved = await repository.GetByIdAsync(item.Id, default);
            Assert.Equal(TorrentDownloadStatus.Running, saved!.Status);
            Assert.False(Assert.Single(saved.FileEntries).IsSelected);
        }
        finally { await host.StopAsync(); }
    }

    [Fact]
    public void ResolvingCoreAndMetadataDoesNotReadStorageOrCreateEngine()
    {
        using var storage = new TemporaryStorage();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddMonoTorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        using var host = builder.Build();
        _ = host.Services.GetServices<IHostedService>().ToArray();
        _ = host.Services.GetRequiredService<ITorrentMetadataProvider>();
        var features = host.Services.GetRequiredService<IEngineFeatures>();
        Assert.NotNull(features.Peers);
        Assert.NotNull(features.Trackers);
        Assert.NotEqual(features.Peers.Info.Id, features.Trackers.Info.Id);
        Assert.False(string.IsNullOrWhiteSpace(features.Peers.Info.Description));
        Assert.False(string.IsNullOrWhiteSpace(features.Trackers.Info.Description));
        Assert.Same(features, host.Services.GetRequiredService<ITorrentObservations>());
        Assert.Same(features, host.Services.GetRequiredService<ITorrentRuntimeStateSource>());
        Assert.False(Directory.Exists(storage.Root));
        Assert.False(host.Services.GetRequiredService<TorrentEngineCoordinator>().IsInitialized);
    }

    [Fact]
    public async Task RealEngineRestoresWithoutUiAndPreservesFilesOnCollectionRemoval()
    {
        using var storage = new TemporaryStorage();
        using var host = CreateRemovalHost(storage);
        var repository = host.Services.GetRequiredService<ITorrentRepository>();
        var session = host.Services.GetRequiredService<ITorrentSession>();
        var metadata = CreateRemovalTorrent();
        var torrent = MonoTorrent.Torrent.Load(metadata);
        var item = new TorrentDownload(Guid.NewGuid(), torrent.InfoHashes.V1OrV2.ToHex(), "Test", storage.Root)
        {
            Status = TorrentDownloadStatus.Paused,
            FileEntries = [new("test.bin", 1, true)]
        };
        await repository.AddAsync(item, new TorrentSource.TorrentBytes(metadata), default);
        var file = Path.Combine(storage.Root, "test.bin");
        await File.WriteAllBytesAsync(file, [42]);
        await host.StartAsync();
        try
        {
            await SessionFixture.UntilAsync(() => session.GetPreparations().TryGetValue(item.Id, out var p) && p.State == TorrentPreparationState.Ready);
            var state = host.Services.GetRequiredService<ITorrentRuntimeStateSource>();
            using var observer = host.Services.GetRequiredService<NiTorrent.Torrents.Contracts.ITorrentObservations>()
                .Observe(new(NiTorrent.Torrents.Contracts.TorrentObservationKind.Collection), (_, _) => Task.CompletedTask);
            await SessionFixture.UntilAsync(() => state.TryGet(item.Id, out var s) && s.State == NiTorrent.Application.Torrents.Enum.TorrentLifecycleState.Stopped);
            observer.Dispose();
            var coordinator = host.Services.GetRequiredService<TorrentEngineCoordinator>();
            Assert.Single(coordinator.GetTorrentMap());
            await session.DeleteAsync(item.Id, false, default);
            await SessionFixture.UntilAsync(() => !session.GetPreparations().ContainsKey(item.Id));
            Assert.Null(await repository.GetByIdAsync(item.Id, default));
            Assert.Empty(coordinator.GetTorrentMap());
            Assert.Equal(new byte[] { 42 }, await File.ReadAllBytesAsync(file));
        }
        finally { await host.StopAsync(); }
        Assert.False(host.Services.GetRequiredService<TorrentEngineCoordinator>().IsInitialized);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MonoTorrentGatewayDetachesOrDeletesPayloadAsRequested(bool deleteFiles)
    {
        using var storage = new TemporaryStorage();
        using var host = CreateRemovalHost(storage);
        await host.StartAsync();
        try
        {
            await host.Services.GetRequiredService<ITorrentSession>().WaitForEngineAsync(default);
            var runtime = host.Services.GetRequiredService<ITorrentRuntimeGateway>();
            var id = Guid.NewGuid();
            var file = Path.Combine(storage.Root, "test.bin");
            await File.WriteAllBytesAsync(file, [42]);
            await runtime.AddAsync(id, new TorrentSource.TorrentBytes(CreateRemovalTorrent()), storage.Root, default);

            if (deleteFiles) await runtime.RemoveAsync(id, deleteFiles: true, default);
            else await Assert.IsAssignableFrom<ITorrentPayloadRuntime>(runtime).DetachPayloadAsync(id, default);

            Assert.False(await runtime.ExistsByIdAsync(id));
            if (deleteFiles) Assert.False(File.Exists(file));
            else
            {
                using var probe = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                Assert.Equal(42, probe.ReadByte());
            }
        }
        finally { await host.StopAsync(); }
    }

    private static IHost CreateRemovalHost(TemporaryStorage storage)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddMonoTorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        builder.Services.AddSingleton<ISettingsRepository>(new MemorySettings(new()
        {
            MonoTorrent = new() { AllowDht = false, AllowLocalPeerDiscovery = false, AllowPortForwarding = false }
        }));
        return builder.Build();
    }

    private static byte[] CreateRemovalTorrent()
    {
        var info = new BEncodedDictionary
        {
            ["name"] = new BEncodedString("test.bin"),
            ["length"] = new BEncodedNumber(1),
            ["piece length"] = new BEncodedNumber(16384),
            ["pieces"] = new BEncodedString(System.Security.Cryptography.SHA1.HashData([42]))
        };
        return new BEncodedDictionary { ["info"] = info }.Encode();
    }
}
