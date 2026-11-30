using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>One stop on the tour. The target is found by accessible name, so it follows the real control in every language.</summary>
public sealed record TourStep(string Id, string TargetKey, string? PageId = null);

public enum TourStatus { NotStarted, Running, Skipped, Finished }

/// <summary>The tour's state as data: where it is, what skip, resume and replay do. Nothing here draws.</summary>
public sealed class TourState
{
    public IReadOnlyList<TourStep> Steps { get; }
    public int Index { get; private set; }
    public TourStatus Status { get; private set; } = TourStatus.NotStarted;
    public TourState(IReadOnlyList<TourStep> steps) { Steps = steps; }

    public TourStep? Current => Status == TourStatus.Running ? Steps[Index] : null;
    public bool Next() { if (Status != TourStatus.Running) return false; if (Index + 1 >= Steps.Count) { Status = TourStatus.Finished; return false; } Index++; return true; }
    public bool Back() { if (Status != TourStatus.Running || Index == 0) return false; Index--; return true; }
    public void Skip() { if (Status == TourStatus.Running) Status = TourStatus.Skipped; }
    /// <summary>Continues where the person left off; a finished or never-started tour begins at the start.</summary>
    public void Resume(int savedIndex) { Index = Math.Clamp(savedIndex, 0, Steps.Count - 1); Status = TourStatus.Running; }
    public void Replay() { Index = 0; Status = TourStatus.Running; }
    public bool CanResume => Status == TourStatus.Skipped && Index > 0;
}

public static class TourSteps
{
    public static readonly IReadOnlyList<TourStep> All =
    [
        new("rail", "tour.t.rail", "home"),
        new("search", "tour.t.search"),
        new("palette", "tour.t.palette"),
        new("bell", "tour.t.bell"),
        new("settings", "tour.t.settings"),
        new("context", "tour.t.context", "context-menus"),
        new("locks", "tour.t.locks", "locks"),
        new("modes", "tour.t.modes", "adhd"),
        new("authenticator", "tour.t.authenticator", "authenticator"),
        new("history", "tour.t.history", "history"),
    ];

    /// <summary>The accessible name of the real control each step points at, or null when the step is a centred note.</summary>
    public static string? TargetName(TourStep step) => step.Id switch
    {
        "rail" => Loc.T("home.title"),
        "search" or "palette" => Loc.T("bar.search"),
        "bell" => Loc.T("notif.title"),
        "settings" => Loc.T("bar.settings"),
        "locks" => Loc.T("lock.page"),
        "modes" => Loc.T("adhd.page"),
        "authenticator" => Loc.T("auth.page"),
        "history" => Loc.T("hist.page"),
        "context" => Loc.T("ctx.page"),
        _ => null
    };
}

/// <summary>Draws the tour: a dim veil with a hole over the real control, and a card beside it with Back, Next and Skip.</summary>
[FeatureAttach(75)]
public static class TourFeature
{
    private static PageContext? _ctx;
    private static Canvas? _veil;
    private static Border? _card;
    public static TourState State { get; private set; } = new(TourSteps.All);
    public static event Action? Changed;

    public static void Attach(PageContext context)
    {
        _ctx = context;
        State = new TourState(TourSteps.All);
        var s = context.Settings;
        PaletteRegistry.Add("cmd.tour.start", "tour.cmd.start", "palette.group.command", 0xe887, () => Start(false));
        PaletteRegistry.Add("cmd.tour.replay", "tour.cmd.replay", "palette.group.command", 0xe887, () => Start(true));
        PaletteRegistry.AddSetting(context, "tour", "tour.page", "tour");
        if (FeatureRuntime.Layer is { } layer)
        {
            _veil = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            _card = new Border { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            layer.Children.Add(_veil); layer.Children.Add(_card);
        }
        FeatureRuntime.OnKey(e => { if (State.Status == TourStatus.Running && e.Key == Key.Escape) { Skip(); return true; } return false; });
        if (!s.GetBool("tour.offered", false) && !s.IsFirstRun)
        {
            s.Set("tour.offered", true);
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => NotificationHub.Post(Loc.T("tour.offer"), "info", "tour"));
        }
    }

    /// <summary>Starts the tour: from the saved step when one was left, or from the start when replaying.</summary>
    public static void Start(bool replay)
    {
        if (_ctx is null) return;
        var saved = _ctx.Settings.GetInt("tour.step", 0);
        if (replay || saved <= 0 || saved >= TourSteps.All.Count) State.Replay(); else State.Resume(saved);
        Show();
    }

    public static void Next() { if (!State.Next()) Finish(); else Show(); }
    public static void Back() { if (State.Back()) Show(); }

    public static void Skip()
    {
        State.Skip();
        _ctx?.Settings.Set("tour.step", State.Index);
        Hide(); Changed?.Invoke();
    }

