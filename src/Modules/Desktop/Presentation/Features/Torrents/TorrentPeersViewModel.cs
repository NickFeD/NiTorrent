using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Presentation.Features.Torrents;

/// <summary>Owns the selected torrent's peer lease only while its tab and desktop are visible.</summary>
public partial class TorrentPeersViewModel(IEngineFeatures features, IUiDispatcher ui,
    DesktopObservationLifetime visibility) : ObservableObject
{
    public event Action? RowsUpdated;
    private IDisposable? _lease;
    private Guid? _torrentId;
    private bool _tabVisible;
    private bool _active;
    private int _generation;
    public ObservableCollection<TorrentPeerItemViewModel> Peers { get; } = [];

    [ObservableProperty]
    public partial string Message { get; set; } = "Выберите торрент";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial TorrentPeerItemViewModel? SelectedPeer { get; set; }

    public void Activate()
    {
        if (_active) return;
        _active = true;
        visibility.VisibilityChanged += OnVisibilityChanged;
        UpdateSubscription();
    }

    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        visibility.VisibilityChanged -= OnVisibilityChanged;
        Release();
    }

    public void SetTarget(Guid? torrentId, bool tabVisible)
    {
        if (_torrentId == torrentId && _tabVisible == tabVisible) return;
        Release();
        if (_torrentId != torrentId)
        {
            Peers.Clear();
            RowsUpdated?.Invoke();
            SelectedPeer = null;
        }
        _torrentId = torrentId;
        _tabVisible = tabVisible;
        UpdateSubscription();
    }

    private void OnVisibilityChanged(bool _) => UpdateSubscription();

    private void UpdateSubscription()
    {
        if (!_active || !_tabVisible || !visibility.IsVisible || _torrentId is not { } id)
        {
            Release();
            return;
        }
        if (_lease is not null) return;
        if (features.Peers is not { } feature)
        {
            IsBusy = false;
            Message = "Эти данные пока не поддерживаются выбранным адаптером движка.";
            return;
        }
        IsBusy = true;
        Message = "Получаем сведения о пирах…";
        var generation = ++_generation;
        _lease = feature.Observe(id, (snapshot, ct) =>
            ui.EnqueueAsync(() =>
            {
                if (generation != _generation || !_active || !_tabVisible || !visibility.IsVisible || _torrentId != id) return;
                if (snapshot.TorrentId != id) return;
                Apply(snapshot);
            }, ct));
    }

    private void Release()
    {
        ++_generation;
        _lease?.Dispose();
        _lease = null;
        IsBusy = false;
    }

    private void Apply(TorrentPeersSnapshot snapshot)
    {
        IsBusy = snapshot.Connection == TorrentConnectionState.Waiting;
        if (snapshot.Connection == TorrentConnectionState.Connected)
        {
            var keys = snapshot.Items.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var row in Peers.Where(p => !keys.Contains(p.Key)).ToArray())
            {
                Peers.Remove(row);
                if (ReferenceEquals(row, SelectedPeer)) SelectedPeer = null;
            }
            var existing = Peers.ToDictionary(p => p.Key, StringComparer.Ordinal);
            foreach (var peer in snapshot.Items)
            {
                if (existing.TryGetValue(peer.Key, out var row)) row.Update(peer);
                else
                {
                    var added = new TorrentPeerItemViewModel(peer);
                    Peers.Add(added);
                    existing.Add(peer.Key, added);
                }
            }
        }
        RowsUpdated?.Invoke();
        Message = snapshot.Connection switch
        {
            TorrentConnectionState.Waiting => snapshot.Message ?? "Получаем сведения о пирах…",
            TorrentConnectionState.Disconnected => (snapshot.Message ?? "Не удалось обновить сведения о пирах")
                + (Peers.Count > 0 ? ". Показаны последние полученные данные." : ""),
            TorrentConnectionState.Unsupported => snapshot.Message ?? "Сведения о пирах недоступны для выбранного движка",
            _ => snapshot.Message ?? (Peers.Count == 0 ? "Нет подключённых пиров" : $"Подключено пиров: {Peers.Count}")
        };
    }
}
