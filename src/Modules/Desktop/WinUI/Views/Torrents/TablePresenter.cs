using System.Collections.ObjectModel;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using NiTorrent.Presentation.Features.Torrents;
using Windows.System;

namespace NiTorrent.App.Views.Torrents;

internal sealed class TablePresenter<T> where T : class
{
    private readonly Grid _head;
    private readonly ListView _list;
    private readonly ObservableCollection<T> _source;
    private readonly Action<T[]?> _bindRows;
    private T[]? _ordered;
    private readonly TableLayout<T> _layout;
    private readonly HashSet<Grid> _rows = [];
    private readonly TextBlock[] _labels;
    private readonly double _compactAt;
    public bool Reordering { get; private set; }

    public TablePresenter(Grid head, ListView list, ObservableCollection<T> source, Action<T[]?> bindRows, TableLayout<T> layout,
        double compactAt = 0)
    {
        _head = head;
        _list = list;
        _source = source;
        _layout = layout;
        _compactAt = compactAt;
        _labels = new TextBlock[layout.Columns.Count];
        for (int i = 0; i < layout.Columns.Count; i++) MakeHeader(i);
        head.SizeChanged += (_, _) => Fit();
        // Assign ItemsSource at the concrete call site so CsWinRT can generate the collection adapters.
        _bindRows = bindRows;
        _bindRows(null);
    }

    private void MakeHeader(int i)
    {
        var column = _layout.Columns[i];
        var label = _labels[i] = new TextBlock { Text = column.Title, FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement cell = label;
        if (column.Key is not null)
        {
            var button = new Button { Content = label, Padding = new Thickness(5, 0, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["SubtleButtonStyle"] };
            ToolTipService.SetToolTip(button, column.Title + " · По возрастанию, по убыванию, исходный порядок");
            button.Click += (_, _) =>
            {
                _layout.CycleSort(i);
                for (int n = 0; n < _labels.Length; n++)
                    _labels[n].Text = _layout.Columns[n].Title +
                        (_layout.SortIndex == n ? _layout.Descending ? " ↓" : " ↑" : "");
                RefreshOrder();
            };
            cell = button;
        }
        Grid.SetColumn(cell, i);
        cell.Margin = new Thickness(0, 0, 8, 0);
        _head.Children.Add(cell);
        if (column.Key is null || i == _layout.Columns.Count - 1) return;
        var grip = new ColumnGrip();
        AutomationProperties.SetName(grip, "Ширина столбца " + column.Title);
        ToolTipService.SetToolTip(grip, "Потяните или нажмите ← / →. Двойное нажатие сбрасывает ширину столбцов.");
        grip.Moved += delta => { _layout.Resize(i, delta); ApplyWidths(); };
        grip.DoubleTapped += (_, e) => { e.Handled = true; _layout.ResetWidths(); Fit(); };
        Grid.SetColumn(grip, i);
        _head.Children.Add(grip);
    }

    private void Fit()
    {
        if (_head.ActualWidth <= 0) return;
        _layout.Fit(_head.ActualWidth, _head.ActualWidth < _compactAt);
        ApplyWidths();
    }

    public void Attach(Grid row)
    {
        _rows.Add(row);
        SetWidths(row);
    }

    public void Detach(Grid row) => _rows.Remove(row);

    private void ApplyWidths()
    {
        SetWidths(_head);
        foreach (var row in _rows) SetWidths(row);
    }

    private void SetWidths(Grid grid)
    {
        var widths = _layout.Widths;
        while (grid.ColumnDefinitions.Count < widths.Length) grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (int i = 0; i < widths.Length; i++)
            grid.ColumnDefinitions[i].Width = i == _layout.FlexibleIndex
                ? new GridLength(1, GridUnitType.Star) : new GridLength(widths[i]);
        foreach (FrameworkElement child in grid.Children)
        {
            if (grid != _head && child is TextBlock)
                child.Margin = new Thickness(5, 0, 6, 0);
            child.Visibility = widths[Grid.GetColumn(child)] > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public void RefreshOrder()
    {
        if (_layout.SortIndex < 0 && _ordered is null) return;
        var ordered = _layout.SortIndex < 0 ? null : _layout.Order(_source).ToArray();
        if (ordered is not null && _ordered is not null && _ordered.SequenceEqual(ordered)) return;
        var selection = _list.SelectedItems.Cast<T>().ToArray();
        var scroll = FindScroll(_list);
        var offset = scroll?.VerticalOffset;
        Reordering = true;
        try
        {
            _bindRows(ordered);
            _ordered = ordered;
            foreach (var item in selection.Where(_source.Contains))
                if (_list.SelectionMode == ListViewSelectionMode.Single) _list.SelectedItem = item;
                else _list.SelectedItems.Add(item);
        }
        finally { Reordering = false; }
        if (offset is > 0) _list.DispatcherQueue.TryEnqueue(() => scroll?.ChangeView(null, offset, null, true));
    }

    public static ScrollViewer? FindScroll(DependencyObject element)
    {
        if (element is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (FindScroll(VisualTreeHelper.GetChild(element, i)) is { } result) return result;
        return null;
    }
}

internal sealed partial class ColumnGrip : UserControl
{
    private uint? _pointer;
    private double _last;
    internal event Action<double>? Moved;

    public ColumnGrip()
    {
        Width = 10;
        HorizontalAlignment = HorizontalAlignment.Right;
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
        Content = new Border
        {
            Width = 10, Height = 36, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Child = new Border { Width = 1, Height = 18, Background = (Brush)Microsoft.UI.Xaml.Application.Current.Resources["WorkspaceBorder"] }
        };
        PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(null);
            if (!point.Properties.IsLeftButtonPressed || !CapturePointer(e.Pointer)) return;
            _last = point.Position.X;
            _pointer = point.PointerId;
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (e.Pointer.PointerId != _pointer) return;
            var x = e.GetCurrentPoint(null).Position.X;
            Moved?.Invoke(x - _last);
            _last = x;
            e.Handled = true;
        };
        PointerReleased += (_, e) => ReleasePointerCapture(e.Pointer);
        PointerCaptureLost += (_, _) => _pointer = null;
        KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Left or VirtualKey.Right)) return;
            Moved?.Invoke(e.Key == VirtualKey.Left ? -8 : 8);
            e.Handled = true;
        };
    }
}
