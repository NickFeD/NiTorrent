using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using MonoTorrent.BEncoding;
using NiTorrent.Application.Torrents;
using NiTorrent.Application.Torrents.Abstract;
using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Torrents.Engines.MonoTorrent;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class MonoTorrentPayloadMetadataReaderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task V2OrHybridNeighborProvidesItsFileMap(bool hybrid)
    {
        using var services = new ServiceCollection().AddTorrentPayloadMetadataReader().BuildServiceProvider();
        var reader = services.GetRequiredService<ITorrentPayloadMetadataReader>();
        var source = CreateMetadata(hybrid, symlink: false);

        var metadata = await reader.ReadAsync(source, default);

        Assert.True(metadata.HasV2);
        var file = Assert.Single(metadata.Files);
        Assert.Equal("file.bin", file.Path);
        Assert.Equal(1, file.Length);
    }

    [Fact]
    public async Task V2TreeWithSymlinkIsRejected()
    {
        using var services = new ServiceCollection().AddTorrentPayloadMetadataReader().BuildServiceProvider();
        var reader = services.GetRequiredService<ITorrentPayloadMetadataReader>();
        var source = CreateMetadata(hybrid: false, symlink: true);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(source, default));

        Assert.Contains("символическую ссылку", error.Message);
    }

    [Fact]
    public async Task HybridWithDifferentV1AndV2PathsIsRejected()
    {
        using var services = new ServiceCollection().AddTorrentPayloadMetadataReader().BuildServiceProvider();
        var reader = services.GetRequiredService<ITorrentPayloadMetadataReader>();
        var source = CreateMetadata(hybrid: true, symlink: false, differentHybridPath: true);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(source, default));

        Assert.Contains("неоднозначную карту", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task V1WithConflictingUtf8NameOrPathIsRejected(bool multiFile)
    {
        using var services = new ServiceCollection().AddTorrentPayloadMetadataReader().BuildServiceProvider();
        var reader = services.GetRequiredService<ITorrentPayloadMetadataReader>();
        var info = new BEncodedDictionary
        {
            ["name"] = new BEncodedString("file.bin"),
            ["piece length"] = new BEncodedNumber(16384),
            ["pieces"] = new BEncodedString(SHA1.HashData([42]))
        };
        if (multiFile)
        {
            info["files"] = new BEncodedList
            {
                new BEncodedDictionary
                {
                    ["length"] = new BEncodedNumber(1),
                    ["path"] = new BEncodedList { new BEncodedString("file.bin") },
                    ["path.utf-8"] = new BEncodedList { new BEncodedString("shared.bin") }
                }
            };
        }
        else
        {
            info["length"] = new BEncodedNumber(1);
            info["name.utf-8"] = new BEncodedString("shared.bin");
        }
        var bytes = new BEncodedDictionary { ["info"] = info }.Encode();
        var stored = new StoredTorrent(new(Guid.NewGuid(), "unused", "file.bin", @"C:\Downloads"),
            new TorrentSource.TorrentBytes(bytes));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(stored, default));

        Assert.Contains("неоднозначную карту", error.Message);
    }

    private static StoredTorrent CreateMetadata(bool hybrid, bool symlink, bool differentHybridPath = false)
    {
        var leaf = new BEncodedDictionary
        {
            ["length"] = new BEncodedNumber(1),
            ["pieces root"] = new BEncodedString(SHA256.HashData([42]))
        };
        if (symlink) leaf["attr"] = new BEncodedString("l");

        var info = new BEncodedDictionary
        {
            ["name"] = new BEncodedString(differentHybridPath ? "different.bin" : "file.bin"),
            ["piece length"] = new BEncodedNumber(16384),
            ["meta version"] = new BEncodedNumber(2),
            ["file tree"] = new BEncodedDictionary
            {
                ["file.bin"] = new BEncodedDictionary { [""] = leaf }
            }
        };
        if (hybrid)
        {
            info["length"] = new BEncodedNumber(1);
            info["pieces"] = new BEncodedString(SHA1.HashData([42]));
        }
        var bytes = new BEncodedDictionary { ["info"] = info }.Encode();
        // The reader must reject ambiguous or shared paths before identity or piece parsing.
        var hash = symlink || differentHybridPath ? "unused" : MonoTorrent.Torrent.Load(bytes).InfoHashes.V1OrV2.ToHex();
        return new(new(Guid.NewGuid(), hash, "file.bin", @"C:\Downloads"), new TorrentSource.TorrentBytes(bytes));
    }
}
