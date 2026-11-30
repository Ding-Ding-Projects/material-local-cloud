using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

/// <summary>Where each motion kind is used, so a kind that nothing plays is a finding instead of a silent gap.</summary>
public sealed record MotionMapping(string Kind, string Where);

/// <summary>Motion kinds and the reduced-motion rule that always wins over every setting.</summary>
public static class Motion
{
    public static readonly string[] KindIds =
    [
        "page-entry", "list-stagger", "card", "dialog", "menu", "cascade", "sheet", "split-panel", "toast", "message-bar", "tooltip",
        "switch", "chart", "table-row", "tab-change", "progress", "live-pulse", "hover-lift", "press", "focus", "engine", "map", "takeover",
    ];

    /// <summary>The surface that plays each kind. The probe fails when a kind has no entry.</summary>
    public static readonly IReadOnlyList<MotionMapping> Map =
    [
        new("page-entry", "Every page frame, on opening a tab"), new("list-stagger", "Rows of lists and tables on first show"),
        new("card", "Home widgets and cards that appear or are added"), new("dialog", "Dialogs and the two-key confirmation"),
        new("menu", "Menus under a control and context menus"), new("cascade", "Items of the Services menu, one after another"),
        new("sheet", "The inspector sliding in from the right"), new("split-panel", "The details panel of a resource table growing open"),
        new("toast", "Toasts at the corner of the window"), new("message-bar", "Message bars inside a page"),
        new("tooltip", "Every tooltip"), new("switch", "The thumb of every switch gliding between positions"),
        new("chart", "Charts drawing in and values changing"), new("table-row", "Rows inserted, removed, sorted or selected"),
        new("tab-change", "Content of tabs and wizard steps"), new("progress", "Progress bars and the shimmer of running work"),
        new("live-pulse", "Live values and the running dot"), new("hover-lift", "Buttons and cards under the pointer"),
        new("press", "Buttons while pressed"), new("focus", "The focus ring arriving on a control"),
        new("engine", "The engine graphic waking, running and stopping"), new("map", "The region switch map"),
        new("takeover", "The success and failure takeovers"),
    ];

    private static MotionKind Create(string id) => new()
    {
        Id = id,
        DurationMs = id switch
        {
            "page-entry" => 320, "list-stagger" => 220, "card" => 260, "dialog" => 280, "live-pulse" => 900, "progress" => 1400, "cascade" => 180,
            "chart" => 700, "engine" => 1200, "map" => 900, "takeover" => 900, "split-panel" => 240, "switch" => 180, "press" => 90, "focus" => 140, "tooltip" => 120, "table-row" => 200, _ => 200,
        },
        StaggerMs = id switch { "list-stagger" => 24, "cascade" => 18, "card" => 40, _ => 0 },
        Distance = id is "page-entry" or "sheet" ? 16 : id is "press" ? 0 : 8,
        Scale = id switch { "card" => 0.96, "press" => 0.97, "hover-lift" => 1.02, "tooltip" => 0.96, _ => 1 },
    };

    private static readonly Dictionary<string, MotionKind> Kinds = KindIds.ToDictionary(id => id, Create);
    private static readonly HashSet<string> Played = new();
    public static IReadOnlyCollection<string> PlayedKinds => Played;

    public static bool OsReduced => !SystemParameters.ClientAreaAnimation;
    public static bool UserReduced { get; set; }
    public static bool Master { get; set; } = true;
    public static double Speed { get; set; } = 1;
    public static bool Reduced => OsReduced || UserReduced || !Master;
    public static MotionKind Get(string id) => Kinds[id];
    public static IEnumerable<MotionKind> All => Kinds.Values;

    /// <summary>Loads each kind's saved settings. Keys are <c>motion.kind.&lt;id&gt;.on|ms|ease|delay|stagger|distance</c>.</summary>
    public static void Load(Settings s)
    {
        foreach (var k in Kinds.Values)
        {
            var d = Create(k.Id);
            var p = "motion.kind." + k.Id + ".";
            k.On = s.GetBool(p + "on", true);
            k.DurationMs = s.GetInt(p + "ms", d.DurationMs);
            k.Easing = s.GetString(p + "ease", "standard");
            k.DelayMs = s.GetInt(p + "delay", 0);
            k.StaggerMs = s.GetInt(p + "stagger", d.StaggerMs);
            k.Distance = s.GetDouble(p + "distance", d.Distance);
        }
    }

