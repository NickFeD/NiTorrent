using Newtonsoft.Json;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Settings.Enums;
using NiTorrent.Infrastructure.Settings;
using Xunit;
using Microsoft.Extensions.DependencyInjection;
using NiTorrent.Presentation.Features.Settings;

namespace NiTorrent.Lifecycle.Tests;

public sealed class TraySettingsTests
{
    [Theory]
    [InlineData(AppCloseBehavior.ExitApplication)]
    [InlineData(AppCloseBehavior.MinimizeToTray)]
    [InlineData(AppCloseBehavior.AskUser)]
    public async Task SettingsEditorSavesAllThreeModesWithoutLosingEngineSettings(AppCloseBehavior behavior)
    {
        await using var f = new SessionFixture();
        var repository = f.Host.Services.GetRequiredService<ISettingsRepository>();
        await repository.SaveAsync(new AppSettings
        {
            CloseBehavior = AppCloseBehavior.MinimizeToTray,
            MonoTorrent = new() { MaximumConnections = 87, AllowDht = false }
        }, default);
        await f.Host.StartAsync();
        var editor = new AppBehaviorSettingsViewModel(f.Host.Services.GetRequiredService<NiTorrent.Torrents.Contracts.ITorrentSettings>());
        await editor.EnsureLoadedAsync();
        Assert.Equal((int)AppCloseBehavior.MinimizeToTray, editor.CloseBehaviorIndex);
        editor.CloseBehaviorIndex = (int)behavior;
        await editor.SaveCommand.ExecuteAsync(null);
        var saved = await repository.GetAsync(default);
        Assert.Equal(behavior, saved.CloseBehavior);
        Assert.Equal(87, saved.MonoTorrent.MaximumConnections);
        Assert.False(saved.MonoTorrent.AllowDht);
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public void NewAndMissingSettingsDefaultToAsk()
    {
        Assert.Equal(AppCloseBehavior.AskUser, new AppSettings().CloseBehavior);
        Assert.Equal(AppCloseBehavior.AskUser, new AppJsonSettings().CloseBehavior);
        Assert.Equal(AppCloseBehavior.AskUser, JsonConvert.DeserializeObject<AppJsonSettings>("{}")!.CloseBehavior);
    }

    [Theory]
    [InlineData(AppCloseBehavior.ExitApplication)]
    [InlineData(AppCloseBehavior.MinimizeToTray)]
    [InlineData(AppCloseBehavior.AskUser)]
    public void ExplicitLegacyChoiceSurvivesSettingsLoad(AppCloseBehavior behavior)
    {
        var json = JsonConvert.SerializeObject(new AppSettings { CloseBehavior = behavior });
        Assert.Equal(behavior, JsonConvert.DeserializeObject<AppJsonSettings>(json)!.CloseBehavior);
    }
}
