using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NiTorrent.Presentation.Features.Settings;

namespace NiTorrent.App.Views;

public sealed partial class TorrentSettingPage : Page
{
    private bool _leavePromptActive;
    private bool _restoringProfile;

    public TorrentSettingsViewModel ViewModel { get; }
    public bool HasPendingChanges => ViewModel.CanSave || ViewModel.SaveCommand.IsRunning || HasFocusedNumberBox();

    public TorrentSettingPage()
    {
        ViewModel = DesktopServices.GetService<TorrentSettingsViewModel>();
        DataContext = ViewModel;

        InitializeComponent();
        Loaded += OnLoaded;
        Bindings.Update();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        await ViewModel.EnsureLoadedAsync();
    }

    private async void OnProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox selector || !ViewModel.CanEdit || _restoringProfile || selector.SelectedIndex < 0 ||
            selector.SelectedIndex == ViewModel.ProfileIndex) return;
        var requested = selector.SelectedIndex;
        _restoringProfile = true;
        selector.SelectedIndex = ViewModel.ProfileIndex;
        _restoringProfile = false;
        if (await CanLeaveAsync()) ViewModel.ProfileIndex = requested;
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CanEdit) ViewModel.ReloadCommand.Execute(null);
    }

    public async Task<bool> CanLeaveAsync()
    {
        if (_leavePromptActive || ViewModel.SaveCommand.IsRunning) return false;
        // NumberBox normalizes typed text into Value when its editor loses focus.
        if (HasFocusedNumberBox() && !ProfileSelector.Focus(FocusState.Programmatic)) return false;
        if (!ViewModel.CanSave) return true;
        if (XamlRoot is not { } root) return false;
        _leavePromptActive = true;
        try
        {
            var prompt = new ContentDialog
            {
                XamlRoot = root,
                Title = "Несохранённые настройки профиля",
                Content = "Сохранить изменения профиля?",
                PrimaryButtonText = "Сохранить",
                SecondaryButtonText = "Отбросить",
                CloseButtonText = "Остаться",
                DefaultButton = ContentDialogButton.Close
            };
            switch (await prompt.ShowAsync())
            {
                case ContentDialogResult.Primary:
                    await ViewModel.SaveCommand.ExecuteAsync(null);
                    return !ViewModel.CanSave && !ViewModel.HasError;
                case ContentDialogResult.Secondary:
                    ViewModel.ReloadCommand.Execute(null);
                    return true;
                default: return false;
            }
        }
        finally { _leavePromptActive = false; }
    }

    private bool HasFocusedNumberBox()
    {
        if (XamlRoot is not { } root) return false;
        for (var element = FocusManager.GetFocusedElement(root) as DependencyObject; element is not null && element != this;
             element = VisualTreeHelper.GetParent(element))
            if (element is NumberBox) return true;
        return false;
    }
}
