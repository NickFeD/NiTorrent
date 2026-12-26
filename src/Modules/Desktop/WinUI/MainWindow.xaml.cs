using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Input;
using NiTorrent.Presentation.Features.Shell;
using WinUIEx;

namespace NiTorrent.App.Views;

public sealed partial class MainWindow : WindowEx
{
    public MainViewModel ViewModel { get; } = DesktopServices.GetService<MainViewModel>();
    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        var navigation = (JsonNavigationService)DesktopServices.GetService<IJsonNavigationService>();
        navigation.Initialize(NavView, NavFrame, NavigationPageMappings.PageDictionary)
            .ConfigureDefaultPage(typeof(TorrentPage))
            .ConfigureSettingsPage(typeof(SettingsPage))
            .ConfigureJsonFile("Assets/NavViewMenu/AppData.json");
    }

    private void Frame_Navigated(object sender, NavigationEventArgs args)
    {
        bool downloads = args.Content is TorrentPage;
        ShowSettingsHeader(args.Content);
        AppTitleBar.IsBackButtonVisible = !downloads;
        AppTitleBar.IsBackButtonEnabled = NavFrame.CanGoBack;
        if (downloads) NavFrame.BackStack.Clear();
    }

    private void ShowSettingsHeader(object page)
    {
        var title = page switch
        {
            SettingsPage => "Настройки",
            EngineSettingPage => "Торрент-движок",
            TorrentSettingPage => "Профили движков",
            AppBehaviorSettingPage => "Поведение приложения",
            ThemeSettingPage => "Внешний вид",
            AppUpdateSettingPage => "Обновления",
            AboutUsSettingPage => "О приложении",
            _ => null
        };
        SettingsHeader.Visibility = title is null ? Visibility.Collapsed : Visibility.Visible;
        if (title is null) return;
        bool root = page is SettingsPage;
        HeaderArea.MaxWidth = root ? 960 : 992;
        RootTitle.Visibility = root ? Visibility.Visible : Visibility.Collapsed;
        BreadCrumbNav.Visibility = root ? Visibility.Collapsed : Visibility.Visible;
        if (root) return;

        // The same profile editor has two paths. Back uses Frame history, the trail uses parents.
        var steps = new List<BreadcrumbStep> { new("Настройки", typeof(SettingsPage)) };
        if (page is TorrentSettingPage && NavFrame.BackStack.LastOrDefault()?.SourcePageType == typeof(EngineSettingPage))
            steps.Add(new("Торрент-движок", typeof(EngineSettingPage)));
        steps.Add(new(title, page.GetType()));
        BreadCrumbNav.ItemsSource = steps;
    }

    private async void Breadcrumb_Click(Microsoft.UI.Xaml.Controls.BreadcrumbBar sender, Microsoft.UI.Xaml.Controls.BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Item is BreadcrumbStep step && step.Page != NavFrame.CurrentSourcePageType &&
            await CanExitWorkspaceAsync()) NavFrame.Navigate(step.Page);
    }

    private async void ToggleTheme_Key(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await DesktopServices.GetService<IThemeService>().SetElementThemeWithoutSaveAsync();
    }

    private async void Back_Click(Microsoft.UI.Xaml.Controls.TitleBar sender, object args) => await GoBackAsync();
    private async void GoBack_Key(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await GoBackAsync();
    }

    private async void Root_PointerPressed(object sender, PointerRoutedEventArgs args)
    {
        if (!args.GetCurrentPoint(null).Properties.IsXButton1Pressed) return;
        args.Handled = true;
        await GoBackAsync();
    }

    public bool HasPendingWorkspaceEdits => NavFrame.Content switch
    {
        TorrentDetailsPage page => page.ViewModel.Dirty,
        TorrentSettingPage page => page.HasPendingChanges,
        EngineSettingPage page => page.HasPendingChanges,
        AppBehaviorSettingPage page => page.ViewModel.HasUnsavedChanges,
        ThemeSettingPage page => page.ViewModel.HasUnsavedChanges,
        _ => false
    };

    private bool _checkingChanges;
    public async Task<bool> CanExitWorkspaceAsync()
    {
        if (_checkingChanges) return false;
        _checkingChanges = true;
        try
        {
            return NavFrame.Content switch
            {
                TorrentDetailsPage page => await page.CanLeaveAsync(),
                TorrentSettingPage page => await page.CanLeaveAsync(),
                EngineSettingPage page => await page.CanLeaveAsync(),
                AppBehaviorSettingPage page => await page.CanLeaveAsync(),
                ThemeSettingPage page => await page.CanLeaveAsync(),
                _ => true
            };
        }
        finally { _checkingChanges = false; }
    }

    private async Task GoBackAsync()
    {
        if (NavFrame.Content is TorrentDetailsPage page && await page.HandleBackAsync()) return;
        if (NavFrame.CanGoBack && await CanExitWorkspaceAsync()) NavFrame.GoBack();
    }

    private async void CloseSection_Click(object sender, RoutedEventArgs args)
    {
        if (await CanExitWorkspaceAsync()) ShowDownloads();
    }
    private void Settings_Click(object sender, RoutedEventArgs args) => OpenSettings();

    public async void OpenSettings()
    {
        if (!await CanExitWorkspaceAsync()) return;
        if (NavFrame.Content is not SettingsPage) NavFrame.Navigate(typeof(SettingsPage));
    }

    private TorrentPage ShowDownloads()
    {
        if (NavFrame.Content is not TorrentPage) NavFrame.Navigate(typeof(TorrentPage));
        return (TorrentPage)NavFrame.Content;
    }

    public async void OpenAddMenu()
    {
        if (!await CanExitWorkspaceAsync()) return;
        ShowDownloads().ShowAddMenu();
    }

    public async Task OpenMagnetLinkFromActivationAsync(string magnetLink, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(magnetLink)) return;
        if (!await CanExitWorkspaceAsync()) return;
        cancellationToken.ThrowIfCancellationRequested();
        await ShowDownloads().ViewModel.AddMagnet(magnetLink, cancellationToken);
    }

    public async Task OpenTorrentFileFromActivationAsync(string filePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        if (!await CanExitWorkspaceAsync()) return;
        cancellationToken.ThrowIfCancellationRequested();
        await ShowDownloads().ViewModel.AddTorrentFileAsync(filePath, cancellationToken);
    }
}
