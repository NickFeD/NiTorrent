namespace NiTorrent.Presentation.Features.Torrents;

public sealed record TableColumn<T>(string Title, double Width, double Minimum, Func<T, IComparable?>? Key,
    bool Optional = false);

/// <summary>Widths are in effective pixels. One column absorbs changes to the viewport.</summary>
public sealed class TableLayout<T>(int flexible, params TableColumn<T>[] columns)
{
    private readonly double[] _preferred = columns.Select(c => c.Width).ToArray();
    public int FlexibleIndex => flexible;
    public int SortIndex { get; private set; } = -1;
    public bool Descending { get; private set; }
    public IReadOnlyList<TableColumn<T>> Columns => columns;
    public double[] Widths { get; } = new double[columns.Length];

    public void Fit(double available, bool compact)
    {
        for (var i = 0; i < columns.Length; i++)
            Widths[i] = compact && columns[i].Optional ? 0 : _preferred[i];
        Widths[flexible] = Math.Max(columns[flexible].Minimum, available - Widths.Sum() + Widths[flexible]);
        var excess = Widths.Sum() - available;
        for (int i = Widths.Length - 1; i >= 0 && excess > 0; i--)
        {
            double take = Math.Clamp(Widths[i] - columns[i].Minimum, 0, excess);
            Widths[i] -= take;
            excess -= take;
        }
    }

    public int NextVisible(int index) => Array.FindIndex(Widths, index + 1, width => width > 0);

    public void Resize(int index, double delta)
    {
        var next = NextVisible(index);
        if (next < 0 || Widths[index] == 0) return;
        var change = Math.Clamp(delta, columns[index].Minimum - Widths[index], Widths[next] - columns[next].Minimum);
        Widths[index] += change;
        Widths[next] -= change;
        _preferred[index] = Widths[index];
        _preferred[next] = Widths[next];
    }

    public void ResetWidths()
    {
        for (int i = 0; i < columns.Length; i++) _preferred[i] = columns[i].Width;
    }

    public void CycleSort(int index)
    {
        if (columns[index].Key is null) return;
        if (index != SortIndex) { SortIndex = index; Descending = false; }
        else if (!Descending) Descending = true;
        else { SortIndex = -1; Descending = false; }
    }

    public IEnumerable<T> Order(IEnumerable<T> rows)
    {
        if (SortIndex < 0) return rows;
        var key = columns[SortIndex].Key!;
        var direction = Descending ? -1 : 1;
        // Unknown values stay last in either direction. Equal keys keep source order.
        return rows.OrderBy(key, Comparer<IComparable?>.Create((left, right) =>
        {
            if (left is null) return right is null ? 0 : 1;
            if (right is null) return -1;
            return direction * (left is string a && right is string b
                ? StringComparer.CurrentCultureIgnoreCase.Compare(a, b) : Math.Sign(left.CompareTo(right)));
        }));
    }
}
