using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.CloudWatch;

/// <summary>
/// A metric over time: a filled line, an optional second line (an expression), an optional alarm threshold with the breaching side tinted,
/// and a hover rule that reads the value. The same numbers are in the accessible description, so the colour never carries meaning alone.
/// </summary>
public sealed class MetricChart : FrameworkElement
{
    private IReadOnlyList<Datapoint> _a = [], _b = [];
    private DateTimeOffset _from, _to;
    private double? _threshold;
    private bool _above = true;
    private int _hover = -1;

    public MetricChart() { Height = 180; MinWidth = 160; SnapsToDevicePixels = false; }

    public string Unit { get; set; } = "";
    public string NameA { get; set; } = "";
    public string NameB { get; set; } = "";
    public IReadOnlyList<Datapoint> Primary => _a;

    public void SetSeries(IReadOnlyList<Datapoint> primary, IReadOnlyList<Datapoint>? secondary, DateTimeOffset from, DateTimeOffset to, double? threshold = null, bool above = true)
    {
        _a = primary; _b = secondary ?? []; _from = from; _to = to; _threshold = threshold; _above = above;
        var text = _a.Count == 0 ? "" : $"{_a.Max(p => p.Value):0.###} max, {_a.Min(p => p.Value):0.###} min, {_a[^1].Value:0.###} latest {Unit}" + (threshold is { } t ? $", threshold {t:0.###}" : "");
        AutomationProperties.SetHelpText(this, text);
        _hover = -1;
        InvalidateVisual();
    }

    private (double Min, double Max) Range()
    {
        var values = _a.Concat(_b).Select(p => p.Value).ToList();
        if (_threshold is { } t) values.Add(t);
        if (values.Count == 0) return (0, 1);
        var min = Math.Min(0, values.Min());
        var max = values.Max();
        if (max - min < 1e-9) max = min + 1;
        return (min, max + (max - min) * 0.08);
    }

    private Point At(DateTimeOffset time, double value, double w, double h, (double Min, double Max) range)
    {
        var span = Math.Max(1, (_to - _from).TotalSeconds);
        return new Point(Math.Clamp((time - _from).TotalSeconds / span, 0, 1) * (w - 2) + 1, h - 6 - (h - 14) * (value - range.Min) / (range.Max - range.Min));
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_a.Count == 0) return;
        var x = e.GetPosition(this).X / Math.Max(1, ActualWidth);
        var at = _from + TimeSpan.FromSeconds((_to - _from).TotalSeconds * x);
        var best = 0;
        for (var i = 1; i < _a.Count; i++) if (Math.Abs((_a[i].Time - at).TotalSeconds) < Math.Abs((_a[best].Time - at).TotalSeconds)) best = i;
        if (best == _hover) return;
        _hover = best;
        ToolTip = $"{_a[best].Value:0.###} {Unit}  {_a[best].Time.ToLocalTime():yyyy-MM-dd HH:mm}";
        InvalidateVisual();
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { base.OnMouseLeave(e); _hover = -1; InvalidateVisual(); }

