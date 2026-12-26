using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NiTorrent.Application.Settings.Enums;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Presentation.Features.Settings;

public partial class AppBehaviorSettingsViewModel(ITorrentSettings settings) : ObservableObject
{
    [ObservableProperty] public partial int CloseBehaviorIndex { get; set; } = (int)AppCloseBehavior.AskUser;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanApply))] public partial bool HasUnsavedChanges { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanApply))] public partial bool CanEdit { get; private set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = "";
    public bool CanApply => CanEdit && HasUnsavedChanges;
    public bool HasError => ErrorMessage.Length != 0;

    partial void OnCloseBehaviorIndexChanged(int value)
    {
        if (value < 0) return;
        HasUnsavedChanges = value != (int)settings.Current.CloseBehavior;
        ErrorMessage = "";
    }

    public async Task EnsureLoadedAsync()
    {
        if (CanEdit) return;
        try
        {
            CloseBehaviorIndex = (int)(await settings.GetAsync()).CloseBehavior;
            CanEdit = true;
        }
        catch (Exception ex) { ErrorMessage = $"Не удалось загрузить настройки. {ex.Message}"; }
    }

    [RelayCommand]
    private void Reload()
    {
        CloseBehaviorIndex = (int)settings.Current.CloseBehavior;
        HasUnsavedChanges = false;
        ErrorMessage = "";
    }

    [RelayCommand]
    private async Task Save(CancellationToken ct)
    {
        if (!CanEdit || !HasUnsavedChanges || !Enum.IsDefined((AppCloseBehavior)CloseBehaviorIndex)) return;
        CanEdit = false;
        try
        {
            await settings.SaveCloseBehaviorAsync((AppCloseBehavior)CloseBehaviorIndex, ct);
            HasUnsavedChanges = false;
            ErrorMessage = "";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { ErrorMessage = $"Не удалось сохранить настройки. {ex.Message}"; }
        finally { CanEdit = true; }
    }
}
