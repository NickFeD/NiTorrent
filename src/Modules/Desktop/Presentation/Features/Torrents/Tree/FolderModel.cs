using CommunityToolkit.Mvvm.ComponentModel;

namespace NiTorrent.Presentation.Features.Torrents.Tree;

using NiTorrent.Domain.Torrents;

public sealed partial class FolderModel : ObservableObject
{
    public string Name { get; }
    public FolderModel? Parent { get; internal set; }
    public Dictionary<string, FolderModel> Folders { get; } = new();
    public Dictionary<string, FileNode> Files { get; } = new();
    public long TotalSize { get; internal set; }
    public long SelectedSize { get; internal set; }
    public int TotalFileCount { get; internal set; }
    public int SelectedFileCount { get; internal set; }
    public TorrentFilePriority? Priority { get; internal set; }

    /// <summary>
    /// Tri-state selection of the whole subtree:
    /// - true  : all files in this folder (including children) are selected
    /// - false : no files are selected
    /// - null  : mixed selection (indeterminate)
    /// </summary>
    [ObservableProperty]
    public partial bool? CheckState { get; set; } = true;
    public bool IsSorted { get; set; } = false;

    public FolderModel(string name)
    {
        Name = name;
    }

    public bool HasChildren => Folders.Count > 0 || Files.Count > 0;
    public override string ToString() => Name;
}


