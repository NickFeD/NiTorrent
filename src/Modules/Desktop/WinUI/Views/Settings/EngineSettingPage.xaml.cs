using NiTorrent.Desktop.Contracts;

namespace NiTorrent.App.Views;

public sealed partial class EngineSettingPage : Page
{
    private readonly ITorrentEngineSelectionService _engineSelection;
    private bool _initializing = true;
    private bool _saving;
    private bool _leavePromptActive;
    private TorrentEngineChoice _draft;

    public bool IsMonoTorrentActive => _engineSelection.ActiveEngine == TorrentEngineChoice.MonoTorrent;
    public string ActiveEngineName => IsMonoTorrentActive ? "MonoTorrent" : "libtorrent Rasterbar";
    public bool HasPendingChanges => _saving || _draft != _engineSelection.PreferredEngine;

    public EngineSettingPage()
    {
        _engineSelection = DesktopServices.GetService<ITorrentEngineSelectionService>();
        _draft = _engineSelection.PreferredEngine;
        InitializeComponent();
        LibtorrentChoice.IsEnabled = _engineSelection.IsLibtorrentAvailable;
        EngineProfileSelector.SelectedIndex = (int)_draft;
        _initializing = false;
        UpdateEditor();
        Bindings.Update();
    }

    private void OnEngineProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _saving || EngineProfileSelector.SelectedIndex < 0) return;
        _draft = (TorrentEngineChoice)EngineProfileSelector.SelectedIndex;
        SaveError.IsOpen = false;
        UpdateEditor();
    }

    private void Discard_Click(object sender, RoutedEventArgs e) => Discard();

    private void Discard()
    {
        _draft = _engineSelection.PreferredEngine;
        EngineProfileSelector.SelectedIndex = (int)_draft;
        SaveError.IsOpen = false;
        UpdateEditor();
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    private async Task<bool> SaveAsync()
    {
        if (_saving) return false;
        if (!HasPendingChanges) return true;
        _saving = true;
        SaveError.IsOpen = false;
        UpdateEditor();
        try
        {
            await _engineSelection.SelectAsync(_draft);
            return true;
        }
        catch (Exception ex)
        {
            SaveError.Message = ex.Message;
            SaveError.IsOpen = true;
            return false;
        }
        finally
        {
            _saving = false;
            UpdateEditor();
        }
    }

    private void UpdateEditor()
    {
        EngineProfileSelector.IsEnabled = ProfilesButton.IsEnabled = !_saving;
        DiscardButton.IsEnabled = SaveButton.IsEnabled = !_saving && HasPendingChanges;
        EngineSwitchMessage.Text = _engineSelection.IsEnvironmentOverride
            ? "Выбор будет сохранён. Для его применения уберите NITORRENT_ENGINE и перезапустите NiTorrent."
            : _engineSelection.PreferredEngine == TorrentEngineChoice.Libtorrent && !_engineSelection.IsLibtorrentAvailable && !HasPendingChanges
                ? "libtorrent недоступен в этой сборке. Сейчас работает MonoTorrent."
                : "Изменения вступят в силу после полного выхода из NiTorrent, включая трей, и следующего запуска.";
    }

    private async void OpenProfiles_Click(object sender, RoutedEventArgs e)
    {
        if (await CanLeaveAsync()) Frame?.Navigate(typeof(TorrentSettingPage));
    }

    public async Task<bool> CanLeaveAsync()
    {
        if (_saving || _leavePromptActive) return false;
        if (!HasPendingChanges) return true;
        if (XamlRoot is not { } root) return false;
        _leavePromptActive = true;
        try
        {
            var prompt = new ContentDialog
            {
                XamlRoot = root,
                Title = "Несохранённый выбор движка",
                Content = "Сохранить выбор для следующего запуска?",
                PrimaryButtonText = "Сохранить",
                SecondaryButtonText = "Отбросить",
                CloseButtonText = "Остаться",
                DefaultButton = ContentDialogButton.Close
            };
            switch (await prompt.ShowAsync())
            {
                case ContentDialogResult.Primary: return await SaveAsync();
                case ContentDialogResult.Secondary: Discard(); return true;
                default: return false;
            }
        }
        finally { _leavePromptActive = false; }
    }
}
