using System.Security.Cryptography;
using System.Text.Json;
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
using NiTorrent.Torrents.Contracts;
using NiTorrent.Torrents.Engines.Libtorrent;
using NiTorrent.Torrents.Engines.MonoTorrent;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class BackendWorkspaceTests
{
    [Fact]
    public Task MonoTorrentAppliesAndRestoresWorkspaceEdits() => VerifyWorkspaceAsync(native: false);

    [NativeLibtorrentFact]
    public Task LibtorrentAppliesAndRestoresWorkspaceEdits() => VerifyWorkspaceAsync(native: true);

    [Fact]
    public void OlderNativeBridgePayloadLeavesTransportAndDownloadingUnknown()
    {
        var id = Guid.NewGuid();
        using var peers = JsonDocument.Parse($$"""
            { "id": "{{id}}", "items": [{ "endpoint": "127.0.0.1:3210", "client": null,
              "progressPercent": null, "downloadSpeed": 0, "uploadSpeed": 0, "isSeeder": false,
              "isInterested": false, "isChoking": true }] }
            """);
        var peer = Assert.Single(LibtorrentEngine.MapPeers(id, peers.RootElement));
        Assert.Null(peer.Protocol);
        Assert.Null(peer.IsIncoming);

        using var pieces = JsonDocument.Parse("""{ "pieceSize": 16384, "pieces": "10" }""");
        var state = LibtorrentEngine.ReadPieces(pieces.RootElement);
        Assert.NotNull(state);
        Assert.Equal(new[] { true, false }, state.Completed);
        Assert.Null(state.Downloading);
    }

    [Fact]
    public async Task FailedCatalogReplacementDoesNotPublishWorkspaceEdits()
    {
        using var storage = new TemporaryStorage();
        var repository = new JsonTorrentRepository(storage);
        var item = new TorrentDownload(Guid.NewGuid(), "workspace", "Workspace", storage.Root)
        { FileEntries = [new("a.bin", 17, true)] };
        await repository.AddAsync(item, new TorrentSource.TorrentBytes(TorrentBytes()), default);
        var catalog = storage.GetLocalPath(@"Torrents\torrent_downloads.json");
        var original = await File.ReadAllBytesAsync(catalog);
        File.Delete(catalog);
        Directory.CreateDirectory(catalog);
        try
        {
            item.FileEntries[0].Priority = TorrentFilePriority.High;
            item.Limits = new(4096, 8192, 9);
            var error = await Record.ExceptionAsync(() => repository.UpdateWorkspaceAsync(item, default));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            var unchanged = await repository.GetByIdAsync(item.Id, default);
            Assert.NotNull(unchanged);
            Assert.Equal(TorrentFilePriority.Normal, Assert.Single(unchanged.FileEntries).Priority);
            Assert.Equal(default, unchanged.Limits);
            Assert.False(repository.HasPendingWrites);
        }
        finally
        {
            Directory.Delete(catalog);
            await File.WriteAllBytesAsync(catalog, original);
        }
    }

    private static async Task VerifyWorkspaceAsync(bool native)
    {
        using var storage = new TemporaryStorage();
        var data = TorrentBytes();
        var desired = new TorrentLimits(4096, 8192, 9);
        var id = Guid.NewGuid();
        using (var host = CreateHost(storage, native))
        {
            var metadata = MonoTorrent.Torrent.Load(data);
            var item = new TorrentDownload(id, metadata.InfoHashes.V1OrV2.ToHex(), metadata.Name, storage.GetLocalPath("downloads"))
            {
                Status = TorrentDownloadStatus.Paused,
                FileEntries = [new("a.bin", 17, true), new("b.bin", 19, false)]
            };
            await host.Services.GetRequiredService<ITorrentRepository>().AddAsync(item, new TorrentSource.TorrentBytes(data), default);
            var workspace = host.Services.GetRequiredService<ITorrentWorkspace>();
            var offline = await workspace.GetAsync(id);
            Assert.Equal(2, offline.Files.Count);
            Assert.Contains(offline.Files, file => file.Priority == TorrentFilePriority.DoNotDownload);
            Assert.All(offline.Files, file => Assert.Null(file.CompletedBytes));
            Assert.False(offline.CanEditPriorities);
            Assert.False(offline.CanEditLimits);
            await Assert.ThrowsAsync<NotSupportedException>(() => workspace.SetLimitsAsync(id, desired));

            await host.StartAsync();
            try
            {
                await WaitForReady(host, id);
                var live = await workspace.GetAsync(id);
                Assert.True(live.CanEditPriorities, live.RuntimeError);
                Assert.True(live.CanEditLimits, live.RuntimeError);
                Assert.Equal("Workspace metadata", live.Statistics.Comment);
                Assert.All(live.Files, f => Assert.Equal(0L, f.CompletedBytes));
                if (live.Pieces is { } pieces)
                {
                    Assert.False(Assert.Single(pieces.Completed));
                    if (native) Assert.False(Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<bool>>(pieces.Downloading)));
                }

                await Assert.ThrowsAsync<ArgumentException>(() => workspace.SetFilePrioritiesAsync(id,
                    new Dictionary<string, TorrentFilePriority> { ["unknown"] = TorrentFilePriority.High }));
                await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => workspace.SetLimitsAsync(id, desired with { MaxConnections = 1 }));
                await workspace.SetFilePrioritiesAsync(id,
                    new Dictionary<string, TorrentFilePriority> { ["a.bin"] = TorrentFilePriority.DoNotDownload, ["b.bin"] = TorrentFilePriority.High });
                await WaitForApplied(host, id, expectedLimits: null);
                await workspace.SetLimitsAsync(id, desired);
                await WaitForApplied(host, id, desired);
            }
            finally { await host.StopAsync(); }
        }

        using var restored = CreateHost(storage, native);
        var catalog = await restored.Services.GetRequiredService<ITorrentWorkspace>().GetAsync(id);
        Assert.Equal(desired, catalog.Limits);
        Assert.Contains(catalog.Files, file => file.FullPath == "b.bin" && file.Priority == TorrentFilePriority.High);
        await restored.StartAsync();
        try { await WaitForApplied(restored, id, desired); }
        finally { await restored.StopAsync(); }
    }

    private static Task WaitForReady(IHost host, Guid id) => SessionFixture.UntilAsync(() =>
        host.Services.GetRequiredService<ITorrentSession>().GetPreparations().GetValueOrDefault(id)?.State == TorrentPreparationState.Ready);

    private static async Task WaitForApplied(IHost host, Guid id, TorrentLimits? expectedLimits)
    {
        var engine = Assert.IsAssignableFrom<ITorrentWorkspaceRuntime>(host.Services.GetRequiredService<ITorrentRuntimeGateway>());
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            await WaitForReady(host, id);
            var state = await engine.ReadWorkspaceAsync(id, timeout.Token);
            if (state is not null && (expectedLimits is null || state.Limits == expectedLimits) &&
                state.Files.Any(file => file.FullPath == "a.bin" && file.Priority == TorrentFilePriority.DoNotDownload) &&
                state.Files.Any(file => file.FullPath == "b.bin" && file.Priority == TorrentFilePriority.High)) return;
            await Task.Delay(25, timeout.Token);
        }
    }

    private static IHost CreateHost(TemporaryStorage storage, bool native)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddNiTorrentInfrastructure();
        if (native) builder.Services.AddLibtorrentEngine();
        else builder.Services.AddMonoTorrentEngine();
        builder.Services.AddSingleton<IAppStorageService>(storage);
        builder.Services.AddSingleton<IShutdownStateService, ShutdownMarker>();
        builder.Services.AddSingleton<ISettingsRepository>(new MemorySettings(new()
        {
            MonoTorrent = new() { AllowDht = false, AllowLocalPeerDiscovery = false, AllowPortForwarding = false },
            Libtorrent = new() { AllowDht = false, AllowLocalPeerDiscovery = false, AllowPortForwarding = false }
        }));
        return builder.Build();
    }

    private static byte[] TorrentBytes() => new BEncodedDictionary
    {
        ["comment"] = new BEncodedString("Workspace metadata"),
        ["info"] = new BEncodedDictionary
        {
            ["name"] = new BEncodedString("Workspace"),
            ["piece length"] = new BEncodedNumber(16384),
            ["pieces"] = new BEncodedString(SHA1.HashData(new byte[36])),
            ["files"] = new BEncodedList
            {
                new BEncodedDictionary { ["length"] = new BEncodedNumber(17), ["path"] = new BEncodedList { new BEncodedString("a.bin") } },
                new BEncodedDictionary { ["length"] = new BEncodedNumber(19), ["path"] = new BEncodedList { new BEncodedString("b.bin") } }
            }
        }
    }.Encode();
}