    private static void Finish()
    {
        _ctx?.Settings.Set("tour.done", true); _ctx?.Settings.Set("tour.step", 0);
        Hide(); Changed?.Invoke();
        _ctx?.Notify(Loc.T("tour.finished"), "good");
    }

    private static void Hide()
    {
        if (_veil is not null) _veil.Visibility = Visibility.Collapsed;
        if (_card is not null) _card.Visibility = Visibility.Collapsed;
    }

    /// <summary>Finds the visible element with this accessible name (a prefix match, so a count suffix does not matter).</summary>
    public static FrameworkElement? Find(string name)
    {
        if (FeatureRuntime.Window?.Content is not DependencyObject root) return null;
        FrameworkElement? best = null;
        void Walk(DependencyObject n)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(n) && best is null; i++)
            {
                var c = VisualTreeHelper.GetChild(n, i);
                if (c is FrameworkElement f && f != FeatureRuntime.Layer && f.ActualWidth > 4 && f.IsVisible && AutomationProperties.GetName(f) is { Length: > 0 } nm && nm.StartsWith(name, StringComparison.Ordinal) && f is Control or Panel) best = f;
                if (best is null) Walk(c);
            }
        }
        Walk(root);
        return best;
    }

    public static void Show()
    {
        if (_ctx is null || State.Current is not { } step) return;
        _ctx.Settings.Set("tour.step", State.Index);
        if (step.PageId is { } page) _ctx.Open(page);
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => Draw(step));
    }

    private static void Draw(TourStep step)
    {
        if (_veil is null || _card is null || FeatureRuntime.Layer is not { } layer) return;
        var name = TourSteps.TargetName(step);
        var target = name is null ? null : Find(name);
        Rect? hole = null;
        if (target is not null) { try { hole = target.TransformToAncestor((Visual)FeatureRuntime.Window!.Content).TransformBounds(new Rect(0, 0, target.ActualWidth, target.ActualHeight)); hole = Rect.Inflate(hole.Value, 4, 4); } catch (InvalidOperationException) { } }
        _veil.Children.Clear();
        void Band(double x, double y, double w, double h)
        {
            if (w <= 0 || h <= 0) return;
            var r = new Border { Width = w, Height = h, Background = new SolidColorBrush(Color.FromArgb(0x88, 0, 0, 0)), IsHitTestVisible = false };
            Canvas.SetLeft(r, x); Canvas.SetTop(r, y); _veil.Children.Add(r);
        }
        if (hole is { } hl)
        {
            Band(0, 0, layer.ActualWidth, hl.Top); Band(0, hl.Bottom, layer.ActualWidth, layer.ActualHeight - hl.Bottom);
            Band(0, hl.Top, hl.Left, hl.Height); Band(hl.Right, hl.Top, layer.ActualWidth - hl.Right, hl.Height);
            var ring = new Border { Width = hl.Width, Height = hl.Height, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8), IsHitTestVisible = false };
            Ui.Paint(ring, Border.BorderBrushProperty, "Accent"); Canvas.SetLeft(ring, hl.Left); Canvas.SetTop(ring, hl.Top); _veil.Children.Add(ring);
        }
        _veil.Visibility = Visibility.Visible;

        var title = Ui.Heading(Loc.T("tour.title." + step.Id));
        var text = Ui.Text(Loc.T("tour.body." + step.Id)); text.MaxWidth = 340;
        UIElement note = hole is null && name is not null ? Ui.Muted(Loc.T("tour.notFound")) : new Border();
        var progress = Ui.Muted(Loc.T("tour.progress", State.Index + 1, State.Steps.Count));
        var next = Ui.Action(State.Index + 1 >= State.Steps.Count ? Loc.T("tour.finish") : Loc.T("tour.next"), Next, "Filled");
        var back = Ui.Action(Loc.T("tour.back"), Back, "Tonal"); back.IsEnabled = State.Index > 0;
        var skip = Ui.Action(Loc.T("tour.skip"), Skip, "Quiet");
        var body = Ui.Column(8, progress, title, text, note, Ui.Row(back, new Border { Width = 6 }, next, new Border { Width = 6 }, skip));
        var card = Ui.Card(body, "S1", 16); card.Width = 380; card.CornerRadius = Tokens.Md;
        AutomationProperties.SetName(card, Loc.T("tour.title." + step.Id));
        _card.Child = card; _card.Visibility = Visibility.Visible;
        double left = 24, top = 120;
        if (hole is { } h2)
        {
            left = Math.Clamp(h2.Left, 12, Math.Max(12, layer.ActualWidth - 400));
            top = h2.Bottom + 12 + 220 < layer.ActualHeight ? h2.Bottom + 12 : Math.Max(12, h2.Top - 232);
        }
        else { left = Math.Max(12, (layer.ActualWidth - 380) / 2); top = Math.Max(12, (layer.ActualHeight - 240) / 2); }
        _card.Margin = new Thickness(left, top, 0, 0);
        Motion.Enter(card, "dialog");
        next.Focus();
        Changed?.Invoke();
    }
}
