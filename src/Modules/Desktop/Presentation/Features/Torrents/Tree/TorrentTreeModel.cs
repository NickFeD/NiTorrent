using NiTorrent.Domain.Torrents;

namespace NiTorrent.Presentation.Features.Torrents.Tree;

public class TorrentTreeModel
{
    public FolderModel Root { get; }
    internal IReadOnlyDictionary<string, long?>? FileProgress { get; set; }
    public event EventHandler? SelectionChanged;

    public TorrentTreeModel(IEnumerable<TorrentFileEntry> files)
    {
        Root = BuildModel(files);
        UpdateSelectionFromChildren();
    }

    public void SortIfNeeded(FolderModel folder)
    {
        if (folder.IsSorted)
            return;

        folder.IsSorted = true;

        // сортируем папки
        var sortedFolders = folder.Folders
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p.Key, p => p.Value);

        folder.Folders.Clear();
        foreach (var kv in sortedFolders)
            folder.Folders[kv.Key] = kv.Value;

        // сортируем файлы
        var sortedFiles = folder.Files
            .OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p.Key, p => p.Value);

        folder.Files.Clear();
        foreach (var kv in sortedFiles)
            folder.Files[kv.Key] = kv.Value;
    }
    public void SetFolderSelection(FolderModel folder, bool isSelected)
    {
        SetFolderPriority(folder, isSelected ? TorrentFilePriority.Normal : TorrentFilePriority.DoNotDownload);
    }

    public void SetFolderPriority(FolderModel folder, TorrentFilePriority priority)
    {
        foreach (var file in folder.Files.Values)
            file.Priority = priority;
        foreach (var child in folder.Folders.Values)
            SetFolderPriority(child, priority);
        RecalculateTotals(folder);
        folder.CheckState = ComputeFolderCheckState(folder);
    }

    /// <summary>
    /// Recomputes tri-state CheckState for every folder based on current file selections.
    /// Uses a bottom-up traversal so parents see already updated children.
    /// </summary>
    public void UpdateSelectionFromChildren()
    {
        var stack1 = new Stack<FolderModel>();
        var stack2 = new Stack<FolderModel>();

        stack1.Push(Root);
        while (stack1.Count > 0)
        {
            var current = stack1.Pop();
            stack2.Push(current);

            foreach (var sub in current.Folders.Values)
                stack1.Push(sub);
        }

        while (stack2.Count > 0)
        {
            var folder = stack2.Pop();
            RecalculateTotals(folder);
            folder.CheckState = ComputeFolderCheckState(folder);
        }
    }

    /// <summary>
    /// Updates CheckState for the given folder and all its parents.
    /// Call this after toggling a single file or after changing a subtree.
    /// </summary>
    public void UpdateSelectionUpwards(FolderModel? start)
    {
        var current = start;
        while (current != null)
        {
            RecalculateTotals(current);
            current.CheckState = ComputeFolderCheckState(current);
            current = current.Parent;
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void RecalculateTotals(FolderModel folder)
    {
        long totalSize = 0, selectedSize = 0;
        int totalCount = 0, selectedCount = 0;
        foreach (var file in folder.Files.Values)
        {
            totalSize += file.Size;
            totalCount++;
            if (file.IsSelected)
            {
                selectedSize += file.Size;
                selectedCount++;
            }
        }
        foreach (var child in folder.Folders.Values)
        {
            totalSize += child.TotalSize;
            selectedSize += child.SelectedSize;
            totalCount += child.TotalFileCount;
            selectedCount += child.SelectedFileCount;
        }
        folder.TotalSize = totalSize;
        folder.SelectedSize = selectedSize;
        folder.TotalFileCount = totalCount;
        folder.SelectedFileCount = selectedCount;
        var priorities = folder.Files.Values.Select(file => (TorrentFilePriority?)file.Priority)
            .Concat(folder.Folders.Values.Select(child => child.Priority))
            .Distinct().Take(2).ToArray();
        folder.Priority = priorities.Length == 1 ? priorities[0] : null;
    }
    public List<TorrentFileEntry> GetFiles()
    {
        var result = new List<TorrentFileEntry>();
        var stack = new Stack<FolderModel>();
        stack.Push(Root);

        while (stack.Count > 0)
        {
            var folder = stack.Pop();

            foreach (var f in folder.Files.Values)
            {
                result.Add(new TorrentFileEntry(f.FullPath, f.Size, f.IsSelected) { Priority = f.Priority });
            }


            foreach (var sub in folder.Folders.Values)
                stack.Push(sub);
        }

        return result;
    }
    private FolderModel BuildModel(IEnumerable<TorrentFileEntry> files)
    {
        var root = new FolderModel("<root>");

        foreach (var file in files)
        {
            // Torrent paths часто используют '/', даже на Windows.
            var parts = file.FullPath.Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries);
            FolderModel current = root;

            for (int i = 0; i < parts.Length; i++)
            {
                string name = parts[i];
                bool isFile = i == parts.Length - 1;

                if (isFile)
                {
                    if (!current.Files.ContainsKey(name))
                    {
                        current.Files[name] = new FileNode(name, file.FullPath, file.SizeByte, file.IsSelected)
                        {
                            Parent = current,
                            Priority = file.Priority
                        };
                    }
                }
                else
                {
                    if (!current.Folders.TryGetValue(name, out var folder))
                    {
                        folder = new FolderModel(name);
                        folder.Parent = current;
                        current.Folders[name] = folder;
                    }

                    current = folder;
                }
            }
        }

        return root;
    }

    private static bool? ComputeFolderCheckState(FolderModel folder)
    {
        bool anySelected = false;
        bool anyUnselected = false;

        foreach (var f in folder.Files.Values)
        {
            if (f.IsSelected) anySelected = true;
            else anyUnselected = true;
        }

        foreach (var sub in folder.Folders.Values)
        {
            // null (indeterminate) => и selected, и unselected
            if (sub.CheckState is null)
            {
                anySelected = true;
                anyUnselected = true;
            }
            else if (sub.CheckState == true)
            {
                anySelected = true;
            }
            else
            {
                anyUnselected = true;
            }
        }

        if (!anySelected && !anyUnselected)
            return false;

        if (anySelected && anyUnselected)
            return null;

        return anySelected;
    }
}
