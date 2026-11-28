using CommunityToolkit.Mvvm.ComponentModel;

using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Presentation.Features.Torrents;

public sealed class TorrentPeerItemViewModel : ObservableObject
{
    public string Key { get; } = "";

    public TorrentPeerItemViewModel() { }
    public TorrentPeerItemViewModel(TorrentPeerSnapshot snapshot)
    {
        Key = snapshot.Key;
        Update(snapshot);
    }

    public void Update(TorrentPeerSnapshot snapshot)
    {
        Endpoint = snapshot.Endpoint;
        Client = string.IsNullOrWhiteSpace(snapshot.Client) ? "—" : snapshot.Client;
        Progress = snapshot.ProgressPercent is { } progress ? $"{progress:F1}%" : "—";
        DownloadSpeed = snapshot.DownloadSpeed is { } download ? SizeFormatter.FormatSpeed(download) : "—";
        UploadSpeed = snapshot.UploadSpeed is { } upload ? SizeFormatter.FormatSpeed(upload) : "—";
        var flags = new List<string>();
        if (snapshot.IsSeeder == true) flags.Add("Сид");
        if (snapshot.IsInterested == true) flags.Add("Запрашивает данные");
        if (snapshot.IsChoking == true) flags.Add("Ограничивает передачу нам");
        Flags = flags.Count == 0 ? "—" : string.Join(", ", flags);
    }

    private string _endpoint = string.Empty;
    private string _client = "Unknown";
    private string _progress = "—";
    private string _downloadSpeed = "0 B/s";
    private string _uploadSpeed = "0 B/s";
    private string _ratio = "—";
    private string _flags = "—";

    public string Endpoint
    {
        get => _endpoint;
        private set => SetProperty(ref _endpoint, value);
    }

    public string Client
    {
        get => _client;
        private set => SetProperty(ref _client, value);
    }

    public string Progress
    {
        get => _progress;
        private set => SetProperty(ref _progress, value);
    }

    public string DownloadSpeed
    {
        get => _downloadSpeed;
        private set => SetProperty(ref _downloadSpeed, value);
    }

    public string UploadSpeed
    {
        get => _uploadSpeed;
        private set => SetProperty(ref _uploadSpeed, value);
    }

    public string Ratio
    {
        get => _ratio;
        private set => SetProperty(ref _ratio, value);
    }

    public string Flags
    {
        get => _flags;
        private set => SetProperty(ref _flags, value);
    }

}
