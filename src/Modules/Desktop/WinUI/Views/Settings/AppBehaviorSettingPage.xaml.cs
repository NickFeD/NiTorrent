using NiTorrent.Presentation.Features.Settings;

namespace NiTorrent.App.Views;

public sealed partial class AppBehaviorSettingPage : Page
{
    public AppBehaviorSettingsViewModel ViewModel { get; }

    public AppBehaviorSettingPage()
    {
        ViewModel = DesktopServices.GetService<AppBehaviorSettingsViewModel>();
        DataContext = ViewModel;

        InitializeComponent();
        Loaded += OnLoaded;
        Bindings.Update();
    }

    public Task<bool> CanLeaveAsync() => SettingsChanges.ConfirmAsync(this, ViewModel.CanEdit,
        () => ViewModel.HasUnsavedChanges, ViewModel.SaveCommand, ViewModel.ReloadCommand);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await ViewModel.EnsureLoadedAsync();
    }
}
