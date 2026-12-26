using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NiTorrent.Application.Abstractions;
using NiTorrent.Application.Common;
using NiTorrent.Presentation.Abstractions;

namespace NiTorrent.Presentation.Features.Settings;

public partial class AppUpdateSettingViewModel : ObservableObject
{
    private readonly IAppInfo _appInfo;
    private readonly IUpdateService _updates;
    private readonly IUriLauncher _launcher;
    private readonly IDialogService _dialogs;

    private string _changeLog = string.Empty;
    private Uri? _downloadUri;

    [ObservableProperty]
    private string currentVersion = "";
    [ObservableProperty]
    private string lastUpdateCheck = "Never";
    [ObservableProperty]
    private bool isUpdateAvailable;
    [ObservableProperty]
    private bool isLoading;
    [ObservableProperty]
    private bool isCheckButtonEnabled = true;
    [ObservableProperty]
    private string loadingStatus = "Проверка не выполнялась";

    public AppUpdateSettingViewModel(
        IAppInfo appInfo,
        IUpdateService updates,
        IUriLauncher launcher,
        IDialogService dialogs)
    {
        _appInfo = appInfo;
        _updates = updates;
        _launcher = launcher;
        _dialogs = dialogs;

        CurrentVersion = $"Текущая версия {_appInfo.VersionWithPrefix}";
        LastUpdateCheck = "";
    }

    [RelayCommand]
    private async Task CheckForUpdateAsync(CancellationToken ct)
    {
        IsLoading = true;
        IsUpdateAvailable = false;
        IsCheckButtonEnabled = false;
        LoadingStatus = "Проверяем стабильные версии NiTorrent…";

        try
        {
            var result = await _updates.CheckAsync(_appInfo.Version, ct);

            LastUpdateCheck = $"Последняя проверка {DateTimeOffset.Now:dd.MM.yyyy HH:mm}";
            _changeLog = result.ChangeLog ?? string.Empty;
            _downloadUri = result.DownloadUri ?? _updates.GetDefaultReleasesUri();

            IsUpdateAvailable = result.IsUpdateAvailable;
            LoadingStatus = result.StatusMessage;
        }
        catch (Exception ex)
        {
            LoadingStatus = UserErrorMapper.ToMessage(ex, "Не удалось проверить обновления.");
        }
        finally
        {
            IsLoading = false;
            IsCheckButtonEnabled = true;
        }
    }

    [RelayCommand]
    private Task GoToUpdateAsync(CancellationToken ct)
    {
        var uri = _downloadUri ?? _updates.GetDefaultReleasesUri();
        return _launcher.LaunchAsync(uri, ct);
    }

    [RelayCommand]
    private Task GetReleaseNotesAsync(CancellationToken ct)
    {
        var text = string.IsNullOrWhiteSpace(_changeLog) ? "Описание релиза отсутствует." : _changeLog;
        return _dialogs.ShowTextAsync("Что нового", text, ct);
    }

}
