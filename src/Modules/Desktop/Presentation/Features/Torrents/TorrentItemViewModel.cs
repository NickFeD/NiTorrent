using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NiTorrent.Application.Common;

using NiTorrent.Application.Torrents.DTo;
using NiTorrent.Torrents.Contracts;
using NiTorrent.Domain.Torrents;
using NiTorrent.Presentation.Abstractions;
using TorrentLifecycleState = NiTorrent.Application.Torrents.Enum.TorrentLifecycleState;

namespace NiTorrent.Presentation.Features.Torrents;

public partial class TorrentItemViewModel : ObservableObject, IDisposable
{
    private bool _isDisposed;
    private readonly Func<TorrentItemViewModel, bool, Task> _removeAsync;
    private readonly IFolderLauncher _folderLauncher;
    private readonly IDialogService _dialogs;
    private readonly ITorrentsModule _torrentsModule;
    private TorrentListItem _item;

    public Guid Id => _item.Id;
    public SpeedHistory History { get; } = new();
    [ObservableProperty] public partial bool IsMarked { get; set; }
    public long SizeBytes => _item.Size;

    public Task<IReadOnlyList<TorrentFileEntry>> GetSelectedFilesAsync(CancellationToken ct = default)
        => _torrentsModule is ITorrentFilesQuery query
            ? query.GetSelectedFilesAsync(Id, ct)
            : throw new InvalidOperationException("Torrent file information is unavailable.");

    public string Size => SizeFormatter.FormatBytes(_item.Size);
    public string SizeDetailsText => $"{Size} ({_item.Size:N0} байт)";
    public string Name => _item.Name;
    public string SavePath => _item.SavePath;
    public string HashText => string.IsNullOrWhiteSpace(_item.InfoHash) ? "—" : _item.InfoHash;
    public string AddedAtText => "—";

    public long DownloadedBytes => Math.Clamp((long)Math.Round(_item.Size * Progress / 100d), 0, _item.Size);
    public long RemainingBytes => Math.Max(0, _item.Size - DownloadedBytes);
    public string DownloadedText => $"{SizeFormatter.FormatBytes(DownloadedBytes)} ({DownloadedBytes:N0} байт)";
    public string RemainingText => RemainingBytes <= 0 ? "—" : SizeFormatter.FormatBytes(RemainingBytes);
    public string ProgressSummaryText => $"{SizeFormatter.FormatBytes(DownloadedBytes)} из {Size}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    [NotifyPropertyChangedFor(nameof(DownloadedBytes))]
    [NotifyPropertyChangedFor(nameof(RemainingBytes))]
    [NotifyPropertyChangedFor(nameof(DownloadedText))]
    [NotifyPropertyChangedFor(nameof(RemainingText))]
    [NotifyPropertyChangedFor(nameof(ProgressSummaryText))]
    public partial double Progress { get; set; }

    public string ProgressText => $"{Progress:F1}%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRetry))]
    public partial TorrentRuntimeStatus State { get; set; }

    public bool CanRetry => State.State == TorrentLifecycleState.Error && _torrentsModule.EngineError is null;

    [ObservableProperty]
    public partial string StateText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsCompleted { get; set; }

    [ObservableProperty]
    public partial string DownloadSpeed { get; set; } = "0 B";

    [ObservableProperty]
    public partial string UploadSpeed { get; set; } = "0 B";

    [ObservableProperty]
    public partial string PeersText { get; set; } = "—";

    [ObservableProperty]
    public partial string TrackersText { get; set; } = "—";

    [ObservableProperty]
    public partial string EtaText { get; set; } = "—";

    [ObservableProperty]
    public partial bool IsFavorite { get; set; }

    public TorrentItemViewModel(
        TorrentListItem item,
        Func<TorrentItemViewModel, bool, Task> removeAsync,
        IDialogService dialogs,
        IFolderLauncher folderLauncher,
        ITorrentsModule torrents)
    {
        _removeAsync = removeAsync;
        _folderLauncher = folderLauncher;
        _dialogs = dialogs;
        _torrentsModule = torrents;
        _item = item;
        State = new TorrentRuntimeStatus(Id, Application.Torrents.Enum.TorrentLifecycleState.Unknown, null, 0, 0, 0);
    }

    private static string BuildStateText(TorrentRuntimeStatus status)
    {
        if (!string.IsNullOrWhiteSpace(status.ErrorMessage))
            return status.ErrorMessage;

        return status.State switch
        {
            TorrentLifecycleState.Unknown => "Неизвестно",
            TorrentLifecycleState.Stopped => "Остановлен",
            TorrentLifecycleState.Paused => "На паузе",
            TorrentLifecycleState.FetchingMetadata => "Получение метаданных",
            TorrentLifecycleState.Checking => "Проверка",
            TorrentLifecycleState.Downloading => "Скачивание",
            TorrentLifecycleState.Seeding => "Раздача",
            //TorrentLifecycleState.Completed => "Завершён",
            TorrentLifecycleState.Error => "Ошибка",
            TorrentLifecycleState.Preparing => status.DesiredStatus == TorrentDownloadStatus.Paused ? "Подготовка • Пауза" : "Подготовка",
            TorrentLifecycleState.Deleting => "Удаление",
            _ => "Неизвестно"
        };
    }

