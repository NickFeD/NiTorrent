using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using MonoTorrent.BEncoding;
using NiTorrent.Application.Abstractions;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.Enum;
using NiTorrent.Domain.Torrents;
using NiTorrent.Infrastructure.DI;
using NiTorrent.Torrents.Engines.Libtorrent;
using NiTorrent.Torrents.Contracts;
using Microsoft.Extensions.Logging;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed partial class LibtorrentAdapterTests
{
    [Fact]
    public async Task SettingsAdapterRejectsMonoTorrentProfileBeforeLoadingNativeSession()
    {
        using var storage = new TemporaryStorage();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddLibtorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        using var host = builder.Build();
        var adapter = host.Services.GetRequiredService<IEngineSettingsService>();

        Assert.Equal(EngineProfile.Libtorrent, adapter.ActiveProfile);
        await Assert.ThrowsAsync<ArgumentException>(() => adapter.ApplySettingsAsync(new MonoTorrentSettings(), default));
        Assert.False(Directory.Exists(storage.Root));
    }

    [Fact]
    public void ResolvingLibtorrentServicesDoesNotReadStorageOrLoadNativeSession()
    {
        using var storage = new TemporaryStorage();
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddLibtorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        using var host = builder.Build();

        _ = host.Services.GetRequiredService<ITorrentMetadataProvider>();
        _ = host.Services.GetRequiredService<ITorrentRuntimeGateway>();
        _ = host.Services.GetRequiredService<ITorrentRuntimeStatusProvider>();
        var features = host.Services.GetRequiredService<IEngineFeatures>();
        Assert.NotNull(features.Peers);
        Assert.NotNull(features.Trackers);
        Assert.Same(features.Peers, features.Peers);
        Assert.Same(features.Trackers, features.Trackers);
        Assert.Same(features, host.Services.GetRequiredService<IEngineFeatures>());
        Assert.Same(features, host.Services.GetRequiredService<ITorrentRuntimeStateSource>());
        Assert.IsAssignableFrom<ITorrentPeersProvider>(host.Services.GetRequiredService<ITorrentRuntimeStatusProvider>());
        Assert.IsAssignableFrom<ITorrentTrackersProvider>(host.Services.GetRequiredService<ITorrentRuntimeStatusProvider>());
        Assert.Same(features, host.Services.GetRequiredService<ITorrentObservations>());

        Assert.False(Directory.Exists(storage.Root));
    }

    [NativeLibtorrentFact]
    public async Task TypedObservationLeasesReadPausedTorrentWithLocalTrackerAndEmptyPeers()
    {
        using var storage = new TemporaryStorage();
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var tracker = $"http://127.0.0.1:{((System.Net.IPEndPoint)listener.LocalEndpoint).Port}/announce";
        var bytes = CreateTorrent(tracker);
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNiTorrentInfrastructure();
        builder.Services.AddLibtorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        builder.Services.AddSingleton<ISettingsRepository>(new MemorySettings(new()
        {
            Libtorrent = new() { AllowDht = false, AllowLocalPeerDiscovery = false, AllowPortForwarding = false }
        }));
        using var host = builder.Build();
        var repository = host.Services.GetRequiredService<ITorrentRepository>();
        var torrent = MonoTorrent.Torrent.Load(bytes);
        var item = new TorrentDownload(Guid.NewGuid(), torrent.InfoHashes.V1OrV2.ToHex(), "Observation", storage.Root)
        {
            Status = TorrentDownloadStatus.Paused,
            FileEntries = torrent.Files.Select(f => new TorrentFileEntry(f.Path, f.Length, true)).ToList()
        };
        await repository.AddAsync(item, new TorrentSource.TorrentBytes(bytes), default);
        var features = host.Services.GetRequiredService<IEngineFeatures>();
        var peers = new TaskCompletionSource<TorrentPeersSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var trackers = new TaskCompletionSource<TorrentTrackersSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var peerLease = features.Peers!.Observe(item.Id, (value, ct) =>
        {
            if (value.Connection == TorrentConnectionState.Connected) peers.TrySetResult(value);
            return Task.CompletedTask;
        });
        using var trackerLease = features.Trackers!.Observe(item.Id, (value, ct) =>
        {
            if (value.Connection == TorrentConnectionState.Connected) trackers.TrySetResult(value);
            return Task.CompletedTask;
        });
        await host.StartAsync();
        try
        {
            var peerSnapshot = await peers.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var trackerSnapshot = await trackers.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(item.Id, peerSnapshot.TorrentId);
            Assert.Empty(peerSnapshot.Items);
            Assert.Equal(item.Id, trackerSnapshot.TorrentId);
            var row = Assert.Single(trackerSnapshot.Items);
            Assert.Equal(tracker, row.Uri);
            Assert.Equal(1, row.Tier);
            Assert.Equal(TorrentTrackerStatus.Unknown, row.Status);
            Assert.Null(row.LastAnnounceAgo);
            Assert.Null(row.NextAnnounceIn);
            Assert.Null(row.Failure);
            Assert.Null(row.Warning);
            Assert.False(listener.Pending());
            var status = await host.Services.GetRequiredService<ITorrentRuntimeStatusProvider>().GetAsync(item.Id, default);
            Assert.Equal(TorrentLifecycleState.Paused, status!.State);
            var engine = host.Services.GetRequiredService<LibtorrentEngine>();
            Assert.Throws<InvalidOperationException>(() => engine.ReadPeers(Guid.NewGuid(), default));
            Assert.Throws<InvalidOperationException>(() => engine.ReadTrackers(Guid.NewGuid(), default));
        }
        finally { await host.StopAsync(); }
    }

    [NativeLibtorrentFact]
    public async Task NativeCompositionSupportsPreviewListPauseAndCatalogRestore()
    {
        using var storage = new TemporaryStorage();
        IHost BuildHost()
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddNiTorrentInfrastructure();
            builder.Services.AddLibtorrentEngine();
            builder.Services.AddSingleton<IAppStorageService>(storage);
            builder.Services.AddSingleton<ISettingsRepository>(new MemorySettings(new()
            {
                Libtorrent = new() { AllowDht = false, AllowLocalPeerDiscovery = false, AllowPortForwarding = false }
            }));
            return builder.Build();
        }

        Guid id;
        using (var host = BuildHost())
        {
            await host.StartAsync();
            try
            {
                var module = host.Services.GetRequiredService<ITorrentsModule>();
                var source = new TorrentSource.TorrentBytes(CreateTorrent());
                var preview = await module.PreviewAsync(source).WaitAsync(TimeSpan.FromSeconds(10));
                Assert.False(preview.AlreadyExists);
                Assert.Equal("Пакет", preview.Name);
                preview.Files[0].Priority = TorrentFilePriority.High;
                preview.Files[1].IsSelected = false;
                var item = await module.AddAsync(source, storage.Root, preview.Files);
                id = item.Id;
                Assert.Equal(id, Assert.Single(await module.GetAllAsync()).Id);
                await module.PauseAsync(id);
                var status = host.Services.GetRequiredService<ITorrentRuntimeStatusProvider>();
                await UntilAsync(async () => (await status.GetAsync(id, default))?.State == TorrentLifecycleState.Paused);
            }
            finally { await host.StopAsync(); }
        }
        using (var host = BuildHost())
        {
            await host.StartAsync();
            try
            {
                var module = host.Services.GetRequiredService<ITorrentsModule>();
                var item = Assert.Single(await module.GetAllAsync());
                Assert.Equal(id, item.Id);
                Assert.Equal(TorrentDownloadStatus.Paused, item.Status);
                var saved = await host.Services.GetRequiredService<ITorrentRepository>().GetByIdAsync(id, default);
                Assert.Equal(new[] { TorrentFilePriority.High, TorrentFilePriority.DoNotDownload }, saved!.FileEntries.Select(f => f.Priority));
                var status = host.Services.GetRequiredService<ITorrentRuntimeStatusProvider>();
                await UntilAsync(async () => (await status.GetAsync(id, default))?.State == TorrentLifecycleState.Paused);
                await module.DeleteAsync(id, false);
                await UntilAsync(async () => (await module.GetAllAsync()).Count == 0);
            }
            finally { await host.StopAsync(); }
        }
    }

    [NativeLibtorrentFact]
    public async Task NativeMetadataPreservesUnicodePathsSizesAndPortableSource()
    {
        using var storage = new TemporaryStorage();
        var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        try
        {
            var bytes = CreateTorrent();
            var fromBytes = await engine.ExtractAsync(new TorrentSource.TorrentBytes(bytes), default);
            Directory.CreateDirectory(storage.Root);
            var torrentFile = Path.Combine(storage.Root, "метаданные.torrent");
            await File.WriteAllBytesAsync(torrentFile, bytes);
            var fromFile = await engine.ExtractAsync(new TorrentSource.TorrentFile(torrentFile), default);

            Assert.Equal("Пакет", fromBytes.Name);
            Assert.Equal(3, fromBytes.TotalSize);
            Assert.Equal(fromBytes.InfoHash, fromFile.InfoHash);
            Assert.Equal(40, fromBytes.InfoHash.Length);
            Assert.Equal(new[] { "один.bin", "папка/два.bin" },
                fromBytes.Files.Select(file => Normalize(file.FullPath)));
            Assert.Equal(MonoTorrent.Torrent.Load(bytes).Files.Select(file => Normalize(file.Path)),
                fromBytes.Files.Select(file => Normalize(file.FullPath)));
            Assert.Equal(new long[] { 1, 2 }, fromBytes.Files.Select(file => file.SizeByte));
            Assert.All(fromBytes.Files, file => Assert.True(file.IsSelected));
            Assert.Equal(fromBytes.Files.Select(file => file.FullPath), fromFile.Files.Select(file => file.FullPath));
            var portableSource = Assert.IsType<TorrentSource.TorrentBytes>(fromFile.Source);
            File.Delete(torrentFile);
            var portableMetadata = await engine.ExtractAsync(portableSource, default);
            Assert.Equal(fromFile.InfoHash, portableMetadata.InfoHash);
            Assert.Equal(fromFile.Files.Select(file => file.FullPath), portableMetadata.Files.Select(file => file.FullPath));
        }
        finally { engine.DisposeRuntime(); }
    }

    [NativeLibtorrentFact]
    public async Task NativeRuntimeRequiresSelectionBeforeStartAndHonorsPauseAndDetach()
    {
        using var storage = new TemporaryStorage();
        var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        try
        {
            var metadata = await engine.ExtractAsync(new TorrentSource.TorrentBytes(CreateTorrent()), default);
            var id = Guid.NewGuid();
            await engine.AddAsync(id, metadata.Source, storage.Root, default);

            Assert.True(await engine.ExistsByIdAsync(id));
            Assert.Equal(TorrentLifecycleState.Paused, (await engine.GetAsync(id, default))!.State);
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.StartAsync(id, default));
            Assert.Equal(TorrentLifecycleState.Paused, (await engine.GetAsync(id, default))!.State);

            metadata.Files[1].IsSelected = false;
            await engine.UpdateFileSelectionAsync(id, metadata.Files, default);
            await engine.StartAsync(id, default);
            await UntilAsync(async () => (await engine.GetAsync(id, default))!.State is TorrentLifecycleState.Checking
                or TorrentLifecycleState.Downloading or TorrentLifecycleState.Seeding or TorrentLifecycleState.Stalled);
            await engine.PauseAsync(id, default);
            await UntilAsync(async () => (await engine.GetAsync(id, default))!.State == TorrentLifecycleState.Paused);
            Assert.Equal(0, (await engine.GetAsync(id, default))!.DownloadSpeed);
            await engine.DetachPayloadAsync(id, default);

            Assert.False(await engine.ExistsByIdAsync(id));
            Assert.Null(await engine.GetAsync(id, default));
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.DetachPayloadAsync(id, default));
        }
        finally { engine.DisposeRuntime(); }
    }

    [NativeLibtorrentFact]
    public async Task NativeEngineRejectsNewWorkAfterShutdownBegins()
    {
        using var storage = new TemporaryStorage();
        var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        try
        {
            await engine.StopAcceptingWorkAsync(default);
            Assert.Equal("Application is stopping.", Assert.Throws<InvalidOperationException>(() =>
                engine.ReadPeers(Guid.NewGuid(), default)).Message);
            Assert.Equal("Application is stopping.", Assert.Throws<InvalidOperationException>(() =>
                engine.ReadTrackers(Guid.NewGuid(), default)).Message);
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.AddAsync(Guid.NewGuid(),
                new TorrentSource.TorrentBytes(CreateTorrent()), storage.Root, default));
            Assert.Empty(await engine.GetAllAsync(default));
            await engine.StopAsync(default);
        }
        finally { engine.DisposeRuntime(); }
    }

    [NativeLibtorrentFact]
    public async Task NativeMagnetMetadataCancellationReleasesTemporaryTorrent()
    {
        using var storage = new TemporaryStorage();
        var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            var source = new TorrentSource.Magnet("magnet:?xt=urn:btih:1234567890123456789012345678901234567890");
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                engine.ExtractAsync(source, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Empty(await engine.GetAllAsync(default));
            var valid = await engine.ExtractAsync(new TorrentSource.TorrentBytes(CreateTorrent()), default);
            Assert.Equal("Пакет", valid.Name);
            Assert.Equal((0, 0), engine.GetResourceCounts());
            Assert.Equal((1, 0), engine.GetAllocationCounts());
        }
        finally { engine.DisposeRuntime(); }
    }

    [NativeLibtorrentFact]
    public async Task RepeatedMetadataAndRemovalLeaveNoNativeRegistrations()
    {
        using var storage = new TemporaryStorage();
        using var engine = CreateEngine(storage);
        await engine.StartAsync(default);
        for (var iteration = 0; iteration < 30; iteration++)
        {
            var metadata = await engine.ExtractAsync(new TorrentSource.TorrentBytes(CreateTorrent()), default);
            Assert.Equal((0, 0), engine.GetResourceCounts());
            var id = Guid.NewGuid();
            await engine.AddAsync(id, metadata.Source, storage.Root, default);
            Assert.Equal((1, 0), engine.GetResourceCounts());
            await engine.UpdateFileSelectionAsync(id, metadata.Files, default);
            await engine.RemoveAsync(id, false, default);
            Assert.Equal((0, 0), engine.GetResourceCounts());
        }
        var cache = storage.GetCachePath(Path.Combine("Torrents", "libtorrent", "metadata"));
        Assert.Empty(Directory.EnumerateFiles(cache));
    }

    [NativeLibtorrentFact]
    public async Task RepeatedSessionDisposalReleasesBridgeSessionsAndResponseBuffers()
    {
        using var storage = new TemporaryStorage();
        for (var iteration = 0; iteration < 10; iteration++)
        {
            using var engine = CreateEngine(storage);
            await engine.StartAsync(default);
            Assert.Equal((1, 0), engine.GetAllocationCounts());
            // Also exercise the native error response allocation/free path.
            await Assert.ThrowsAsync<InvalidOperationException>(() => engine.PauseAsync(Guid.NewGuid(), default));
            Assert.Equal((1, 0), engine.GetAllocationCounts());
        }
        using var final = CreateEngine(storage);
        await final.StartAsync(default);
        Assert.Equal((1, 0), final.GetAllocationCounts());
    }

    private static LibtorrentEngine CreateEngine(TemporaryStorage storage) =>
        new(storage, NullLogger<LibtorrentEngine>.Instance);

    private static string Normalize(string path) => path.Replace('\\', '/');

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!await condition()) await Task.Delay(25, timeout.Token);
    }

    private static byte[] CreateTorrent(string? tracker = null)
    {
        var files = new BEncodedList
        {
            new BEncodedDictionary
            {
                ["length"] = new BEncodedNumber(1),
                ["path"] = new BEncodedList { new BEncodedString("один.bin") }
            },
            new BEncodedDictionary
            {
                ["length"] = new BEncodedNumber(2),
                ["path"] = new BEncodedList { new BEncodedString("папка"), new BEncodedString("два.bin") }
            }
        };
        var info = new BEncodedDictionary
        {
            ["name"] = new BEncodedString("Пакет"),
            ["files"] = files,
            ["piece length"] = new BEncodedNumber(16384),
            ["pieces"] = new BEncodedString(SHA1.HashData([42, 43, 44]))
        };
        var metadata = new BEncodedDictionary { ["info"] = info };
        if (tracker is not null) metadata["announce"] = new BEncodedString(tracker);
        return metadata.Encode();
    }
}

/// <summary>Native coverage is explicit; loading failures are never converted to skips.</summary>
internal sealed class NativeLibtorrentFactAttribute : FactAttribute
{
    public NativeLibtorrentFactAttribute()
    {
        // CI builds the DLL first; absence must fail instead of silently reducing coverage.
        if (Environment.GetEnvironmentVariable("NITORRENT_REQUIRE_NATIVE_TESTS") == "1") return;
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            Skip = "The libtorrent bridge currently supports Windows x64 only.";
        else if (!File.Exists(Path.Combine(AppContext.BaseDirectory, "nitorrent_libtorrent.dll")))
            Skip = "Build the native libtorrent bridge before running its integration tests.";
    }
}
