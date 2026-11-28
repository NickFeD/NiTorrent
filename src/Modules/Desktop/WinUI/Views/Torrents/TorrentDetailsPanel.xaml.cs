using NiTorrent.Presentation.Features.Torrents;
using NiTorrent.Presentation.Features.Torrents.Tree;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentDetailsPanel : UserControl
{
    private int _filesRequest;
    public static readonly DependencyProperty TorrentProperty =
        DependencyProperty.Register(
            nameof(Torrent),
            typeof(TorrentItemViewModel),
            typeof(TorrentDetailsPanel),
            new PropertyMetadata(null, OnTorrentChanged));

    public TorrentItemViewModel? Torrent
    {
        get => (TorrentItemViewModel?)GetValue(TorrentProperty);
        set => SetValue(TorrentProperty, value);
    }

    public TorrentDetailsPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            PeersView.SetTarget(Torrent?.Id, false);
            TrackersView.SetTarget(Torrent?.Id, false);
        };
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => UpdateObservationTargets());
        UpdateState();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DetailsSelectorBar.SelectedItem is null && DetailsSelectorBar.Items.Count > 0)
            DetailsSelectorBar.SelectedItem = DetailsSelectorBar.Items[0];

        UpdateSelectedTab();
    }

    private static void OnTorrentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is TorrentDetailsPanel panel)
        {
            panel.Bindings.Update();
            panel.UpdateState();
            panel.UpdateObservationTargets();
            panel.UpdateFiles();
        }
    }

    private void UpdateState()
    {
        var hasTorrent = Torrent is not null;
        EmptyState.Visibility = hasTorrent ? Visibility.Collapsed : Visibility.Visible;
        DetailsContent.Visibility = hasTorrent ? Visibility.Visible : Visibility.Collapsed;
    }

    private void DetailsSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        UpdateSelectedTab();
    }

    private void UpdateSelectedTab()
    {
        var selectedIndex = DetailsSelectorBar.Items.IndexOf(DetailsSelectorBar.SelectedItem);

        OverviewPane.Visibility = selectedIndex <= 0 ? Visibility.Visible : Visibility.Collapsed;
        FilesPane.Visibility = selectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        PeersPane.Visibility = selectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        TrackersPane.Visibility = selectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed;
        UpdateObservationTargets();
        UpdateFiles();
    }

    private async void UpdateFiles()
    {
        int request = ++_filesRequest;
        FilesTree.ItemsSource = null;
        FilesStatus.Text = "";
        var torrent = Torrent;
        if (torrent is null || FilesPane.Visibility != Visibility.Visible) return;
        FilesStatus.Text = "Загрузка файлов…";
        try
        {
            var files = await torrent.GetSelectedFilesAsync();
            if (request != _filesRequest) return;
            var tree = new TorrentTreeModel(files);
            var roots = new TreeItemCollection();
            foreach (var root in TorrentTreeItemViewModel.CreateRootItems(tree))
                roots.Add(root);
            FilesTree.ItemsSource = roots;
            FilesStatus.Text = files.Count == 0 ? "Нет файлов, выбранных для загрузки." : "";
        }
        catch (Exception)
        {
            if (request == _filesRequest) FilesStatus.Text = "Не удалось загрузить список файлов.";
        }
    }

    private void UpdateObservationTargets()
    {
        var visible = IsLoaded && Visibility == Visibility.Visible;
        var index = DetailsSelectorBar.Items.IndexOf(DetailsSelectorBar.SelectedItem);
        // Release the inactive tab before acquiring the next lease.
        if (!visible || index != 2) PeersView.SetTarget(Torrent?.Id, false);
        if (!visible || index != 3) TrackersView.SetTarget(Torrent?.Id, false);
        if (visible && index == 2) PeersView.SetTarget(Torrent?.Id, true);
        if (visible && index == 3) TrackersView.SetTarget(Torrent?.Id, true);
    }
}
