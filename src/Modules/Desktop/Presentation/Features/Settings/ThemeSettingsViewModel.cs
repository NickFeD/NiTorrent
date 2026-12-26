using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NiTorrent.Application.Abstractions;

namespace NiTorrent.Presentation.Features.Settings;

public partial class ThemeSettingsViewModel : ObservableObject
{
    public string[] ThemeOptions { get; } = ["Light", "Dark", "Default"];
    public string[] BackdropOptions { get; } = ["Mica", "MicaAlt", "Acrylic", "AcrylicThin"];
    private static readonly HashSet<string> AllowedThemes =
    [
        "Light",
        "Dark",
        "Default"
    ];

    private static readonly HashSet<string> AllowedBackdrops =
    [
        "Mica",
        "MicaAlt",
        "Acrylic",
        "AcrylicThin"
    ];

    private readonly IThemeSettingsService _themeSettingsService;

    [ObservableProperty]
    public partial string SelectedTheme { get; set; } = "Default";

    [ObservableProperty]
    public partial string SelectedBackdrop { get; set; } = "Acrylic";

    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; set; }

    private bool _isLoading;
    private bool _initialized;

    public ThemeSettingsViewModel(IThemeSettingsService themeSettingsService)
    {
        _themeSettingsService = themeSettingsService;
    }

    private string _originalTheme = "Default", _originalBackdrop = "Acrylic";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    public partial bool CanEdit { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = "";
    public bool HasError => ErrorMessage.Length > 0;
    public bool CanApply => CanEdit && HasUnsavedChanges;
    public int ThemeIndex
    {
        get => Array.IndexOf(ThemeOptions, SelectedTheme);
        set { if (CanEdit && (uint)value < ThemeOptions.Length) SelectedTheme = ThemeOptions[value]; }
    }
    public int BackdropIndex
    {
        get => Array.IndexOf(BackdropOptions, SelectedBackdrop);
        set { if (CanEdit && (uint)value < BackdropOptions.Length) SelectedBackdrop = BackdropOptions[value]; }
    }

    partial void OnSelectedThemeChanged(string value) { OnPropertyChanged(nameof(ThemeIndex)); MarkDirty(); }
    partial void OnSelectedBackdropChanged(string value) { OnPropertyChanged(nameof(BackdropIndex)); MarkDirty(); }
    partial void OnHasUnsavedChangesChanged(bool value) => OnPropertyChanged(nameof(CanApply));

    private void MarkDirty()
    {
        if (_isLoading) return;
        HasUnsavedChanges = SelectedTheme != _originalTheme || SelectedBackdrop != _originalBackdrop;
        ErrorMessage = "";
    }

    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_initialized)
            return;

        try
        {
            var settings = await _themeSettingsService.LoadAsync(ct);
            _originalTheme = Normalize(settings.ElementTheme, AllowedThemes, "Default");
            _originalBackdrop = Normalize(settings.BackdropType, AllowedBackdrops, "Acrylic");
            Reload();
            _initialized = CanEdit = true;
        }
        catch (Exception ex) { ErrorMessage = $"Не удалось загрузить оформление. {ex.Message}"; }
    }

    [RelayCommand]
    private void Reload()
    {
        _isLoading = true;
        try
        {
            SelectedTheme = _originalTheme;
            SelectedBackdrop = _originalBackdrop;
            HasUnsavedChanges = false;
            ErrorMessage = "";
        }
        finally { _isLoading = false; }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!CanApply) return;
        CanEdit = false;
        try
        {
            var draft = new ThemeSettingsDraft(
                Normalize(SelectedTheme, AllowedThemes, "Default"),
                Normalize(SelectedBackdrop, AllowedBackdrops, "Acrylic"));
            await _themeSettingsService.SaveAndApplyAsync(draft);
            _originalTheme = draft.ElementTheme;
            _originalBackdrop = draft.BackdropType;
            HasUnsavedChanges = false;
            ErrorMessage = "";
        }
        catch (Exception ex) { ErrorMessage = $"Не удалось сохранить оформление. {ex.Message}"; }
        finally { CanEdit = true; }
    }

    private static string Normalize(string? value, HashSet<string> allowed, string fallback)
        => string.IsNullOrWhiteSpace(value) || !allowed.Contains(value)
            ? fallback
            : value;
}
