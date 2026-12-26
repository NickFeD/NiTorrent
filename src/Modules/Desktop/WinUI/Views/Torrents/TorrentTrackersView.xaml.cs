using NiTorrent.Presentation.Features.Torrents;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentTrackersView : UserControl
{
    public TorrentTrackersViewModel ViewModel { get; } = DesktopServices.GetService<TorrentTrackersViewModel>();

    public TorrentTrackersView()
    {
        InitializeComponent();
        _table = new(TableHead, Rows, ViewModel.Trackers, ordered =>
        {
            if (ordered is null) Rows.ItemsSource = ViewModel.Trackers;
            else Rows.ItemsSource = ordered;
        }, new(0,
            new("URL трекера", 260, 160, x => x.Uri),
            new("Группа", 102, 70, x => x.Data?.Tier),
            new("Состояние", 180, 100, x => x.Status),
            new("Последний запрос", 164, 100, x => x.Data?.LastAnnounceAgo),
            new("Следующий запрос", 174, 100, x => x.Data?.NextAnnounceIn)));
        ViewModel.RowsUpdated += _table.RefreshOrder;
        Loaded += (_, _) => ViewModel.Activate();
        Unloaded += (_, _) => ViewModel.Deactivate();
    }

    private readonly TablePresenter<TorrentTrackerItemViewModel> _table;
    private void RowLoaded(object sender, RoutedEventArgs args) => _table.Attach((Grid)sender);
    private void RowUnloaded(object sender, RoutedEventArgs args) => _table.Detach((Grid)sender);

    public void SetTarget(Guid? torrentId, bool observing) => ViewModel.SetTarget(torrentId, observing);
}
