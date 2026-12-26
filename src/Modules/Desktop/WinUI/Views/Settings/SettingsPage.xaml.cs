namespace NiTorrent.App.Views.Settings;

public sealed partial class SettingsPage : Page
{
    public SettingsPage() => InitializeComponent();

    private void TorrentSettingPage_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(TorrentSettingPage));
    private void EngineSettingPage_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(EngineSettingPage));
    private void AppBehaviorSettingPage_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(AppBehaviorSettingPage));
    private void ThemeSettingPage_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(ThemeSettingPage));
    private void AppUpdateSettingPage_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(AppUpdateSettingPage));
    private void AboutUsSettingPage_Click(object sender, RoutedEventArgs e) => Frame.Navigate(typeof(AboutUsSettingPage));
}
