namespace NiTorrent.Domain.Torrents;

public sealed class TorrentFileEntry(
    string FullPath,
    long SizeByte,
    bool IsSelected
)
{
    public string FullPath { get; set; } = FullPath;
    public long SizeByte { get; set; } = SizeByte;
    public TorrentFilePriority Priority { get; set; } = IsSelected
        ? TorrentFilePriority.Normal : TorrentFilePriority.DoNotDownload;
    public bool IsSelected
    {
        get => Priority != TorrentFilePriority.DoNotDownload;
        set => Priority = value
            ? (IsSelected ? Priority : TorrentFilePriority.Normal)
            : TorrentFilePriority.DoNotDownload;
    }
};
