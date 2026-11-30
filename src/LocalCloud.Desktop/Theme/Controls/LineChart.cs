using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme.Controls;

/// <summary>
/// A filled line chart of real values. It draws in from the left the first time it has data, and each later set of values
/// eases from the previous ones. The hover rule reads a value; the same values are in its accessible description.
/// </summary>
public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty RevealProperty = DependencyProperty.Register(nameof(Reveal), typeof(double), typeof(LineChart), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BlendProperty = DependencyProperty.Register(nameof(Blend), typeof(double), typeof(LineChart), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private double[] _values = [];
    private double[] _previous = [];
    private bool _drawnOnce;
    private int _hover = -1;
    private string[] _labels = [];

    public LineChart() { Height = 120; MinWidth = 120; SnapsToDevicePixels = false; }

    public double Reveal { get => (double)GetValue(RevealProperty); set => SetValue(RevealProperty, value); }
    public double Blend { get => (double)GetValue(BlendProperty); set => SetValue(BlendProperty, value); }
    /// <summary>Unit text for the hover and description, for example "calls".</summary>
    public string Unit { get; set; } = "";
    public IReadOnlyList<double> Values => _values;

    public void SetValues(IReadOnlyList<double> values, IReadOnlyList<string>? labels = null)
    {
        _previous = Sampled(Blend < 1 ? _previous : _values, values.Count);
        _values = values.ToArray();
        _labels = labels?.ToArray() ?? [];
        System.Windows.Automation.AutomationProperties.SetHelpText(this, _values.Length == 0 ? "" : $"{_values.Max():0.#} max, {_values.Last():0.#} now {Unit}");
        var k = Motion.Get("chart");
        if (_values.Any(v => v > 0) && !_drawnOnce)
        {
            _drawnOnce = true;
            if (Motion.Reduced || !k.On) { Reveal = 1; Blend = 1; }
            else { Blend = 1; BeginAnimation(RevealProperty, new DoubleAnimation(0, 1, Motion.Time(k)) { EasingFunction = Motion.Ease("emphasized") }); Played(); }
        }
        else if (_previous.Length == _values.Length && !Motion.Reduced && k.On)
        {
            BeginAnimation(BlendProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(Math.Min(400, k.DurationMs / Math.Max(0.1, Motion.Speed))))) { EasingFunction = Motion.Ease("standard") });
        }
        else { Blend = 1; InvalidateVisual(); }
    }

    private static void Played() => Motion.Flash(new FrameworkElement(), "chart");

    private static double[] Sampled(double[] source, int count)
    {
        if (source.Length == count) return source.ToArray();
        return new double[count];
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_values.Length < 2) return;
        var i = (int)Math.Round(e.GetPosition(this).X / Math.Max(1, ActualWidth) * (_values.Length - 1));
        i = Math.Clamp(i, 0, _values.Length - 1);
        if (i != _hover) { _hover = i; ToolTip = $"{_values[i]:0.#} {Unit}" + (i < _labels.Length ? "  " + _labels[i] : ""); InvalidateVisual(); }
    }

    protected override void OnMouseLeave(System.Windows.Input.MouseEventArgs e) { base.OnMouseLeave(e); _hover = -1; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        var line = (Color)Application.Current.FindResource("AccentColor");
        var grid = (Color)Application.Current.FindResource("LnColor");
        var dim = (Color)Application.Current.FindResource("MutColor");
        var gridPen = new Pen(new SolidColorBrush(grid), 1) { DashStyle = DashStyles.Dash };
        for (var i = 1; i <= 3; i++) dc.DrawLine(gridPen, new Point(0, h * i / 4), new Point(w, h * i / 4));
        if (_values.Length < 2) return;
        var blended = _values.Select((v, i) => _previous.Length == _values.Length ? _previous[i] + (v - _previous[i]) * Blend : v).ToArray();
        var max = Math.Max(1, blended.Max());
        var pts = blended.Select((v, i) => new Point(w * i / (blended.Length - 1), h - 4 - (h - 12) * v / max)).ToList();
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, Math.Max(0.1, w * Reveal), h)));
        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(0, h), true, true);
            ctx.LineTo(pts[0], false, false);
            ctx.PolyLineTo(pts, false, true);
            ctx.LineTo(new Point(w, h), false, false);
        }
        area.Freeze();
        dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(90, line.R, line.G, line.B), Color.FromArgb(8, line.R, line.G, line.B), 90), null, area);
        var path = new StreamGeometry();
        using (var ctx = path.Open()) { ctx.BeginFigure(pts[0], false, false); ctx.PolyLineTo(pts, true, true); }
        path.Freeze();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(line), 2.2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, path);
        dc.Pop();
        if (_hover >= 0 && _hover < pts.Count)
        {
            dc.DrawLine(new Pen(new SolidColorBrush(dim), 1), new Point(pts[_hover].X, 0), new Point(pts[_hover].X, h));
            dc.DrawEllipse(new SolidColorBrush(line), new Pen(new SolidColorBrush((Color)Application.Current.FindResource("S1Color")), 2), pts[_hover], 4, 4);
        }
        _ = CultureInfo.InvariantCulture;
    }
}
