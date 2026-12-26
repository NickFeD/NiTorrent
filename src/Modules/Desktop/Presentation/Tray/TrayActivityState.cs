using NiTorrent.Application.Torrents.Enum;
using NiTorrent.Domain.Torrents;
using NiTorrent.Torrents.Contracts;

namespace NiTorrent.Presentation.Tray;

public sealed record TrayActivityRow(string Name, double Progress, string Detail);

public sealed record TrayActivitySnapshot(IReadOnlyList<TrayActivityRow> Downloads, string? RecentlyCompleted,
    bool CanChangeAll, bool ResumeAll, string? Message);

public sealed class TrayActivityState
{
    private readonly HashSet<Guid> _incomplete = [];
    private Guid? _lastCompleted;

    public TrayActivitySnapshot Update(IReadOnlyList<TorrentListItem> items, TorrentObservationSnapshot runtime)
    {
        var current = items.Where(item => item.Status != TorrentDownloadStatus.Deleted).ToDictionary(item => item.Id);
        _incomplete.RemoveWhere(id => !current.ContainsKey(id));
        if (_lastCompleted is { } recent && !current.ContainsKey(recent)) _lastCompleted = null;

        var rows = new List<TrayActivityRow>();
        if (runtime.Connection == TorrentConnectionState.Connected)
        {
            foreach (var item in current.Values)
            {
                if (!runtime.Statuses.TryGetValue(item.Id, out var state) || !double.IsFinite(state.Progress)) continue;
                if (state.State is TorrentLifecycleState.Unknown or TorrentLifecycleState.Preparing or
                    TorrentLifecycleState.Deleting or TorrentLifecycleState.Removed or TorrentLifecycleState.Error) continue;
                if (state.Progress >= 100 || state.State == TorrentLifecycleState.Seeding)
                {
                    if (_incomplete.Remove(item.Id)) _lastCompleted = item.Id;
                    continue;
                }

                _incomplete.Add(item.Id);
                var progress = Math.Clamp(state.Progress, 0, 100);
                var detail = state.State switch
                {
                    TorrentLifecycleState.Paused or TorrentLifecycleState.Stopped => "Пауза",
                    TorrentLifecycleState.Checking => "Проверка",
                    TorrentLifecycleState.FetchingMetadata => "Метаданные",
                    _ => SizeFormatter.FormatSpeed(state.DownloadSpeed)
                };
                rows.Add(new(item.Name, progress, $"{progress:0} %  ·  {detail}"));
            }
        }

        var completed = _lastCompleted is { } id && current.TryGetValue(id, out var torrent)
            ? $"{torrent.Name}  ·  {SizeFormatter.FormatBytes(torrent.Size)}" : null;
        return new(rows, completed, current.Count != 0 && runtime.Connection == TorrentConnectionState.Connected,
            current.Values.All(item => item.Status != TorrentDownloadStatus.Running), runtime.Connection switch
            {
                TorrentConnectionState.Connected => null,
                TorrentConnectionState.Disconnected => "Связь с движком потеряна",
                _ => "Ожидание движка…"
            });
    }
}
