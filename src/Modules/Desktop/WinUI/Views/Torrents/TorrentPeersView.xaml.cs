using NiTorrent.Presentation.Features.Torrents;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentPeersView : UserControl
{
    public TorrentPeersViewModel ViewModel { get; } = DesktopServices.GetService<TorrentPeersViewModel>();

    public TorrentPeersView()
    {
        InitializeComponent();
        Loaded += (_, _) => ViewModel.Activate();
        Unloaded += (_, _) => ViewModel.Deactivate();
    }

    public void SetTarget(Guid? torrentId, bool observing) => ViewModel.SetTarget(torrentId, observing);
}
