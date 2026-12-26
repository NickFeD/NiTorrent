using System.Net;
using System.Net.Sockets;
using System.Text;
using NiTorrent.Application.Torrents;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed partial class LibtorrentAdapterTests
{
    [NativeLibtorrentFact]
    public async Task LiveTrackerReportsInFlightAndSuccessfulAnnounceWithoutExtraRequests()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var storage = new TemporaryStorage();
        using var engine = CreateEngine(storage);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var uri = $"http://{listener.LocalEndpoint}/announce";
        await engine.StartAsync(ct);
        engine.ApplySettings(new() { ["listenInterfaces"] = "127.0.0.1:0" }, ct);
        var metadata = await engine.ExtractAsync(new TorrentSource.TorrentBytes(CreateTorrent(uri)), ct);
        var id = Guid.NewGuid();
        await engine.AddAsync(id, metadata.Source, storage.Root, ct);
        await engine.UpdateFileSelectionAsync(id, metadata.Files, ct);
        Assert.Equal(TorrentTrackerStatus.Unknown, Assert.Single(engine.ReadTrackers(id, ct)).Status);
        Assert.False(listener.Pending());

        // Only starting the torrent should initiate this announce. Hold the response to observe it in flight.
        await engine.StartAsync(id, ct);
        using var client = await listener.AcceptTcpClientAsync(ct);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        var request = await reader.ReadLineAsync(ct);
        Assert.StartsWith("GET /announce?", request);
        while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
        var inFlight = Assert.Single(engine.ReadTrackers(id, ct));
        Assert.Equal(TorrentTrackerStatus.Connecting, inFlight.Status);
        Assert.Null(inFlight.NextAnnounceIn);

        const string payload = "d8:intervali1800e5:peers0:e";
        var reply = $"HTTP/1.1 200 OK\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n{payload}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
        await UntilAsync(() => Task.FromResult(Assert.Single(engine.ReadTrackers(id, ct)).Status == TorrentTrackerStatus.Working));

        var current = Assert.Single(engine.ReadTrackers(id, ct));
        Assert.Equal(uri, current.Uri);
        Assert.Equal(inFlight.Key, current.Key);
        Assert.Equal(TorrentTrackerStatus.Connecting, inFlight.Status);
        Assert.Null(current.LastAnnounceAgo);
        Assert.True(current.NextAnnounceIn > TimeSpan.Zero, $"Expected a future announce, got {current.NextAnnounceIn}.");
        Assert.Null(current.Failure);
        Assert.False(listener.Pending());
    }
}
