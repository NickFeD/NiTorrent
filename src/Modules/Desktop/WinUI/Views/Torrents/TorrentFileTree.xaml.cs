using NiTorrent.Presentation.Features.Torrents.Tree;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TorrentFileTree : UserControl
{
    private static readonly IValueConverter IndentationConverter = new ClampedTreeIndentation();

    public static readonly DependencyProperty SelectionVisibilityProperty = DependencyProperty.Register(
        nameof(SelectionVisibility), typeof(Visibility), typeof(TorrentFileTree),
        new PropertyMetadata(Visibility.Collapsed, OnSelectionVisibilityChanged));

    public static readonly DependencyProperty PriorityDisplayVisibilityProperty = DependencyProperty.Register(
        nameof(PriorityDisplayVisibility), typeof(Visibility), typeof(TorrentFileTree), new PropertyMetadata(Visibility.Visible));

    public Visibility PriorityDisplayVisibility
    {
        get => (Visibility)GetValue(PriorityDisplayVisibilityProperty);
        private set => SetValue(PriorityDisplayVisibilityProperty, value);
    }

    private static void OnSelectionVisibilityChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var control = (TorrentFileTree)sender;
        control.PriorityDisplayVisibility = (Visibility)args.NewValue == Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
    }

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

    private void OnPriorityEditorLoaded(object sender, RoutedEventArgs e)
        => BindVisibility(sender, nameof(SelectionVisibility));

    private void OnPriorityDisplayLoaded(object sender, RoutedEventArgs e)
        => BindVisibility(sender, nameof(PriorityDisplayVisibility));

    private void OnRowLoaded(object sender, RoutedEventArgs e)
    {
        Grid? indentHost = null;
        for (var element = VisualTreeHelper.GetParent((DependencyObject)sender); element is not null;
             element = VisualTreeHelper.GetParent(element))
        {
            if (element is Grid { Name: "MultiSelectGrid" } grid) indentHost = grid;
            if (element is not TreeViewItem item) continue;
            // Keep the native tree expander and its padding binding, but cap deep nesting.
            indentHost?.SetBinding(Grid.PaddingProperty, new Binding
            {
                Source = item.TreeViewItemTemplateSettings,
                Path = new PropertyPath("Indentation"),
                Converter = IndentationConverter
            });
            return;
        }
    }

    private sealed partial class ClampedTreeIndentation : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) => value is Thickness padding
            ? new Thickness(Math.Min(padding.Left, 64), padding.Top, Math.Min(padding.Right, 64), padding.Bottom)
            : new Thickness(0);

        public object ConvertBack(object value, Type targetType, object parameter, string language) =>
            throw new NotSupportedException();
    }

    private void BindVisibility(object sender, string property)
    {
        if (sender is FrameworkElement element)
            element.SetBinding(VisibilityProperty, new Microsoft.UI.Xaml.Data.Binding
            {
                Source = this,
                Path = new PropertyPath(property),
                Mode = Microsoft.UI.Xaml.Data.BindingMode.OneWay
            });
    }
}
