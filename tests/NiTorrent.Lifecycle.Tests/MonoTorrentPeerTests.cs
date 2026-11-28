using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using MonoTorrent;
using MonoTorrent.BEncoding;
using MonoTorrent.Client;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Infrastructure.Torrents;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class MonoTorrentPeerTests
{
    [Fact]
    public async Task UnpreparedMissingAndFailedTorrentsHaveExplicitPeerStatesWithoutStartingEngine()
    {
        await using var f = new SessionFixture();
        var item = await f.AddAsync();
        var coordinator = new TorrentEngineCoordinator();
        var provider = new TorrentRuntimeStatusProvider(coordinator, f.Repository, f.Session);
        Assert.Equal(TorrentConnectionState.Waiting, (await provider.GetPeersAsync(item.Id, default)).Connection);
        Assert.Equal("Торрент удалён", (await provider.GetPeersAsync(Guid.NewGuid(), default)).Message);
        Assert.False(coordinator.IsInitialized);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.GetPeersAsync(item.Id, cancelled.Token));
        f.Runtime.FailSelection = _ => true;
        await f.Host.StartAsync();
        await SessionFixture.UntilAsync(() => f.Session.GetPreparations().TryGetValue(item.Id, out var p) && p.State == TorrentPreparationState.Failed);
        var failed = await provider.GetPeersAsync(item.Id, default);
        Assert.Equal(TorrentConnectionState.Disconnected, failed.Connection);
        Assert.False(string.IsNullOrWhiteSpace(failed.Message));
        Assert.Empty(failed.Items);
        Assert.False(coordinator.IsInitialized);
    }

    [Fact]
    public async Task LoopbackPeerIsProjectedToDetachedValuesAndDisappearsAfterDisconnect()
    {
        await using var f = new SessionFixture();
        var item = await f.AddAsync();
        await f.Host.StartAsync();
        await SessionFixture.UntilAsync(() => f.Session.GetPreparations().TryGetValue(item.Id, out var p) && p.State == TorrentPreparationState.Ready);
        var coordinator = new TorrentEngineCoordinator();
        var seedPath = Path.Combine(f.Storage.Root, "peer-seed");
        var downloadPath = Path.Combine(f.Storage.Root, "peer-download");
        Directory.CreateDirectory(seedPath);
        Directory.CreateDirectory(downloadPath);
        var bytes = Enumerable.Repeat((byte)42, 16384).ToArray();
        await File.WriteAllBytesAsync(Path.Combine(seedPath, "test.bin"), bytes);
        var torrent = Torrent.Load(new BEncodedDictionary
        {
            ["info"] = new BEncodedDictionary
            {
                ["name"] = new BEncodedString("test.bin"),
                ["length"] = new BEncodedNumber(bytes.Length),
                ["piece length"] = new BEncodedNumber(16384),
                ["pieces"] = new BEncodedString(SHA1.HashData(bytes))
            }
        }.Encode());
        var port = ReservePort();
        using var seed = new ClientEngine(Settings(Path.Combine(f.Storage.Root, "seed-cache"), port));
        await coordinator.InitializeAsync(Settings(Path.Combine(f.Storage.Root, "download-cache"), 0), default);
        try
        {
            var seedManager = await seed.AddAsync(torrent, seedPath);
            var manager = await coordinator.Engine.AddAsync(torrent, downloadPath);
            coordinator.AddTorrent(item.Id, manager);
            await seedManager.StartAsync();
            await manager.StartAsync();
            await manager.AddPeerAsync(new PeerInfo(new Uri($"ipv4://127.0.0.1:{port}")));
            var provider = new TorrentRuntimeStatusProvider(coordinator, f.Repository, f.Session);
            TorrentPeersSnapshot? snapshot = null;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            do
            {
                snapshot = await provider.GetPeersAsync(item.Id, deadline.Token);
                if (!snapshot.Items.Any(p => !string.IsNullOrWhiteSpace(p.Client) && p.ProgressPercent == 100))
                    await Task.Delay(50, deadline.Token);
            } while (!snapshot.Items.Any(p => !string.IsNullOrWhiteSpace(p.Client) && p.ProgressPercent == 100));
            var peer = Assert.Single(snapshot.Items);
            Assert.Equal(TorrentConnectionState.Connected, snapshot.Connection);
            Assert.Equal(item.Id, snapshot.TorrentId);
            Assert.Equal($"127.0.0.1:{port}", peer.Endpoint);
            Assert.False(string.IsNullOrWhiteSpace(peer.Client));
            Assert.NotNull(peer.ProgressPercent);
            Assert.NotNull(peer.DownloadSpeed);
            Assert.NotNull(peer.UploadSpeed);
            await manager.StopAsync();
            Assert.Empty((await provider.GetPeersAsync(item.Id, default)).Items);
            Assert.Single(snapshot.Items);
        }
        finally { await coordinator.Engine.StopAllAsync(); await seed.StopAllAsync(); coordinator.DisposeRuntime(); }
    }

    private static EngineSettings Settings(string cache, int port) => new EngineSettingsBuilder
    {
        CacheDirectory = cache,
        DhtEndPoint = null,
        AllowLocalPeerDiscovery = false,
        AllowPortForwarding = false,
        AutoSaveLoadDhtCache = false,
        AutoSaveLoadFastResume = false,
        AutoSaveLoadMagnetLinkMetadata = false,
        MaximumDownloadRate = 1024,
        ListenEndPoints = new() { ["ipv4"] = new(IPAddress.Loopback, port) }
    }.ToSettings();

    private static int ReservePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
