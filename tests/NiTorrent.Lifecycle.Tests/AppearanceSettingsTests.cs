using NiTorrent.Application.Abstractions;
using NiTorrent.Presentation.Features.Settings;
using Xunit;

namespace NiTorrent.Lifecycle.Tests;

public sealed class AppearanceSettingsTests
{
    [Theory]
    [InlineData("Dark", "MicaAlt", "Dark", "MicaAlt", 1, 1)]
    [InlineData("UnknownTheme", "UnknownMaterial", "Default", "Acrylic", 2, 2)]
    public async Task LoadSelectsStoredOptionsOrDefaultsWithoutSaving(
        string storedTheme, string storedMaterial, string theme, string material, int themeIndex, int materialIndex)
    {
        var service = new ThemeSettingsFake(new(storedTheme, storedMaterial));
        var editor = new ThemeSettingsViewModel(service);

        await editor.EnsureLoadedAsync();
        await editor.EnsureLoadedAsync();

        Assert.Equal(theme, editor.SelectedTheme);
        Assert.Equal(material, editor.SelectedBackdrop);
        Assert.Equal(themeIndex, editor.ThemeIndex);
        Assert.Equal(materialIndex, editor.BackdropIndex);
        Assert.True(editor.CanEdit);
        Assert.False(editor.CanApply);
        Assert.False(editor.HasUnsavedChanges);
        Assert.Equal(1, service.Loads);
        Assert.Empty(service.SaveAttempts);
    }

    [Fact]
    public async Task ReturningToOriginalAndDiscardingLeaveStoredAppearanceUnchanged()
    {
        var original = new ThemeSettingsDraft("Light", "Mica");
        var service = new ThemeSettingsFake(original);
        var editor = new ThemeSettingsViewModel(service);
        await editor.EnsureLoadedAsync();

        editor.ThemeIndex = 1;
        editor.BackdropIndex = 3;
        Assert.True(editor.CanApply);
        editor.ThemeIndex = 0;
        Assert.True(editor.HasUnsavedChanges);
        editor.BackdropIndex = 0;
        Assert.False(editor.HasUnsavedChanges);
        Assert.False(editor.CanApply);

        editor.ThemeIndex = 2;
        editor.BackdropIndex = 2;
        editor.ReloadCommand.Execute(null);

        Assert.Equal(original.ElementTheme, editor.SelectedTheme);
        Assert.Equal(original.BackdropType, editor.SelectedBackdrop);
        Assert.False(editor.HasUnsavedChanges);
        Assert.Empty(service.SaveAttempts);
        Assert.Equal(original, service.Stored);
    }

    [Fact]
    public async Task SavingAppliesActualThemeAndMaterialAndUpdatesDiscardBaseline()
    {
        var service = new ThemeSettingsFake(new("Default", "Acrylic"));
        var editor = new ThemeSettingsViewModel(service);
        await editor.EnsureLoadedAsync();
        editor.ThemeIndex = 1;
        editor.BackdropIndex = 3;

        await editor.SaveCommand.ExecuteAsync(null);

        var saved = new ThemeSettingsDraft("Dark", "AcrylicThin");
        Assert.Equal(saved, Assert.Single(service.SaveAttempts));
        Assert.Equal(saved, service.Stored);
        Assert.False(editor.CanApply);
        editor.ThemeIndex = 0;
        editor.BackdropIndex = 0;
        editor.ReloadCommand.Execute(null);
        Assert.Equal(saved.ElementTheme, editor.SelectedTheme);
        Assert.Equal(saved.BackdropType, editor.SelectedBackdrop);
        Assert.False(editor.HasUnsavedChanges);
    }

    [Fact]
    public async Task SaveFailureKeepsDraftAvailableForRetry()
    {
        var original = new ThemeSettingsDraft("Light", "Mica");
        var draft = new ThemeSettingsDraft("Dark", "MicaAlt");
        var service = new ThemeSettingsFake(original) { FailNextSave = true };
        var editor = new ThemeSettingsViewModel(service);
        await editor.EnsureLoadedAsync();
        editor.ThemeIndex = 1;
        editor.BackdropIndex = 1;

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(original, service.Stored);
        Assert.True(editor.HasError);
        Assert.True(editor.HasUnsavedChanges);
        Assert.True(editor.CanApply);
        Assert.Equal(draft.ElementTheme, editor.SelectedTheme);
        Assert.Equal(draft.BackdropType, editor.SelectedBackdrop);

        await editor.SaveCommand.ExecuteAsync(null);

        Assert.Equal(new[] { draft, draft }, service.SaveAttempts);
        Assert.Equal(draft, service.Stored);
        Assert.False(editor.HasError);
        Assert.False(editor.HasUnsavedChanges);
        Assert.False(editor.CanApply);
    }

    [Fact]
    public async Task LoadFailureCanBeRetriedWithoutSavingDefaults()
    {
        var expected = new ThemeSettingsDraft("Dark", "MicaAlt");
        var service = new ThemeSettingsFake(expected) { FailNextLoad = true };
        var editor = new ThemeSettingsViewModel(service);

        await editor.EnsureLoadedAsync();
        Assert.True(editor.HasError);
        Assert.False(editor.CanEdit);

        await editor.EnsureLoadedAsync();
        Assert.False(editor.HasError);
        Assert.True(editor.CanEdit);
        Assert.Equal(expected.ElementTheme, editor.SelectedTheme);
        Assert.Equal(expected.BackdropType, editor.SelectedBackdrop);
        Assert.Equal(2, service.Loads);
        Assert.Empty(service.SaveAttempts);
    }

    private sealed class ThemeSettingsFake(ThemeSettingsDraft stored) : IThemeSettingsService
    {
        public ThemeSettingsDraft Stored { get; private set; } = stored;
        public int Loads { get; private set; }
        public bool FailNextLoad { get; set; }
        public bool FailNextSave { get; set; }
        public List<ThemeSettingsDraft> SaveAttempts { get; } = [];

        public Task<ThemeSettingsDraft> LoadAsync(CancellationToken ct = default)
        {
            Loads++;
            if (!FailNextLoad) return Task.FromResult(Stored);
            FailNextLoad = false;
            return Task.FromException<ThemeSettingsDraft>(new IOException("Load failed"));
        }

        public Task SaveAndApplyAsync(ThemeSettingsDraft settings, CancellationToken ct = default)
        {
            SaveAttempts.Add(settings);
            if (FailNextSave)
            {
                FailNextSave = false;
                return Task.FromException(new IOException("Save failed"));
            }
            Stored = settings;
            return Task.CompletedTask;
        }
    }
}
