using NiTorrent.Presentation.Features.Torrents.Tree;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentFileTree : UserControl
{
    public static readonly DependencyProperty SelectionVisibilityProperty = DependencyProperty.Register(
        nameof(SelectionVisibility), typeof(Visibility), typeof(TorrentFileTree), new PropertyMetadata(Visibility.Visible));

    public Visibility SelectionVisibility
    {
        get => (Visibility)GetValue(SelectionVisibilityProperty);
        set => SetValue(SelectionVisibilityProperty, value);
    }

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(TreeItemCollection), typeof(TorrentFileTree), new PropertyMetadata(null));

    public TreeItemCollection? ItemsSource
    {
        get => (TreeItemCollection?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public TorrentFileTree() => InitializeComponent();

    private async void OnExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        if (args.Item is TorrentTreeItemViewModel node)
            await node.EnsureChildrenLoadedAsync();
    }

    private void OnFileSelectionClick(object sender, RoutedEventArgs e)
    {
        if (SelectionVisibility != Visibility.Visible) return;
        if (sender is CheckBox { DataContext: TorrentTreeItemViewModel item } checkBox)
            item.ToggleCommand.Execute(checkBox.IsChecked);
    }

    private void OnFileSelectionLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox checkBox)
            checkBox.SetBinding(VisibilityProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Source = this,
                Path = new PropertyPath(nameof(SelectionVisibility)),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
            });
    }
}
