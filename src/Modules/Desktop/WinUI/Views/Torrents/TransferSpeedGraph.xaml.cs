using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Xaml.Input;
using NiTorrent.Presentation;
using NiTorrent.Presentation.Features.Torrents;
using Windows.UI;

namespace NiTorrent.App.Views.Torrents;

public sealed partial class TransferSpeedGraph : UserControl
{
    private sealed record PlotFrame(SpeedReading[] Points, long Now, int Span, double Scale, bool Dark);
    private volatile PlotFrame _frame = new([], 0, 60, 1, false);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private SpeedHistory? _history;
    private double? _pointer;
    private bool _visible = true;

    public void SetActive(bool active)
    {
        _visible = active;
        if (!IsLoaded) return;
        if (Chart.GetCanvasAnimatedControl() is { } canvas) canvas.Paused = !active;
        if (active) { Refresh(); _timer.Start(); }
        else _timer.Stop();
    }

    public TransferSpeedGraph()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Refresh();
        ActualThemeChanged += (_, _) => Refresh();
        Loaded += (_, _) =>
        {
            Chart.Draw += Draw;
            Chart.GetCanvasAnimatedControl()?.TargetElapsedTime = TimeSpan.FromMilliseconds(100);
            SetActive(_visible);
        };
        Unloaded += (_, _) => { Chart.Draw -= Draw; _timer.Stop(); };
    }

    public void SetHistory(SpeedHistory? value)
    {
        _history = value;
        Refresh();
    }

    private void Interval_Click(object sender, RoutedEventArgs e)
    {
        bool fiveMinutes = ReferenceEquals(sender, Five);
        Five.IsChecked = fiveMinutes;
        Minute.IsChecked = !fiveMinutes;
        Start.Text = fiveMinutes ? "−5 мин" : "−60 с";
        Middle.Text = fiveMinutes ? "−2 мин 30 с" : "−30 с";
        Refresh();
    }

    private void Refresh()
    {
        int span = Five.IsChecked == true ? 300 : 60;
        var now = SpeedHistory.Now;
        var points = _history?.Window(now, span) ?? [];
        double scale = SpeedHistory.Scale(points);
        _frame = new(points, now, span, scale, ActualTheme == ElementTheme.Dark);
        ScaleLabel.Text = "0 – " + SizeFormatter.FormatSpeed((long)Math.Min(scale, long.MaxValue));
        Waiting.Visibility = points.Length < 2 ? Visibility.Visible : Visibility.Collapsed;
        InspectPoint();
    }

    private void Inspect(object sender, PointerRoutedEventArgs args)
    {
        _pointer = args.GetCurrentPoint(Plot).Position.X;
        InspectPoint();
    }

    private void Leave(object sender, PointerRoutedEventArgs args)
    {
        _pointer = null;
        InspectPoint();
    }

    private void InspectPoint()
    {
        var frame = _frame;
        CursorLine.Visibility = Visibility.Collapsed;
        Legend.Visibility = Visibility.Visible;
        Readout.Text = "";
        if (_pointer is not double x || Plot.ActualWidth <= 0 || frame.Points.Length == 0) return;
        var target = frame.Now - (1 - x / Plot.ActualWidth) * frame.Span;
        var point = frame.Points.MinBy(p => Math.Abs(p.Second - target));
        if (Math.Abs(point.Second - target) > 1.5) return;
        CursorLine.Visibility = Visibility.Visible;
        Legend.Visibility = Visibility.Collapsed;
        CursorLine.Margin = new Thickness(Plot.ActualWidth * (1 - (frame.Now - point.Second) / (double)frame.Span), 0, 0, 0);
        Readout.Text = $"−{frame.Now - point.Second} с    ↓ {SizeFormatter.FormatSpeed(point.Down)}    ↑ {SizeFormatter.FormatSpeed(point.Up)}";
    }

    private void Draw(object? sender, LiveGraphEventArgs args)
    {
        var f = _frame;
        var size = args.CanvasAnimatedControl.Size;
        float w = (float)size.Width, h = (float)size.Height;
        if (w <= 0 || h <= 0) return;
        var session = args.DrawEventArgs.DrawingSession;
        session.Clear(f.Dark ? Color.FromArgb(255, 32, 42, 50) : Color.FromArgb(255, 247, 250, 253));
        for (int i = 0; i <= 2; i++)
        {
            float y = .5f + (h - 1) * i / 2;
            session.DrawLine(0, y, w, y, f.Dark ? Color.FromArgb(255,65,76,86) : Color.FromArgb(255,215,222,228));
        }
        Series(true, f.Dark ? Color.FromArgb(255,74,162,255) : Color.FromArgb(255,0,94,173));
        Series(false, f.Dark ? Color.FromArgb(255,255,173,77) : Color.FromArgb(255,174,79,0));

        void Series(bool download, Color color)
        {
            float X(int i) => w * (1 - (f.Now - f.Points[i].Second) / (float)f.Span);
            float Y(int i) => (h - 1) * (1 - (float)((download ? f.Points[i].Down : f.Points[i].Up) / f.Scale));
            for (int start = 0, end; start < f.Points.Length; start = end + 1)
            {
                end = start;
                while (end + 1 < f.Points.Length && f.Points[end + 1].Second - f.Points[end].Second <= 2) end++;
                if (start == end) { session.FillCircle(X(start), Y(start), 2, color); continue; }
                using var fill = new CanvasPathBuilder(session);
                fill.BeginFigure(X(start), h);
                for (int i = start; i <= end; i++) fill.AddLine(X(i), Y(i));
                fill.AddLine(X(end), h);
                fill.EndFigure(CanvasFigureLoop.Closed);
                using var area = CanvasGeometry.CreatePath(fill);
                session.FillGeometry(area, Color.FromArgb(33, color.R, color.G, color.B));
                for (int i = start + 1; i <= end; i++)
                    session.DrawLine(X(i-1), Y(i-1), X(i), Y(i), color, 2);
            }
        }
    }
}
