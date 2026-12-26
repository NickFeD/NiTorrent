using CommunityToolkit.Mvvm.ComponentModel;

using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Presentation.Features.Torrents;

public sealed class TorrentTrackerItemViewModel : ObservableObject
{
    public string Key { get; } = "";
    public string TierText { get; private set; } = "";
    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public TorrentTrackerItemViewModel() { }
    public TorrentTrackerItemViewModel(TorrentTrackerSnapshot snapshot)
    {
        Key = snapshot.Key;
        Update(snapshot);
    }

    public TorrentTrackerSnapshot? Data { get; private set; }

    public void Update(TorrentTrackerSnapshot snapshot)
    {
        Data = snapshot;
        Uri = snapshot.Uri;
        HasFailure = !string.IsNullOrWhiteSpace(snapshot.Failure) ||
            snapshot.Status is TorrentTrackerStatus.Offline or TorrentTrackerStatus.InvalidResponse;
        TierText = $"Группа {snapshot.Tier}";
        OnPropertyChanged(nameof(TierText));
        Status = snapshot.Status switch
        {
            TorrentTrackerStatus.Connecting => "Обращение…",
            TorrentTrackerStatus.Working => "Работает",
            TorrentTrackerStatus.Offline => "Недоступен",
            TorrentTrackerStatus.InvalidResponse => "Некорректный ответ",
            _ => snapshot.LastAnnounceAgo is null ? "Ещё не обращались" : "Состояние неизвестно"
        };
        LastAnnounce = snapshot.LastAnnounceAgo is { } last ? $"{FormatDuration(last)} назад" : "—";
        NextAnnounce = snapshot.NextAnnounceIn is { } next
            ? next <= TimeSpan.Zero ? "Ожидается" : $"через {FormatDuration(next)}" : "—";
        Message = !string.IsNullOrWhiteSpace(snapshot.Failure) ? snapshot.Failure
            : !string.IsNullOrWhiteSpace(snapshot.Warning) ? snapshot.Warning : "";
    }

    private bool _hasFailure;
    public bool HasFailure { get => _hasFailure; private set => SetProperty(ref _hasFailure, value); }
    private string _uri = string.Empty;
    private string _status = "Unknown";
    private string _lastAnnounce = "—";
    private string _nextAnnounce = "—";
    private string _message = "";

    public string Uri
    {
        get => _uri;
        private set => SetProperty(ref _uri, value);
    }

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public string LastAnnounce
    {
        get => _lastAnnounce;
        private set => SetProperty(ref _lastAnnounce, value);
    }

    public string NextAnnounce
    {
        get => _nextAnnounce;
        private set => SetProperty(ref _nextAnnounce, value);
    }

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(HasMessage));
        }
    }

    private static string FormatDuration(TimeSpan? value)
    {
        if (!value.HasValue)
            return "—";

        if (value.Value.TotalHours >= 1)
            return $"{(int)value.Value.TotalHours} ч {value.Value.Minutes} мин";

        if (value.Value.TotalMinutes >= 1)
            return $"{(int)value.Value.TotalMinutes} мин {value.Value.Seconds} с";

        return $"{Math.Max(0, value.Value.Seconds)} с";
    }
}