    public static IEasingFunction Ease(string name) => name switch
    {
        "emphasized" => new CubicEase { EasingMode = EasingMode.EaseOut },
        "spring" => new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut },
        "linear" => new PowerEase { Power = 1 },
        _ => new QuadraticEase { EasingMode = EasingMode.EaseOut },
    };

    public static Duration Time(MotionKind k) => Reduced || !k.On ? new Duration(TimeSpan.Zero) : TimeSpan.FromMilliseconds(Math.Max(1, k.DurationMs / Math.Max(0.1, Speed)));

    private static TimeSpan Begin(MotionKind k, int index) => TimeSpan.FromMilliseconds((k.DelayMs + k.StaggerMs * index) / Math.Max(0.1, Speed));

    /// <summary>Fades and slides an element in. With reduced motion it simply appears. <paramref name="horizontal"/> slides from the right.</summary>
    public static void Enter(FrameworkElement element, string kind, int index = 0, bool horizontal = false)
    {
        var k = Get(kind);
        if (Reduced || !k.On) { element.Opacity = 1; return; }
        Played.Add(kind);
        var group = new TransformGroup();
        var translate = new TranslateTransform(horizontal ? k.Distance : 0, horizontal ? 0 : k.Distance);
        group.Children.Add(translate);
        ScaleTransform? scale = null;
        if (k.Scale != 1) { scale = new ScaleTransform(k.Scale, k.Scale); group.Children.Add(scale); element.RenderTransformOrigin = new Point(0.5, 0.5); }
        element.RenderTransform = group;
        element.Opacity = 0;
        var begin = Begin(k, index);
        var d = Time(k);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, d) { BeginTime = begin, EasingFunction = Ease(k.Easing), FillBehavior = FillBehavior.Stop, });
        element.Opacity = 1;
        translate.BeginAnimation(horizontal ? TranslateTransform.XProperty : TranslateTransform.YProperty, new DoubleAnimation(k.Distance, 0, d) { BeginTime = begin, EasingFunction = Ease(k.Easing), FillBehavior = FillBehavior.Stop });
        if (scale is not null)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(k.Scale, 1, d) { BeginTime = begin, EasingFunction = Ease(k.Easing), FillBehavior = FillBehavior.Stop });
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(k.Scale, 1, d) { BeginTime = begin, EasingFunction = Ease(k.Easing), FillBehavior = FillBehavior.Stop });
        }
    }

    /// <summary>Fades an element out, then runs <paramref name="then"/>. With motion off it runs at once.</summary>
    public static void Leave(FrameworkElement element, string kind, Action then)
    {
        var k = Get(kind);
        if (Reduced || !k.On) { then(); return; }
        Played.Add(kind);
        var fade = new DoubleAnimation(element.Opacity, 0, Time(k)) { EasingFunction = Ease(k.Easing) };
        fade.Completed += (_, _) => then();
        element.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    /// <summary>Slides an element from an offset to where it is, for example a switch thumb after the state changed.</summary>
    public static void Glide(FrameworkElement element, string kind, double fromX)
    {
        var k = Get(kind);
        if (Reduced || !k.On) return;
        Played.Add(kind);
        var t = new TranslateTransform(fromX, 0);
        element.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, Time(k)) { EasingFunction = Ease("spring") });
    }

    /// <summary>A single bright pulse on an element, such as a selected row or a value that just changed.</summary>
    public static void Flash(FrameworkElement element, string kind)
    {
        var k = Get(kind);
        if (Reduced || !k.On) return;
        Played.Add(kind);
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0.45, 1, Time(k)) { EasingFunction = Ease(k.Easing), FillBehavior = FillBehavior.Stop });
    }

    private static bool _hooked;

    /// <summary>Hooks tooltips, hover, press and focus for the whole application once.</summary>
    public static void HookGlobal()
    {
        if (_hooked) return;
        _hooked = true;
        EventManager.RegisterClassHandler(typeof(ToolTip), ToolTip.OpenedEvent, new RoutedEventHandler((s, _) => Enter((FrameworkElement)s, "tooltip")));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.MouseEnterEvent, new MouseEventHandler((s, _) => Lift((FrameworkElement)s, true)));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.MouseLeaveEvent, new MouseEventHandler((s, _) => Lift((FrameworkElement)s, false)));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, _) => Press((FrameworkElement)s, true)));
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Primitives.ButtonBase), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((s, _) => Press((FrameworkElement)s, false)));
        EventManager.RegisterClassHandler(typeof(Control), UIElement.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((s, e) => { if (s is Control c && e.NewFocus == c && InputManager.Current.MostRecentInputDevice is KeyboardDevice) Flash(c, "focus"); }));
    }

    private static ScaleTransform? OwnScale(FrameworkElement e)
    {
        if (e.RenderTransform is ScaleTransform own && !own.IsFrozen) return own;
        if (e.RenderTransform is null || e.RenderTransform.IsFrozen && e.RenderTransform.Value.IsIdentity)
        {
            var created = new ScaleTransform(1, 1);
            e.RenderTransformOrigin = new Point(0.5, 0.5);
            e.RenderTransform = created;
            return created;
        }
        return null;
    }

    private static void Scaled(FrameworkElement e, string kind, double to)
    {
        var k = Get(kind);
        if (Reduced || !k.On || !e.IsEnabled || OwnScale(e) is not { } s) return;
        Played.Add(kind);
        var d = Time(k);
        s.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, d) { EasingFunction = Ease(k.Easing) });
        s.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, d) { EasingFunction = Ease(k.Easing) });
    }

    private static void Lift(FrameworkElement e, bool on) => Scaled(e, "hover-lift", on ? Get("hover-lift").Scale : 1);

    private static void Press(FrameworkElement e, bool down) => Scaled(e, "press", down ? Get("press").Scale : e.IsMouseOver ? Get("hover-lift").Scale : 1);

    public static string Export() => System.Text.Json.JsonSerializer.Serialize(new { master = Master, speed = Speed, reduced = UserReduced, kinds = Kinds.Values });
}