    private bool CanStart()
        => _item.Status is TorrentDownloadStatus.Created or TorrentDownloadStatus.Paused or TorrentDownloadStatus.Failed;
    //=> State.State is TorrentLifecycleState.Stopped or TorrentLifecycleState.Paused or TorrentLifecycleState.Error;

    private bool CanPause()
        => _item.Status == TorrentDownloadStatus.Running;
    // => State.State is TorrentLifecycleState.FetchingMetadata or TorrentLifecycleState.Checking or TorrentLifecycleState.Downloading or TorrentLifecycleState.Seeding;

    private bool CanOpenFolder()
        => !string.IsNullOrWhiteSpace(SavePath);

    private static bool CanRemove()
        => true;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync(CancellationToken ct)
    {
        try
        {
            await _torrentsModule.StartAsync(Id, ct);
            _item = _item with { Status = TorrentDownloadStatus.Running };
            RefreshIntentCommands();
        }
        catch (Exception ex)
        {
            await _dialogs.ShowTextAsync("Ошибка запуска", UserErrorMapper.ToMessage(ex, "Не удалось запустить торрент."), ct);
        }
    }

    [RelayCommand(CanExecute = nameof(CanPause))]
    private async Task PauseAsync(CancellationToken ct)
    {
        try
        {
            await _torrentsModule.PauseAsync(Id, ct);
            _item = _item with { Status = TorrentDownloadStatus.Paused };
            RefreshIntentCommands();
        }
        catch (Exception ex)
        {
            await _dialogs.ShowTextAsync("Ошибка паузы", UserErrorMapper.ToMessage(ex, "Не удалось поставить торрент на паузу."), ct);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private Task OpenFolderAsync()
        => _folderLauncher.OpenAsync(SavePath);

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private Task RemoveAsync()
        => _removeAsync(this, false);

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private Task RemoveWithDataAsync()
        => _dialogs.ShowTextAsync("Удаление с диска", "Удаление файлов с диска пока недоступно.");

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void Retry() => _torrentsModule.Retry(Id);

    public void ApplyDownload(TorrentListItem item)
    {
        if (_item == item) return;
        _item = item;
        RefreshIntentCommands();
    }

    private void RefreshIntentCommands()
    {
        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ToggleFavorite()
    {
        IsFavorite = !IsFavorite;
    }

    [RelayCommand]
    private Task OpenSettingsAsync()
        => _dialogs.ShowTextAsync("Настройки торрента", "Настройки для выбранного торрента пока недоступны.");

    [RelayCommand]
    private Task ShowDetailsStubAsync()
        => _dialogs.ShowTextAsync("Подробности торрента", "Расширенная статистика будет подключена позже.");

    public void Dispose()
    {
        if (_isDisposed) return;
        _isDisposed = true;

        GC.SuppressFinalize(this);
    }

    public void UpdateRuntime(TorrentRuntimeStatus status)
    {
        if (status.TorrentId != Id)
            return;

        var previousLifecycleState = State.State;

        if (State != status)
            State = status;

        if (Progress != status.Progress)
            Progress = status.Progress;

        IsCompleted = Progress >= 100;
        EtaText = status.DownloadSpeed > 0 && RemainingBytes > 0
            ? $"≈ {Math.Ceiling((double)RemainingBytes / status.DownloadSpeed / 60):N0} мин" : "—";

        var formattedDownloadSpeed = SizeFormatter.FormatSpeed(status.DownloadSpeed);
        if (!string.Equals(DownloadSpeed, formattedDownloadSpeed, StringComparison.Ordinal))
            DownloadSpeed = formattedDownloadSpeed;

        var formattedUploadSpeed = SizeFormatter.FormatSpeed(status.UploadSpeed);
        if (!string.Equals(UploadSpeed, formattedUploadSpeed, StringComparison.Ordinal))
            UploadSpeed = formattedUploadSpeed;

        var stateText = BuildStateText(status);
        if (!string.Equals(StateText, stateText, StringComparison.Ordinal))
            StateText = stateText;

        if (previousLifecycleState != status.State)
        {
            StartCommand.NotifyCanExecuteChanged();
            PauseCommand.NotifyCanExecuteChanged();
            RetryCommand.NotifyCanExecuteChanged();
        }
    }
}
