using NiTorrent.Presentation.Features.Torrents;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentPeersView : UserControl
{
    public TorrentPeersViewModel ViewModel { get; } = DesktopServices.GetService<TorrentPeersViewModel>();

    public TorrentPeersView()
    {
        InitializeComponent();
        _table = new(TableHead, Rows, ViewModel.Peers, ordered =>
        {
            if (ordered is null) Rows.ItemsSource = ViewModel.Peers;
            else Rows.ItemsSource = ordered;
        }, new(0,
            new("Адрес", 210, 138, x => x.Endpoint),
            new("Клиент", 170, 100, x => x.Client),
            new("Тип", 78, 60, x => x.PeerType),
            new("Прогресс", 108, 80, x => x.Data?.ProgressPercent),
            new("↓ Загрузка", 114, 84, x => x.Data?.DownloadSpeed),
            new("↑ Отдача", 108, 80, x => x.Data?.UploadSpeed),
            new("Протокол", 114, 84, x => x.Protocol),
            new("Направление", 134, 90, x => x.Direction)));
        ViewModel.RowsUpdated += _table.RefreshOrder;
        Loaded += (_, _) => ViewModel.Activate();
        Unloaded += (_, _) => ViewModel.Deactivate();
    }

    private readonly TablePresenter<TorrentPeerItemViewModel> _table;
    private void RowLoaded(object sender, RoutedEventArgs args) => _table.Attach((Grid)sender);
    private void RowUnloaded(object sender, RoutedEventArgs args) => _table.Detach((Grid)sender);

    public void SetTarget(Guid? torrentId, bool observing) => ViewModel.SetTarget(torrentId, observing);
}
