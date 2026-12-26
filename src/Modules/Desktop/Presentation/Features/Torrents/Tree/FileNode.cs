namespace NiTorrent.Presentation.Features.Torrents.Tree;

using NiTorrent.Domain.Torrents;

public class FileNode(string name, string fullPath, long size, bool isSelected)
{
    public string Name { get; } = name;
    public string FullPath { get; } = fullPath;
    public TorrentFilePriority Priority { get; set; } = isSelected
        ? TorrentFilePriority.Normal : TorrentFilePriority.DoNotDownload;
    public bool IsSelected
    {
        get => Priority != TorrentFilePriority.DoNotDownload;
        set => Priority = value
            ? (IsSelected ? Priority : TorrentFilePriority.Normal)
            : TorrentFilePriority.DoNotDownload;
    }
    public long Size { get; set; } = size;
    public FolderModel? Parent { get; internal set; }

    public override string ToString()
        => Name;
}
