using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Settings.Enums;
using NiTorrent.Infrastructure.Settings;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class EngineProfileStorageTests
{
    [Fact]
    public async Task LegacyLoadMigratesAllSupportedFieldsWithoutWritingAndDoesNotShareProfiles()
    {
        using var storage = new TemporaryStorage();
        var legacy = new MonoTorrentSettings
        {
            MaximumDownloadRate = 123, MaximumUploadRate = 456,
            MaximumConnections = 45, MaximumOpenFiles = 67,
            AllowDht = false, AllowPortForwarding = false, AllowLocalPeerDiscovery = false,
            MaximumDiskReadRate = 890, MaximumDiskWriteRate = 901,
            AutoSaveLoadFastResume = false, AutoSaveLoadMagnetLinkMetadata = false,
            FastResumeMode = TorrentFastResumeMode.Accurate
        };
        var path = storage.GetLocalPath("torrent_settings.json");
        storage.EnsureParentDirectory(path);
        var original = JsonConvert.SerializeObject(new { EngineSettings = legacy, CloseBehavior = AppCloseBehavior.MinimizeToTray });
        await File.WriteAllTextAsync(path, original);
        var repository = Load(storage);

        var result = await repository.GetAsync(default);
        await repository.FlushAsync(default);

        Assert.Equal(legacy, result.MonoTorrent);
        Assert.Equal(new LibtorrentSettings
        {
            AutoSaveLoadFastResume = false,
            MaximumDownloadRate = 123, MaximumUploadRate = 456,
            MaximumConnections = 45, MaximumOpenFiles = 67,
            AllowDht = false, AllowPortForwarding = false, AllowLocalPeerDiscovery = false
        }, result.Libtorrent);
        Assert.Equal(5, result.Libtorrent.FastResumeIntervalMinutes);
        Assert.Equal(AppCloseBehavior.MinimizeToTray, result.CloseBehavior);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        result.MonoTorrent.MaximumDownloadRate = 999;
        Assert.Equal(123, result.Libtorrent.MaximumDownloadRate);
        Assert.Equal(123, (await repository.GetAsync(default)).MonoTorrent.MaximumDownloadRate);

        await repository.SaveAsync(result, default);
        await repository.FlushAsync(default);
        Assert.Equal(result, await Load(storage).GetAsync(default));
        Assert.Null(JObject.Parse(await File.ReadAllTextAsync(path))["EngineSettings"]);
    }

    [Fact]
    public async Task NullProfilesUseLegacyValuesInsteadOfLeavingUnusableSettings()
    {
        using var storage = new TemporaryStorage();
        var path = storage.GetLocalPath("torrent_settings.json");
        storage.EnsureParentDirectory(path);
        await File.WriteAllTextAsync(path,
            "{\"MonoTorrent\":null,\"Libtorrent\":null,\"EngineSettings\":{\"MaximumOpenFiles\":77}}");

        var settings = await Load(storage).GetAsync(default);

        Assert.Equal(77, settings.MonoTorrent.MaximumOpenFiles);
        Assert.Equal(77, settings.Libtorrent.MaximumOpenFiles);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task EachExplicitProfileOverridesLegacyWhileMissingProfilesFallBackIndependently(
        bool hasMonoTorrent, bool hasLibtorrent, bool hasLegacy)
    {
        using var storage = new TemporaryStorage();
        var path = storage.GetLocalPath("torrent_settings.json");
        storage.EnsureParentDirectory(path);
        var root = new JObject();
        if (hasMonoTorrent) root["MonoTorrent"] = JObject.FromObject(new MonoTorrentSettings { MaximumDownloadRate = 111 });
        if (hasLibtorrent) root["Libtorrent"] = new JObject { ["MaximumDownloadRate"] = 222 };
        if (hasLegacy) root["EngineSettings"] = JObject.FromObject(new MonoTorrentSettings { MaximumDownloadRate = 333 });
        await File.WriteAllTextAsync(path, root.ToString());

        var result = await Load(storage).GetAsync(default);

        Assert.Equal(hasMonoTorrent ? 111 : hasLegacy ? 333 : 0, result.MonoTorrent.MaximumDownloadRate);
        Assert.Equal(hasLibtorrent ? 222 : hasLegacy ? 333 : 0, result.Libtorrent.MaximumDownloadRate);
        Assert.Equal(5, result.Libtorrent.FastResumeIntervalMinutes);
        Assert.Equal(AppCloseBehavior.AskUser, result.CloseBehavior);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(15)]
    public async Task SaveRoundTripsBothProfilesAndCloseBehaviorWithoutLegacyAndIsolatesSnapshots(int intervalMinutes)
    {
        using var storage = new TemporaryStorage();
        var repository = new SettingsRepository(new(() => new AppJsonSettings()), storage, NullLogger<SettingsRepository>.Instance);
        var expected = new AppSettings
        {
            MonoTorrent = new() { MaximumDownloadRate = 100, MaximumDiskReadRate = 300, AutoSaveLoadFastResume = false },
            Libtorrent = new() { MaximumDownloadRate = 200, MaximumOpenFiles = 42, AllowDht = false, FastResumeIntervalMinutes = intervalMinutes },
            CloseBehavior = AppCloseBehavior.ExitApplication
        };
        var submitted = expected.Copy();
        await repository.SaveAsync(submitted, default);
        submitted.MonoTorrent.MaximumDownloadRate = 999;
        submitted.Libtorrent.MaximumOpenFiles = 999;
        var first = await repository.GetAsync(default);
        Assert.Equal(expected, first);
        first.Libtorrent.MaximumDownloadRate = 999;
        Assert.Equal(expected, await repository.GetAsync(default));
        await repository.FlushAsync(default);

        var json = JObject.Parse(await File.ReadAllTextAsync(storage.GetLocalPath("torrent_settings.json")));
        Assert.Null(json["EngineSettings"]);
        Assert.Equal(new[] { "CloseBehavior", "Libtorrent", "MonoTorrent" }, json.Properties().Select(p => p.Name).Order());
        Assert.Null(json["Libtorrent"]!["MaximumDiskReadRate"]);
        Assert.Null(json["MonoTorrent"]!["FastResumeIntervalMinutes"]);
        Assert.Equal(intervalMinutes, (int)json["Libtorrent"]!["FastResumeIntervalMinutes"]!);
        Assert.Equal(expected, await Load(storage).GetAsync(default));
    }

    private static SettingsRepository Load(TemporaryStorage storage) => new(
        new(() => Nucs.JsonSettings.JsonSettings.Load<AppJsonSettings>(storage.GetLocalPath("torrent_settings.json"))),
        storage, NullLogger<SettingsRepository>.Instance);
}
