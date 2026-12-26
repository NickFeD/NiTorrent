using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Settings.Enums;
using NiTorrent.Infrastructure.Settings;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Presentation.Features.Settings;
using NiTorrent.Torrents.Contracts;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class EngineProfileEditorTests
{
    [Theory]
    [InlineData(EngineProfile.MonoTorrent, EngineProfile.Libtorrent)]
    [InlineData(EngineProfile.Libtorrent, EngineProfile.MonoTorrent)]
    public async Task OnlyActiveProfileIsAppliedAndStaleEditorsPreserveOtherSections(EngineProfile active, EngineProfile other)
    {
        await using var f = new SessionFixture();
        await f.Host.StartAsync();
        var engine = new RecordingEngine(active);
        var module = Module(f, engine);
        var first = new TorrentSettingsViewModel(module, new Picker());
        var second = new TorrentSettingsViewModel(module, new Picker());
        var behavior = new AppBehaviorSettingsViewModel(module);
        await first.EnsureLoadedAsync();
        await second.EnsureLoadedAsync();
        await behavior.EnsureLoadedAsync();
        Assert.Equal((int)active, first.ProfileIndex);
        Assert.True(first.IsActiveProfile);
        Assert.Equal("Применить", first.SaveLabel);
        first.MaximumConnections = 77;
        second.ProfileIndex = (int)other;
        Assert.False(second.IsActiveProfile);
        Assert.Equal("Сохранить", second.SaveLabel);
        Assert.Equal(other == EngineProfile.MonoTorrent, second.HasMonoOptions);
        second.MaximumOpenFiles = 61;
        Assert.True(second.AutoSaveLoadFastResume);
        second.AutoSaveLoadFastResume = false;
        second.AllowDht = false;
        second.SelectedDownloadUnit = SizeUnit.KB;
        second.DownloadRateValue = 1.5;
        second.DiskWriteRateValue = 3;
        Assert.False(second.CanSelectProfile);
        second.ProfileIndex = (int)active;
        Assert.Equal((int)other, second.ProfileIndex);
        await second.SaveCommand.ExecuteAsync(null);
        Assert.Empty(engine.Applied);
        Assert.True(second.CanSelectProfile);
        Assert.False(second.HasError);
        await first.SaveCommand.ExecuteAsync(null);
        var applied = Assert.Single(engine.Applied);
        Assert.Equal(77, applied.MaximumConnections);
        Assert.Equal(100, applied.MaximumOpenFiles);
        Assert.True(applied.AllowDht);
        behavior.CloseBehaviorIndex = (int)AppCloseBehavior.ExitApplication;
        await behavior.SaveCommand.ExecuteAsync(null);
        Assert.Single(engine.Applied);
        var saved = await module.GetAsync();
        Assert.Equal(AppCloseBehavior.ExitApplication, saved.CloseBehavior);
        Assert.Equal(applied, saved.GetProfile(active));
        var deferred = saved.GetProfile(other);
        Assert.Equal(61, deferred.MaximumOpenFiles);
        Assert.False(deferred.AutoSaveLoadFastResume);
        Assert.True(applied.AutoSaveLoadFastResume);
        Assert.False(deferred.AllowDht);
        Assert.Equal(1536, deferred.MaximumDownloadRate);
        Assert.Equal(other == EngineProfile.MonoTorrent ? 3 * 1024 * 1024 : 0, saved.MonoTorrent.MaximumDiskWriteRate);
        second.ProfileIndex = (int)active;
        Assert.Equal(77, second.MaximumConnections);
        Assert.True(second.AutoSaveLoadFastResume);
        second.MaximumConnections = 88;
        second.ReloadCommand.Execute(null);
        Assert.Equal(77, second.MaximumConnections);
        Assert.False(second.HasUnsavedChanges);
        Assert.Equal((int)active, second.ProfileIndex);
    }

    [Fact]
    public async Task ApplyFailureKeepsSavedProfileAndAllowsRetry()
    {
        await using var f = new SessionFixture();
        await f.Host.StartAsync();
        var engine = new RecordingEngine(EngineProfile.MonoTorrent) { Fail = true };
        var module = Module(f, engine);
        var editor = new TorrentSettingsViewModel(module, new Picker());
        await editor.EnsureLoadedAsync();
        editor.MaximumConnections = 42;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Contains("Профиль сохранён", editor.ErrorMessage);
        Assert.False(editor.HasUnsavedChanges);
        Assert.True(editor.CanSave);
        Assert.Equal("Повторить", editor.SaveLabel);
        Assert.Equal(42, (await module.GetAsync()).MonoTorrent.MaximumConnections);
        engine.Fail = false;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(42, Assert.Single(engine.Applied).MaximumConnections);
        Assert.False(editor.HasError);
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public async Task FailedWriteDoesNotApplyOrClearDraft()
    {
        await using var f = new SessionFixture();
        await f.Host.StartAsync();
        var engine = new RecordingEngine(EngineProfile.MonoTorrent);
        var repository = new SettingsRepository(new(() => new AppJsonSettings()), f.Storage, NullLogger<SettingsRepository>.Instance);
        var settings = new AppSettingsService(repository);
        await settings.InitializeAsync();
        await repository.SaveAsync(new(), default);
        var module = new TorrentSettingsModule(settings, new GetSettingsQuery(repository), new UpdateSettingsUseCase(settings, engine, f.Session));
        var editor = new TorrentSettingsViewModel(module, new Picker());
        await editor.EnsureLoadedAsync();
        editor.MaximumOpenFiles = 72;
        using (File.Open(f.Storage.GetLocalPath("torrent_settings.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Contains("Не удалось сохранить", editor.ErrorMessage);
            Assert.True(editor.HasUnsavedChanges);
            Assert.Empty(engine.Applied);
            Assert.Equal(100, module.Current.MonoTorrent.MaximumOpenFiles);
        }
        await repository.FlushAsync(default);
        Assert.Equal(100, (await module.GetAsync()).MonoTorrent.MaximumOpenFiles);
        editor.ReloadCommand.Execute(null);
        Assert.Equal(100, editor.MaximumOpenFiles);
        editor.MaximumOpenFiles = 72;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.False(editor.HasError);
        Assert.Equal(72, Assert.Single(engine.Applied).MaximumOpenFiles);
    }

    [Fact]
    public async Task InvalidRatesAndCountsDoNotOverwriteProfiles()
    {
        await using var f = new SessionFixture();
        await f.Host.StartAsync();
        var engine = new RecordingEngine(EngineProfile.Libtorrent);
        var module = Module(f, engine);
        var editor = new TorrentSettingsViewModel(module, new Picker());
        await editor.EnsureLoadedAsync();
        var initial = module.Current;
        foreach (var value in new[] { -1d, double.NaN, double.PositiveInfinity, 0.1, (double)int.MaxValue + 1 })
        {
            editor.SelectedDownloadUnit = SizeUnit.B;
            editor.DownloadRateValue = value;
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.True(editor.HasError);
            Assert.True(editor.HasUnsavedChanges);
        }
        editor.DownloadRateValue = int.MaxValue;
        foreach (var count in new[] { 0d, 1.5, double.NaN, double.PositiveInfinity })
        {
            editor.MaximumConnections = count;
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.True(editor.HasError);
        }
        Assert.Empty(engine.Applied);
        Assert.Equal(initial, await module.GetAsync());
        editor.MaximumConnections = 1;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(int.MaxValue, Assert.Single(engine.Applied).MaximumDownloadRate);
        Assert.Equal(1, module.Current.Libtorrent.MaximumConnections);
    }

    [Theory]
    [InlineData(0, "Только при закрытии")]
    [InlineData(1, "1 мин")]
    [InlineData(5, "5 мин")]
    [InlineData(10, "10 мин")]
    [InlineData(15, "15 мин")]
    [InlineData(30, "30 мин")]
    public async Task LibtorrentIntervalIsEditedAndReloadedWithItsProfile(int minutes, string label)
    {
        await using var f = new SessionFixture();
        await f.Host.StartAsync();
        var engine = new RecordingEngine(EngineProfile.Libtorrent);
        var module = Module(f, engine);
        var editor = new TorrentSettingsViewModel(module, new Picker());
        await editor.EnsureLoadedAsync();
        Assert.True(editor.HasLibtorrentOptions);
        Assert.True(editor.CanEditFastResumeInterval);
        Assert.Equal("5 мин", editor.FastResumeIntervals[editor.FastResumeIntervalIndex]);

        editor.FastResumeIntervalIndex = Array.IndexOf(editor.FastResumeIntervals.ToArray(), label);
        Assert.Equal(label, editor.FastResumeIntervals[editor.FastResumeIntervalIndex]);
        Assert.Equal(minutes != 5, editor.HasUnsavedChanges);
        editor.AutoSaveLoadFastResume = false;
        Assert.False(editor.CanEditFastResumeInterval);
        await editor.SaveCommand.ExecuteAsync(null);

        Assert.False(editor.HasError);
        var applied = Assert.IsType<LibtorrentSettings>(Assert.Single(engine.Applied));
        Assert.Equal(minutes, applied.FastResumeIntervalMinutes);
        Assert.False(applied.AutoSaveLoadFastResume);
        var saved = await module.GetAsync();
        Assert.Equal(applied, saved.Libtorrent);
        Assert.True(saved.MonoTorrent.AutoSaveLoadFastResume);

        editor.ProfileIndex = (int)EngineProfile.MonoTorrent;
        Assert.True(editor.HasMonoOptions);
        Assert.False(editor.HasLibtorrentOptions);
        Assert.False(editor.CanEditFastResumeInterval);
        editor.ProfileIndex = (int)EngineProfile.Libtorrent;
        Assert.False(editor.CanEditFastResumeInterval);
        Assert.Equal(label, editor.FastResumeIntervals[editor.FastResumeIntervalIndex]);
        editor.AutoSaveLoadFastResume = true;
        Assert.True(editor.CanEditFastResumeInterval);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(31)]
    public async Task InvalidLibtorrentIntervalsAreRejectedBeforeSavingOrApplying(int minutes)
    {
        await using var f = new SessionFixture();
        await f.Host.StartAsync();
        var engine = new RecordingEngine(EngineProfile.Libtorrent);
        var module = Module(f, engine);
        var initial = module.Current;

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => module.SaveProfileAsync(
            initial.Libtorrent with { FastResumeIntervalMinutes = minutes, AutoSaveLoadFastResume = false }));

        Assert.Equal(initial, await module.GetAsync());
        Assert.Empty(engine.Applied);
    }

    private static ITorrentSettings Module(SessionFixture f, RecordingEngine engine)
    {
        var settings = f.Host.Services.GetRequiredService<AppSettingsService>();
        return new TorrentSettingsModule(settings, f.Host.Services.GetRequiredService<GetSettingsQuery>(),
            new UpdateSettingsUseCase(settings, engine, f.Session));
    }

    private sealed class RecordingEngine(EngineProfile active) : IEngineSettingsService
    {
        public EngineProfile ActiveProfile => active;
        public List<TorrentEngineSettings> Applied { get; } = [];
        public bool Fail { get; set; }
        public Task InitializeAsync(CancellationToken ct) => Task.CompletedTask;
        public Task ApplySettingsAsync(TorrentEngineSettings settings, CancellationToken ct)
        {
            if (Fail) throw new InvalidOperationException("Cannot apply.");
            Applied.Add(settings);
            return Task.CompletedTask;
        }
    }

    private sealed class Picker : IPickerHelper
    {
        public Task<string?> PickSingleFilePathAsync(params string[] fileTypes) => throw new NotSupportedException();
        public Task<string?> PickSingleFolderPathAsync(CancellationToken ct = default) => throw new NotSupportedException();
    }
}
