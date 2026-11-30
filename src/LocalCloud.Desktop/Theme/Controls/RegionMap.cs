using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme.Controls;

/// <summary>
/// A short map shown over the window when the region changes: dotted land, the old region, a line travelling to the new one and
/// its name. It never blocks input, leaves by itself and is not shown with reduced motion or with its switch off.
/// </summary>
public static class RegionMap
{
    // Longitude and latitude of each region's home city, close enough to place a dot on a stylised map.
    private static readonly Dictionary<string, (double Lon, double Lat)> Places = new()
    {
        ["us-east-1"] = (-77.5, 39), ["us-east-2"] = (-83, 40), ["us-west-1"] = (-122, 37.5), ["us-west-2"] = (-120, 45.8), ["ca-central-1"] = (-73.6, 45.5),
        ["eu-west-1"] = (-6.3, 53.3), ["eu-west-2"] = (-0.1, 51.5), ["eu-west-3"] = (2.3, 48.9), ["eu-central-1"] = (8.7, 50.1), ["eu-north-1"] = (18, 59.3),
        ["ap-south-1"] = (72.9, 19.1), ["ap-southeast-1"] = (103.8, 1.35), ["ap-southeast-2"] = (151.2, -33.9), ["ap-northeast-1"] = (139.7, 35.7),
        ["ap-northeast-2"] = (127, 37.5), ["sa-east-1"] = (-46.6, -23.5),
    };

    // Rough outlines of the continents as longitude and latitude, enough to read as a map when filled with dots.
    private static readonly (double, double)[][] Land =
    [
        [(-168, 66), (-140, 70), (-95, 72), (-60, 60), (-55, 48), (-80, 25), (-97, 17), (-120, 32), (-130, 50)],
        [(-80, 10), (-60, 8), (-35, -7), (-40, -23), (-58, -38), (-72, -54), (-75, -20), (-80, -3)],
        [(-10, 36), (-9, 43), (0, 50), (10, 58), (30, 70), (40, 60), (40, 45), (28, 36)],
        [(-17, 21), (-5, 35), (35, 31), (51, 12), (40, -15), (20, -35), (12, -17), (8, 4), (-17, 14)],
        [(40, 45), (40, 70), (100, 75), (170, 68), (145, 45), (122, 22), (105, 8), (80, 8), (70, 22), (50, 28), (35, 35)],
        [(114, -22), (130, -12), (153, -26), (146, -39), (115, -34)],
    ];

    public static bool Plays => !Motion.Reduced && Motion.Get("map").On;

    public static void Show(Grid host, string from, string to)
    {
        if (!Plays || !Places.TryGetValue(to, out var target)) return;
        var start = Places.TryGetValue(from, out var s) ? s : target;
        Motion.Flash(new Border(), "map");
        var canvas = new Canvas { IsHitTestVisible = false, Background = Brushes.Transparent };
        var panel = new Border { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Width = 640, Height = 340, CornerRadius = Tokens.Lg, Padding = new Thickness(0) };
        Ui.Paint(panel, Border.BackgroundProperty, "Gb");
        panel.Child = canvas;
        Panel.SetZIndex(panel, 65);
        const double w = 640, h = 300;
        Point P((double Lon, double Lat) c) => new((c.Lon + 180) / 360 * (w - 40) + 20, (90 - c.Lat) / 150 * (h - 20) + 40);
        var land = new GeometryGroup();
        foreach (var poly in Land)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open()) { ctx.BeginFigure(P(poly[0]), true, true); foreach (var p in poly.Skip(1)) ctx.LineTo(P(p), true, false); }
            land.Children.Add(g);
        }
        land.Freeze();
        var dotBrush = (Brush)Application.Current.FindResource("StageDim");
        for (double x = 20; x < w; x += 9)
            for (double y = 40; y < h; y += 9)
                if (land.FillContains(new Point(x, y)))
                {
                    var d = new Ellipse { Width = 3.4, Height = 3.4, Fill = dotBrush, Opacity = 0.7 };
                    Canvas.SetLeft(d, x); Canvas.SetTop(d, y); canvas.Children.Add(d);
                }
        var a = P(start); var b = P(target);
        var accent = (Brush)Application.Current.FindResource("Accent");
        var line = new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = accent, StrokeThickness = 2, StrokeDashArray = [3, 4], StrokeDashCap = PenLineCap.Round };
        canvas.Children.Add(line);
        Ellipse Pin(Point p, bool filled) { var e = new Ellipse { Width = 14, Height = 14, Stroke = accent, StrokeThickness = 2.5, Fill = filled ? accent : Brushes.Transparent }; Canvas.SetLeft(e, p.X - 7); Canvas.SetTop(e, p.Y - 7); canvas.Children.Add(e); return e; }
        Pin(a, false); var arrival = Pin(b, true);
        var label = Ui.Text(to, 20, "GbTx", FontWeights.Bold, mono: true, wrap: false); label.Tag = "literal";
        Canvas.SetLeft(label, 24); Canvas.SetTop(label, 12); canvas.Children.Add(label);
        host.Children.Add(panel);
        var k = Motion.Get("map"); var d2 = Motion.Time(k);
        line.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(0, -60, new Duration(TimeSpan.FromMilliseconds(1200))));
        line.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d2));
        arrival.RenderTransformOrigin = new Point(0.5, 0.5);
        var pulse = new ScaleTransform(1, 1); arrival.RenderTransform = pulse;
        pulse.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, 2.2, d2) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2) });
        pulse.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, 2.2, d2) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2) });
        panel.Opacity = 0;
        var fadeIn = new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(180)));
        panel.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(900, k.DurationMs * 1.8 / Math.Max(0.1, Motion.Speed))) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            var fade = new DoubleAnimation(1, 0, new Duration(TimeSpan.FromMilliseconds(260)));
            fade.Completed += (_, _) => host.Children.Remove(panel);
            panel.BeginAnimation(UIElement.OpacityProperty, fade);
        };
        timer.Start();
    }
}
