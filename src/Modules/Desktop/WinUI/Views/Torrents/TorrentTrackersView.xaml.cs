using NiTorrent.Presentation.Features.Torrents;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentTrackersView : UserControl
{
    public TorrentTrackersViewModel ViewModel { get; } = DesktopServices.GetService<TorrentTrackersViewModel>();

    public TorrentTrackersView()
    {
        InitializeComponent();
        Loaded += (_, _) => ViewModel.Activate();
        Unloaded += (_, _) => ViewModel.Deactivate();
    }

    public void SetTarget(Guid? torrentId, bool observing) => ViewModel.SetTarget(torrentId, observing);
}
