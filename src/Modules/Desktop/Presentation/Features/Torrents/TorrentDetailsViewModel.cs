using CommunityToolkit.Mvvm.ComponentModel;
using NiTorrent.Domain.Torrents;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Presentation.Features.Torrents.Tree;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Presentation.Features.Torrents;

public sealed partial class TorrentDetailsViewModel(ITorrentWorkspace workspace, ITorrentObservations observations,
    IUiDispatcher ui) : ObservableObject
{
    [ObservableProperty] public partial TorrentItemViewModel? Item { get; set; }
    public TorrentWorkspaceSnapshot? Snapshot { get; private set; }
    public TorrentTreeModel? Tree { get; private set; }
    public TreeItemCollection Roots { get; } = [];
    public bool Dirty { get; set; }
    public event Action? Edited;
    private int _generation;
    private int _revision;
    private IDisposable? _lease;

    public void Start()
    {
        Stop();
        if (Item is not { } item) return;
        int generation = _generation;
        _lease = observations.Observe(new(TorrentObservationKind.Torrent, item.Id), (snapshot, token) =>
            ui.EnqueueAsync(() =>
            {
                if (_generation != generation || snapshot.Connection != TorrentConnectionState.Connected ||
                    !snapshot.Statuses.TryGetValue(item.Id, out var status)) return;
                item.UpdateRuntime(status);
                item.History.Add(SpeedHistory.Now, status.DownloadSpeed, status.UploadSpeed);
            }, token));
    }

    public void Stop()
    {
        _generation++;
        _lease?.Dispose();
        _lease = null;
    }

    public async Task RefreshAsync(CancellationToken token)
    {
        if (Item is not { } item) return;
        int revision = _revision;
        var snapshot = await workspace.GetAsync(item.Id, token);
        token.ThrowIfCancellationRequested();
        if (_revision != revision || snapshot.TorrentId != item.Id || Item != item) return;
        Snapshot = snapshot;
        if (Tree is null && snapshot.Files.Count > 0) ResetTree();
        if (Tree is not null)
        {
            Tree.FileProgress = snapshot.Files.ToDictionary(x => x.FullPath, x => x.CompletedBytes);
            foreach (var node in Roots) node.RefreshProgress();
        }
    }

    public void ResetTree()
    {
        if (Tree is not null) Tree.SelectionChanged -= OnEdit;
        Roots.Clear();
        if (Snapshot is null) return;
        Tree = new(Snapshot.Files.Select(f => new TorrentFileEntry(f.FullPath, f.SizeByte, true) { Priority = f.Priority }));
        Tree.FileProgress = Snapshot.Files.ToDictionary(f => f.FullPath, f => f.CompletedBytes);
        foreach (var node in TorrentTreeItemViewModel.CreateRootItems(Tree)) Roots.Add(node);
        Tree.SelectionChanged += OnEdit;
    }

    private void OnEdit(object? sender, EventArgs e)
    {
        Dirty = true;
        Edited?.Invoke();
    }

    public async Task SaveAsync(TorrentLimits? limits, CancellationToken token)
    {
        if (Item is null || Snapshot is null) throw new InvalidOperationException("Нет данных раздачи.");
        if (limits is { } value)
        {
            if (!Snapshot.CanEditLimits) throw new InvalidOperationException("Лимиты недоступны.");
            if (value.MaxConnections == 1) throw new ArgumentException("Укажите 0 или не менее двух подключений.");
            await workspace.SetLimitsAsync(Item.Id, value, token);
            Snapshot = Snapshot with { Limits = value };
        }
        else
        {
            if (!Snapshot.CanEditPriorities || Tree is null) throw new InvalidOperationException("Изменение приоритетов недоступно.");
            if (Tree.Root.SelectedFileCount == 0) throw new ArgumentException("Выберите хотя бы один файл.");
            var priorities = Tree.GetFiles().ToDictionary(f => f.FullPath, f => f.Priority);
            await workspace.SetFilePrioritiesAsync(Item.Id, priorities, token);
            Snapshot = Snapshot with { Files = Snapshot.Files.Select(f => f with { Priority = priorities[f.FullPath] }).ToArray() };
        }
        // Ignore an older periodic read that completes after the edit was committed.
        _revision++;
        Dirty = false;
    }
}
