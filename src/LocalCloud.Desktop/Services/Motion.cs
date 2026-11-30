using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace LocalCloud.Desktop.Services;

/// <summary>One kind of motion and the parameters a person can tune.</summary>
public sealed class MotionKind
{
    public required string Id { get; init; }
    public bool On { get; set; } = true;
    public int DurationMs { get; set; } = 250;
    public int DelayMs { get; set; }
    public int StaggerMs { get; set; }
    public string Easing { get; set; } = "standard";
    public double Distance { get; set; } = 12;
    public double Scale { get; set; } = 1;
}

/// <summary>Motion kinds and the reduced-motion rule that always wins over every setting.</summary>
public static class Motion
{
    public static readonly string[] KindIds = ["page-entry", "list-stagger", "dialog", "menu", "sheet", "toast", "tab-change", "progress", "live-pulse", "hover-lift"];
    private static readonly Dictionary<string, MotionKind> Kinds = KindIds.ToDictionary(id => id, id => new MotionKind
    {
        Id = id,
        DurationMs = id switch { "page-entry" => 320, "list-stagger" => 220, "dialog" => 280, "live-pulse" => 900, "progress" => 1400, _ => 200 },
        StaggerMs = id == "list-stagger" ? 24 : 0,
        Distance = id is "page-entry" or "sheet" ? 16 : 8,
    });

    public static bool OsReduced => !SystemParameters.ClientAreaAnimation;
    public static bool UserReduced { get; set; }
    public static bool Master { get; set; } = true;
    public static double Speed { get; set; } = 1;
    public static bool Reduced => OsReduced || UserReduced || !Master;
    public static MotionKind Get(string id) => Kinds[id];
    public static IEnumerable<MotionKind> All => Kinds.Values;

    public static IEasingFunction Ease(string name) => name switch
    {
        "emphasized" => new CubicEase { EasingMode = EasingMode.EaseOut },
        "spring" => new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut },
        "linear" => new PowerEase { Power = 1 },
        _ => new QuadraticEase { EasingMode = EasingMode.EaseOut },
    };

    public static Duration Time(MotionKind k) => Reduced || !k.On ? new Duration(TimeSpan.Zero) : TimeSpan.FromMilliseconds(Math.Max(1, k.DurationMs / Math.Max(0.1, Speed)));

    /// <summary>Fades and slides an element in. With reduced motion it simply appears.</summary>
    public static void Enter(FrameworkElement element, string kind, int index = 0)
    {
        var k = Get(kind);
        if (Reduced || !k.On) { element.Opacity = 1; return; }
        var transform = new TranslateTransform(0, k.Distance);
        element.RenderTransform = transform;
        element.Opacity = 0;
        var begin = TimeSpan.FromMilliseconds((k.DelayMs + k.StaggerMs * index) / Math.Max(0.1, Speed));
        var d = Time(k);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d) { BeginTime = begin, EasingFunction = Ease(k.Easing), FillBehavior = FillBehavior.Stop, });
        element.Opacity = 1;
        transform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(k.Distance, 0, d) { BeginTime = begin, EasingFunction = Ease(k.Easing), FillBehavior = FillBehavior.Stop });
        transform.Y = 0;
    }

    public static string Export() => System.Text.Json.JsonSerializer.Serialize(new { master = Master, speed = Speed, reduced = UserReduced, kinds = Kinds.Values });
}
