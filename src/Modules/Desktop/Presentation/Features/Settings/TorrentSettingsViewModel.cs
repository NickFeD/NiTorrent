using NiTorrent.Torrents.Contracts;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NiTorrent.Application.Settings;
using NiTorrent.Application.Settings.Enums;
using NiTorrent.Presentation.Abstractions;

namespace NiTorrent.Presentation.Features.Settings;

public partial class TorrentSettingsViewModel : ObservableObject
{
    private static readonly int[] FastResumeIntervalValues = LibtorrentSettings.FastResumeIntervals.ToArray();

    private readonly ITorrentSettings _settingsModule;
    private readonly IPickerHelper _picker;
    private EngineProfile _profile;
    public ObservableCollection<SizeUnit> Units { get; } =
        new() { SizeUnit.B, SizeUnit.KB, SizeUnit.MB, SizeUnit.GB };

    public ObservableCollection<TorrentFastResumeMode> FastResumeModes { get; } =
        new() { TorrentFastResumeMode.BestEffort, TorrentFastResumeMode.Accurate };

    public IReadOnlyList<string> FastResumeIntervals { get; } = FastResumeIntervalValues
        .Select(minutes => minutes == 0 ? "Только при закрытии" : $"{minutes} мин")
        .ToArray();

    public TorrentSettingsViewModel(ITorrentSettings settingsModule, IPickerHelper picker)
    {
        _settingsModule = settingsModule;
        _picker = picker;
        _profile = settingsModule.ActiveProfile;
    }

    [ObservableProperty] public partial string DefaultDownloadPath { get; set; } = "";

    [ObservableProperty] public partial double DownloadRateValue { get; set; }
    [ObservableProperty] public partial SizeUnit SelectedDownloadUnit { get; set; } = SizeUnit.MB;

    [ObservableProperty] public partial double UploadRateValue { get; set; }
    [ObservableProperty] public partial SizeUnit SelectedUploadUnit { get; set; } = SizeUnit.MB;

    [ObservableProperty] public partial double DiskReadRateValue { get; set; }
    [ObservableProperty] public partial SizeUnit SelectedDiskReadUnit { get; set; } = SizeUnit.MB;

    [ObservableProperty] public partial double DiskWriteRateValue { get; set; }
    [ObservableProperty] public partial SizeUnit SelectedDiskWriteUnit { get; set; } = SizeUnit.MB;

    [ObservableProperty] public partial bool AllowDht { get; set; }
    [ObservableProperty] public partial bool AllowPortForwarding { get; set; }
    [ObservableProperty] public partial bool AllowLocalPeerDiscovery { get; set; }

