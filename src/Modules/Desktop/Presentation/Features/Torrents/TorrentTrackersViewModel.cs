using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NiTorrent.Presentation.Abstractions;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Presentation.Features.Torrents;

/// <summary>Owns tracker observation only while its selected torrent tab and desktop are visible.</summary>
public partial class TorrentTrackersViewModel(ITorrentObservations observations, IUiDispatcher ui,
    DesktopObservationLifetime visibility) : ObservableObject
{
    private IDisposable? _lease;
    private Guid? _torrentId;
    private bool _tabVisible;
    private bool _active;
    private int _generation;
    public ObservableCollection<TorrentTrackerItemViewModel> Trackers { get; } = [];

    [ObservableProperty]
    public partial string Message { get; set; } = "Выберите торрент";
    [ObservableProperty]
    public partial bool IsBusy { get; set; }
    [ObservableProperty]
    public partial TorrentTrackerItemViewModel? SelectedTracker { get; set; }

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
            Trackers.Clear();
            SelectedTracker = null;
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
        IsBusy = true;
        Message = "Получаем сведения о трекерах…";
        var generation = ++_generation;
        _lease = observations.Observe(new(TorrentObservationKind.Trackers, id), (snapshot, ct) =>
            ui.EnqueueAsync(() =>
            {
                if (generation != _generation || !_active || !_tabVisible || !visibility.IsVisible || _torrentId != id) return;
                if (snapshot.Trackers is { } trackers && trackers.TorrentId != id) return;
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
    private void Apply(TorrentObservationSnapshot snapshot)
    {
        IsBusy = snapshot.Connection == TorrentConnectionState.Waiting;
        if (snapshot.Trackers is { } trackers && snapshot.Connection == TorrentConnectionState.Connected)
        {
            var keys = trackers.Items.Select(t => t.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var row in Trackers.Where(t => !keys.Contains(t.Key)).ToArray())
            {
                Trackers.Remove(row);
                if (ReferenceEquals(row, SelectedTracker)) SelectedTracker = null;
            }
            var existing = Trackers.ToDictionary(t => t.Key, StringComparer.Ordinal);
            foreach (var tracker in trackers.Items)
            {
                if (existing.TryGetValue(tracker.Key, out var row)) row.Update(tracker);
                else
                {
                    var added = new TorrentTrackerItemViewModel(tracker);
                    Trackers.Add(added);
                    existing.Add(tracker.Key, added);
                }
            }
        }
        Message = snapshot.Connection switch
        {
            TorrentConnectionState.Waiting => snapshot.Message ?? "Получаем сведения о трекерах…",
            TorrentConnectionState.Disconnected => (snapshot.Message ?? "Не удалось обновить сведения о трекерах")
                + (Trackers.Count > 0 ? ". Показаны последние полученные данные." : ""),
            TorrentConnectionState.Unsupported => snapshot.Message ?? "Сведения о трекерах недоступны для выбранного движка",
            _ => snapshot.Message ?? (Trackers.Count == 0 ? "Трекеры не указаны" : $"Трекеров: {Trackers.Count}")
        };
    }
}