    private static Color Res(string name) => (Color)Application.Current.FindResource(name + "Color");

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        var accent = Res("Accent"); var grid = Res("Ln"); var dim = Res("Mut"); var bad = Res("Bad"); var warn = Res("Warn"); var second = Res("C2");
        var gridPen = new Pen(new SolidColorBrush(grid), 1) { DashStyle = DashStyles.Dash };
        for (var i = 1; i <= 3; i++) dc.DrawLine(gridPen, new Point(0, h * i / 4), new Point(w, h * i / 4));
        var range = Range();
        if (_threshold is { } threshold)
        {
            var y = At(_from, threshold, w, h, range).Y;
            dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(28, bad.R, bad.G, bad.B)), null, _above ? new Rect(0, 0, w, Math.Max(0, y)) : new Rect(0, y, w, Math.Max(0, h - y)));
            dc.DrawLine(new Pen(new SolidColorBrush(warn), 1.6) { DashStyle = DashStyles.Dash }, new Point(0, y), new Point(w, y));
            var label = new FormattedText(threshold.ToString("0.###", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, new SolidColorBrush(warn), 1.0);
            dc.DrawText(label, new Point(Math.Max(2, w - label.Width - 4), Math.Max(0, y - label.Height - 1)));
        }
        Line(dc, _b, w, h, range, second, false);
        Line(dc, _a, w, h, range, accent, true);
        if (_a.Count == 0)
        {
            var empty = new FormattedText(Loc.T("cw.chart.empty"), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 13, new SolidColorBrush(dim), 1.0);
            dc.DrawText(empty, new Point((w - empty.Width) / 2, (h - empty.Height) / 2));
            return;
        }
        if (_hover >= 0 && _hover < _a.Count)
        {
            var p = At(_a[_hover].Time, _a[_hover].Value, w, h, range);
            dc.DrawLine(new Pen(new SolidColorBrush(dim), 1), new Point(p.X, 0), new Point(p.X, h));
            dc.DrawEllipse(new SolidColorBrush(accent), new Pen(new SolidColorBrush(Res("S1")), 2), p, 4, 4);
        }
    }

    private void Line(DrawingContext dc, IReadOnlyList<Datapoint> series, double w, double h, (double Min, double Max) range, Color color, bool fill)
    {
        if (series.Count == 0) return;
        var pts = series.Select(p => At(p.Time, p.Value, w, h, range)).ToList();
        if (pts.Count == 1) { dc.DrawEllipse(new SolidColorBrush(color), null, pts[0], 3.5, 3.5); return; }
        if (fill)
        {
            var area = new StreamGeometry();
            using (var ctx = area.Open())
            {
                ctx.BeginFigure(new Point(pts[0].X, h), true, true);
                ctx.LineTo(pts[0], false, false);
                ctx.PolyLineTo(pts.Skip(1).ToList(), false, true);
                ctx.LineTo(new Point(pts[^1].X, h), false, false);
            }
            area.Freeze();
            dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(80, color.R, color.G, color.B), Color.FromArgb(6, color.R, color.G, color.B), 90), null, area);
        }
        var path = new StreamGeometry();
        using (var ctx = path.Open()) { ctx.BeginFigure(pts[0], false, false); ctx.PolyLineTo(pts.Skip(1).ToList(), true, true); }
        path.Freeze();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), fill ? 2.2 : 1.8) { LineJoin = PenLineJoin.Round, DashStyle = fill ? DashStyles.Solid : DashStyles.Dot }, path);
        if (_threshold is { } t && fill)
            foreach (var p in series.Where(p => _above ? p.Value > t : p.Value < t))
                dc.DrawEllipse(new SolidColorBrush(Res("Bad")), null, At(p.Time, p.Value, w, h, range), 3, 3);
    }
}

/// <summary>A strip of the states an alarm was in over a window: green for OK, red for ALARM, grey for no data.</summary>
public sealed class StateStrip : FrameworkElement
{
    private readonly List<(DateTimeOffset From, DateTimeOffset To, string State)> _segments = [];
    private DateTimeOffset _from, _to;

    public StateStrip() { Height = 26; MinWidth = 160; }

    /// <summary>Builds the segments from state changes, oldest first. <paramref name="initial"/> is the state at the start of the window.</summary>
    public void SetStates(IReadOnlyList<(DateTimeOffset Time, string State)> changes, string initial, DateTimeOffset from, DateTimeOffset to)
    {
        _from = from; _to = to; _segments.Clear();
        var state = initial; var cursor = from;
        foreach (var (time, next) in changes.Where(c => c.Time > from && c.Time < to).OrderBy(c => c.Time))
        {
            _segments.Add((cursor, time, state)); cursor = time; state = next;
        }
        _segments.Add((cursor, to, state));
        var totals = _segments.GroupBy(s => s.State).Select(g => $"{g.Key} {g.Sum(s => (s.To - s.From).TotalMinutes):0} min");
        AutomationProperties.SetName(this, Loc.T("cw.strip.name"));
        AutomationProperties.SetHelpText(this, string.Join(", ", totals));
        InvalidateVisual();
    }

    public IReadOnlyList<(DateTimeOffset From, DateTimeOffset To, string State)> Segments => _segments;

    private static string Brush(string state) => state switch { "OK" => "Good", "ALARM" => "Bad", _ => "Mut" };

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        var span = Math.Max(1, (_to - _from).TotalSeconds);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), 6, 6));
        foreach (var (from, to, state) in _segments)
        {
            var x1 = (from - _from).TotalSeconds / span * w; var x2 = (to - _from).TotalSeconds / span * w;
            var c = (Color)Application.Current.FindResource(Brush(state) + "Color");
            dc.DrawRectangle(new SolidColorBrush(state == "INSUFFICIENT_DATA" ? Color.FromArgb(110, c.R, c.G, c.B) : c), null, new Rect(x1, 0, Math.Max(1, x2 - x1), h));
        }
        dc.Pop();
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var at = _from + TimeSpan.FromSeconds((_to - _from).TotalSeconds * e.GetPosition(this).X / Math.Max(1, ActualWidth));
        var segment = _segments.FirstOrDefault(s => at >= s.From && at <= s.To);
        if (segment.State is not null) ToolTip = $"{segment.State}  {segment.From.ToLocalTime():MM-dd HH:mm} - {segment.To.ToLocalTime():MM-dd HH:mm}";
    }
}
