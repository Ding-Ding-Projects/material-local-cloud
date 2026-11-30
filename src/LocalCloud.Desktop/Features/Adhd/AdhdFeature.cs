using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.Windows.Shapes.Path;
using Shape = System.Windows.Shapes.Shape;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// Draws the attention modes over the window: a focus veil that dims everything except the workspace (and never blocks input),
/// a plain time line, the one next action and a gentle prompt for work that has sat untouched. Low stimulation reduces motion,
/// sounds and toasts through the same single decision.
/// </summary>
[FeatureAttach(50)]
public static class AdhdFeature
{
    private static readonly DateTime Opened = DateTime.Now;
    private static DateTime _lastInput = DateTime.Now, _lastChange = DateTime.Now;
    private static PageContext? _ctx;
    private static StackPanel? _hud, _dock;
    private static Border? _exit;
    public static Canvas? _veil;

    public static void Attach(PageContext context)
    {
        _ctx = context;
        var s = context.Settings;
        InputManager.Current.PreProcessInput += (_, e) => { if (e.StagingItem.Input is KeyEventArgs or MouseButtonEventArgs) _lastInput = DateTime.Now; };
        s.Changed += key => { _lastChange = DateTime.Now; Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Refresh); };
        Loc.Changed += () => Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, Refresh);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        timer.Tick += (_, _) => Refresh(); timer.Start();
        foreach (var id in AdhdModes.Ids) PaletteRegistry.Add("cmd.adhd." + id, "adhd.toggle." + id, "palette.group.command", 0xe8f4, () => s.Set(AdhdModes.Key(id), !AdhdModes.On(s, id)), id == "focus" ? "Ctrl+Alt+F" : null);
        PaletteRegistry.AddSetting(context, "adhd", "adhd.page", "adhd");
        if (FeatureRuntime.Layer is { } layer)
        {
            _veil = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            _hud = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 52, 16, 0) };
            _dock = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(250, 0, 0, 40), MaxWidth = 460 };
            _exit = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            layer.Children.Add(_veil); layer.Children.Add(_hud); layer.Children.Add(_dock); layer.Children.Add(_exit);
            layer.SizeChanged += (_, _) => Refresh();
        }
        Refresh();
    }

    private static string Dur(TimeSpan span)
    {
        var (h, m) = AdhdModes.Split(span);
        return h > 0 ? Loc.T("adhd.hm", h, m) : m > 0 ? Loc.T("adhd.m", m) : Loc.T("adhd.lt");
    }

    /// <summary>The rectangle of the workspace inside the window root, found from the shell's layout. Null when the layout is not recognised.</summary>
    public static Rect? WorkspaceBounds()
    {
        try
        {
            if (FeatureRuntime.Window?.Content is not Grid root || root.Children.Count == 0 || root.Children[0] is not Grid body) return null;
            var middle = body.Children.OfType<Grid>().FirstOrDefault(g => g.ColumnDefinitions.Count == 3);
            if (middle is null || middle.Children.Count < 2 || middle.Children[1] is not FrameworkElement host || host.ActualWidth < 10) return null;
            return host.TransformToAncestor(root).TransformBounds(new Rect(0, 0, host.ActualWidth, host.ActualHeight));
        }
        catch (InvalidOperationException) { return null; }
    }

    public static void Refresh()
    {
        if (_ctx is null) return;
        var s = _ctx.Settings;
        var state = AdhdModes.Resolve(s);
        if (state.Low) Motion.UserReduced = true;
        if (_veil is not null && FeatureRuntime.Layer is { } layer)
        {
            var bounds = WorkspaceBounds();
            if (state.Focus && bounds is { } b && layer.ActualWidth > 0)
            {
                _veil.Children.Clear();
                void Band(double x, double y, double w, double h)
                {
                    if (w <= 0 || h <= 0) return;
                    var r = new Border { Width = w, Height = h, IsHitTestVisible = false }; r.Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0));
                    Canvas.SetLeft(r, x); Canvas.SetTop(r, y); _veil.Children.Add(r);
                }
                Band(0, 0, layer.ActualWidth, b.Top); Band(0, b.Bottom, layer.ActualWidth, layer.ActualHeight - b.Bottom);
                Band(0, b.Top, b.Left, b.Height); Band(b.Right, b.Top, layer.ActualWidth - b.Right, b.Height);
                _veil.Visibility = Visibility.Visible;
            }
            else _veil.Visibility = Visibility.Collapsed;
        }
        if (_exit is not null)
        {
            _exit.Visibility = state.Focus ? Visibility.Visible : Visibility.Collapsed;
            if (state.Focus) _exit.Child = Chip(Ui.Row(Ui.Text(Loc.T("adhd.focus.on"), Tokens.Type.Label, "Tx", wrap: false), new Border { Width = 12 }, Ui.Action(Loc.T("adhd.focus.exit"), () => s.Set(AdhdModes.Key("focus"), false), "Tonal", null, Loc.T("adhd.focus.exit"))));
        }
        if (_hud is not null)
        {
            _hud.Children.Clear();
            if (state.Time)
            {
                var now = DateTime.Now;
                var line = Loc.T("adhd.time.line", AdhdModes.Clock(now), Dur(now - Opened), Dur(now - (_lastInput > _lastChange ? _lastInput : _lastChange)));
                var chip = Chip(Ui.Text(line, Tokens.Type.Label, "Tx", wrap: true)); chip.Tag = "literal-ok";
                AutomationProperties.SetName(chip, line);
                _hud.Children.Add(chip);
            }
        }
        if (_dock is not null && !_dock.IsKeyboardFocusWithin)
        {
            _dock.Children.Clear();
            if (state.One) _dock.Children.Add(OneThing(s));
            var snooze = AdhdModes.SnoozeUntil(s);
            if (AdhdModes.MomentumDue(state.Momentum, DateTime.Now, _lastInput, s.GetInt("adhd.momentum.minutes", 20), snooze)) _dock.Children.Add(MomentumChip(s));
        }
    }

    private static Border Chip(UIElement child)
    {
        var b = Ui.Card(child, "S1", 10); b.CornerRadius = Tokens.Md; b.Margin = new Thickness(0, 6, 0, 0); b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    private static Border OneThing(Settings s)
    {
        var text = AdhdModes.CleanAction(s.GetString("adhd.one.text", ""));
        if (text.Length > 0)
        {
            var line = Ui.Text(Loc.T("adhd.one.next", text), Tokens.Type.Body, "Tx", FontWeights.Medium); line.Tag = "literal";
            var chip = Chip(Ui.Row(line, new Border { Width = 10 }, Ui.Action(Loc.T("adhd.one.done"), () => s.Set("adhd.one.text", ""), "Tonal", 0xe877, Loc.T("adhd.one.done"))));
            AutomationProperties.SetName(chip, Loc.T("adhd.one.next", text));
            return chip;
        }
        var box = Ui.Input("", Loc.T("adhd.one.ask")); box.Width = 240; box.MaxLength = 140;
        void Commit() { if (box.Text.Trim().Length > 0) s.Set("adhd.one.text", AdhdModes.CleanAction(box.Text)); }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };
        return Chip(Ui.Row(box, new Border { Width = 8 }, Ui.Action(Loc.T("adhd.one.set"), Commit, "Filled", null, Loc.T("adhd.one.set"))));
    }

    private static Border MomentumChip(Settings s)
    {
        var minutes = (int)(DateTime.Now - _lastInput).TotalMinutes;
        void Snooze(TimeSpan span) { s.Set("adhd.momentum.snooze", (span == TimeSpan.MaxValue ? DateTime.Today.AddDays(1) : DateTime.Now + span).ToString("o", CultureInfo.InvariantCulture)); _lastInput = DateTime.Now; }
        var row = Ui.Column(8, Ui.Text(Loc.T("adhd.momentum.line", minutes), Tokens.Type.Body, "Tx"),
            new WrapPanel { Children = { Ui.Action(Loc.T("adhd.momentum.hour"), () => Snooze(TimeSpan.FromHours(1)), "Tonal"), new Border { Width = 6 }, Ui.Action(Loc.T("adhd.momentum.today"), () => Snooze(TimeSpan.MaxValue), "Tonal"), new Border { Width = 6 }, Ui.Action(Loc.T("adhd.momentum.dismiss"), () => { _lastInput = DateTime.Now; Refresh(); }, "Quiet") } });
        return Chip(row);
    }
}