    [ObservableProperty] public partial double MaximumConnections { get; set; }
    [ObservableProperty] public partial double MaximumOpenFiles { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditFastResumeInterval))]
    public partial bool AutoSaveLoadFastResume { get; set; }
    [ObservableProperty] public partial bool AutoSaveLoadMagnetLinkMetadata { get; set; }
    [ObservableProperty] public partial TorrentFastResumeMode SelectedFastResumeMode { get; set; } = TorrentFastResumeMode.BestEffort;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectProfile), nameof(CanSave))]
    public partial bool HasUnsavedChanges { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectProfile), nameof(CanEditFastResumeInterval))]
    public partial bool CanEdit { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave), nameof(SaveLabel))]
    private partial bool RetryApply { get; set; }

    public bool CanSave => HasUnsavedChanges || RetryApply;
    public bool HasError => ErrorMessage.Length != 0;
    public bool CanSelectProfile => CanEdit && !HasUnsavedChanges;
    public bool HasMonoOptions => _profile == EngineProfile.MonoTorrent;
    public bool HasLibtorrentOptions => _profile == EngineProfile.Libtorrent;
    public bool CanEditFastResumeInterval => HasLibtorrentOptions && CanEdit && AutoSaveLoadFastResume;
    public string FastResumeDescription => HasMonoOptions
        ? "Сохранять прогресс при выходе, чтобы при следующем запуске не проверять заново неизменённые файлы."
        : "Сохранять прогресс для следующего запуска, чтобы не проверять заново неизменённые файлы.";
    public bool IsActiveProfile => _profile == _settingsModule.ActiveProfile;
    public string SaveLabel => RetryApply ? "Повторить" : IsActiveProfile ? "Применить" : "Сохранить";
    public string ProfileHint => IsActiveProfile
        ? "Этот движок работает сейчас. Настройки применятся сразу после сохранения."
        : "Профиль будет использован при запуске с этим движком. Сохранение не переключает движок.";

    public int ProfileIndex
    {
        get => (int)_profile;
        set
        {
            if (!CanSelectProfile || value == ProfileIndex || !Enum.IsDefined((EngineProfile)value)) return;
            _profile = (EngineProfile)value;
            Load(_settingsModule.Current);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasMonoOptions));
            OnPropertyChanged(nameof(HasLibtorrentOptions));
            OnPropertyChanged(nameof(CanEditFastResumeInterval));
            OnPropertyChanged(nameof(FastResumeDescription));
            OnPropertyChanged(nameof(IsActiveProfile));
            OnPropertyChanged(nameof(SaveLabel));
            OnPropertyChanged(nameof(ProfileHint));
        }
    }

    private int _fastResumeIntervalIndex = Array.IndexOf(FastResumeIntervalValues, LibtorrentSettings.DefaultFastResumeIntervalMinutes);

    public int FastResumeIntervalIndex
    {
        get => _fastResumeIntervalIndex;
        set
        {
            if (value < 0 || value >= FastResumeIntervalValues.Length) return;
            if (SetProperty(ref _fastResumeIntervalIndex, value)) MarkDirty();
        }
    }

    private bool _isLoading;
    private bool _initialized;

    partial void OnDefaultDownloadPathChanged(string value) => MarkDirty();
    partial void OnDownloadRateValueChanged(double value) => MarkDirty();
    partial void OnSelectedDownloadUnitChanged(SizeUnit value) => MarkDirty();
    partial void OnUploadRateValueChanged(double value) => MarkDirty();
    partial void OnSelectedUploadUnitChanged(SizeUnit value) => MarkDirty();
    partial void OnDiskReadRateValueChanged(double value) => MarkDirty();
    partial void OnSelectedDiskReadUnitChanged(SizeUnit value) => MarkDirty();
    partial void OnDiskWriteRateValueChanged(double value) => MarkDirty();
    partial void OnSelectedDiskWriteUnitChanged(SizeUnit value) => MarkDirty();
    partial void OnAllowDhtChanged(bool value) => MarkDirty();
    partial void OnAllowPortForwardingChanged(bool value) => MarkDirty();
    partial void OnAllowLocalPeerDiscoveryChanged(bool value) => MarkDirty();
    partial void OnMaximumConnectionsChanged(double value) => MarkDirty();
    partial void OnMaximumOpenFilesChanged(double value) => MarkDirty();
    partial void OnAutoSaveLoadFastResumeChanged(bool value) => MarkDirty();
    partial void OnAutoSaveLoadMagnetLinkMetadataChanged(bool value) => MarkDirty();
    partial void OnSelectedFastResumeModeChanged(TorrentFastResumeMode value) => MarkDirty();

    private void MarkDirty()
    {
        if (_isLoading || !CanEdit) return;
        RetryApply = false;
        HasUnsavedChanges = true;
        ErrorMessage = "";
    }

    public async Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_initialized) return;
        Load(await _settingsModule.GetAsync(ct));
        _initialized = true;
        CanEdit = true;
    }

    private void Load(AppSettings settings)
    {
        _isLoading = true;
        try
        {
            var profile = settings.GetProfile(_profile);
            DownloadRateValue = SizeFormatter.ToUnit(profile.MaximumDownloadRate, SelectedDownloadUnit);
            UploadRateValue = SizeFormatter.ToUnit(profile.MaximumUploadRate, SelectedUploadUnit);
            AllowDht = profile.AllowDht;
            AllowPortForwarding = profile.AllowPortForwarding;
            AllowLocalPeerDiscovery = profile.AllowLocalPeerDiscovery;
            MaximumConnections = profile.MaximumConnections;
            MaximumOpenFiles = profile.MaximumOpenFiles;

            var mono = profile as MonoTorrentSettings;
            DiskReadRateValue = SizeFormatter.ToUnit(mono?.MaximumDiskReadRate ?? 0, SelectedDiskReadUnit);
            DiskWriteRateValue = SizeFormatter.ToUnit(mono?.MaximumDiskWriteRate ?? 0, SelectedDiskWriteUnit);
            AutoSaveLoadFastResume = profile.AutoSaveLoadFastResume;
            var interval = (profile as LibtorrentSettings)?.FastResumeIntervalMinutes ?? LibtorrentSettings.DefaultFastResumeIntervalMinutes;
            if (!LibtorrentSettings.FastResumeIntervals.Contains(interval)) interval = LibtorrentSettings.DefaultFastResumeIntervalMinutes;
            SetProperty(ref _fastResumeIntervalIndex, Array.IndexOf(FastResumeIntervalValues, interval), nameof(FastResumeIntervalIndex));
            AutoSaveLoadMagnetLinkMetadata = mono?.AutoSaveLoadMagnetLinkMetadata ?? false;
            SelectedFastResumeMode = mono?.FastResumeMode ?? TorrentFastResumeMode.BestEffort;
            RetryApply = false;
            HasUnsavedChanges = false;
            ErrorMessage = "";
        }
        finally { _isLoading = false; }
    }

    [RelayCommand]
    private async Task BrowseDefaultPathAsync()
    {
        var folder = await _picker.PickSingleFolderPathAsync();
        if (!string.IsNullOrWhiteSpace(folder))
            DefaultDownloadPath = folder;
    }

    private static int Rate(double value, SizeUnit unit)
    {
        var bytes = value * SizeFormatter.Parse(1, unit);
        if (!Enum.IsDefined(unit) || !double.IsFinite(bytes) || bytes < 0 || bytes > int.MaxValue || (bytes > 0 && bytes < 1))
            throw new ArgumentException("Укажите 0 для снятия ограничения или скорость от 1 до 2 147 483 647 байт/с.");
        return (int)bytes;
    }

    private static int Count(double value)
    {
        if (!double.IsInteger(value) || value < 1 || value > int.MaxValue)
            throw new ArgumentException("Число соединений и открытых файлов должно быть целым и больше нуля.");
        return (int)value;
    }

    private TorrentEngineSettings CreateDraft()
    {
        TorrentEngineSettings draft = HasMonoOptions
            ? new MonoTorrentSettings
            {
                MaximumDiskReadRate = Rate(DiskReadRateValue, SelectedDiskReadUnit),
                MaximumDiskWriteRate = Rate(DiskWriteRateValue, SelectedDiskWriteUnit),
                AutoSaveLoadMagnetLinkMetadata = AutoSaveLoadMagnetLinkMetadata,
                FastResumeMode = SelectedFastResumeMode
            }
            : new LibtorrentSettings
            {
                FastResumeIntervalMinutes = FastResumeIntervalIndex >= 0
                    ? FastResumeIntervalValues[FastResumeIntervalIndex]
                    : throw new ArgumentException("Выберите интервал автосохранения.")
            };
        draft.MaximumDownloadRate = Rate(DownloadRateValue, SelectedDownloadUnit);
        draft.MaximumUploadRate = Rate(UploadRateValue, SelectedUploadUnit);
        draft.AllowDht = AllowDht;
        draft.AllowPortForwarding = AllowPortForwarding;
        draft.AllowLocalPeerDiscovery = AllowLocalPeerDiscovery;
        draft.MaximumConnections = Count(MaximumConnections);
        draft.MaximumOpenFiles = Count(MaximumOpenFiles);
        draft.AutoSaveLoadFastResume = AutoSaveLoadFastResume;
        return draft;
    }

    [RelayCommand]
    private async Task Save(CancellationToken ct)
    {
        if (!CanEdit || !CanSave) return;
        CanEdit = false;
        ErrorMessage = "";
        try
        {
            await _settingsModule.SaveProfileAsync(CreateDraft(), ct);
            RetryApply = false;
            HasUnsavedChanges = false;
        }
        catch (EngineProfileApplyException ex)
        {
            ErrorMessage = ex.Message;
            RetryApply = true;
            HasUnsavedChanges = false;
        }
        catch (ArgumentException ex) { ErrorMessage = ex.Message; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { ErrorMessage = $"Не удалось сохранить профиль. {ex.Message}"; }
        finally { CanEdit = true; }
    }

    [RelayCommand]
    private void Reload() => Load(_settingsModule.Current);
}
