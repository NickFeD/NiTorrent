namespace NiTorrent.Presentation.Features.Torrents;

public sealed class WorkspaceState
{
    public const double Grip = 8;
    public double PreferredWidth { get; private set; } = 360;
    public bool PanelClosed { get; set; }
    public HashSet<Guid> SelectedIds { get; } = [];
    public double ScrollOffset { get; set; }

    public void RestoreWidth(double width)
    {
        if (double.IsFinite(width) && width >= 320) PreferredWidth = width;
    }

    public static double Limit(double available, bool docked, double desired)
    {
        double max = Math.Max(0, available - Grip - (docked ? 640 : Math.Min(96, Math.Max(0, available - 328))));
        return Math.Clamp(desired, Math.Min(320, max), max);
    }

    public void Resize(double available, bool docked, double horizontalChange)
        => RestoreWidth(Limit(available, docked, Limit(available, docked, PreferredWidth) - horizontalChange));
}

public readonly record struct SpeedReading(long Second, long Down, long Up);

/// <summary>UI-thread history. A missing observation is a gap, never an invented zero.</summary>
public sealed class SpeedHistory
{
    private readonly List<SpeedReading> _points = [];
    public static long Now => Environment.TickCount64 / 1000;

    public void Add(long second, long down, long up)
    {
        if (_points.Count != 0 && second < _points[^1].Second) return;
        _points.RemoveAll(p => p.Second < second - 300);
        var point = new SpeedReading(second, Math.Max(0, down), Math.Max(0, up));
        if (_points.Count > 0 && second == _points[^1].Second) _points[^1] = point;
        else _points.Add(point);
    }

    public SpeedReading[] Window(long now, int interval)
        => _points.Where(p => p.Second >= now - interval && p.Second <= now).ToArray();

    public static double Scale(IEnumerable<SpeedReading> samples)
    {
        double peak = samples.Select(p => Math.Max(p.Down, p.Up)).DefaultIfEmpty().Max();
        double unit = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1, peak))));
        return unit * ((peak / unit) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 });
    }
}
