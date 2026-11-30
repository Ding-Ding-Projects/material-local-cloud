using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Home;

/// <summary>One card of the Home page. It builds its card once per page build and updates it in place from <see cref="HomeData"/>.</summary>
public abstract class HomeWidget
{
    public abstract string Id { get; }
    public abstract string TitleKey { get; }
    /// <summary>Columns out of six.</summary>
    public virtual int Span => 2;
    public PageContext Context { get; set; } = null!;
    public abstract FrameworkElement Build();
    public abstract void Update(HomeData data);

    protected static Grid TitleRow(string title, FrameworkElement? right = null)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Ui.Heading(title));
        if (right is not null) { Grid.SetColumn(right, 1); g.Children.Add(right); }
        return g;
    }

    protected static TextBlock Literal(string text, double size = Tokens.Type.Body, string brush = "Tx", bool mono = true, FontWeight? weight = null)
    {
        var t = Ui.Text(text, size, brush, weight, mono: mono, wrap: false); t.Tag = "literal"; return t;
    }
}

/// <summary>The engine as a dark card: its real state, address, uptime, calls today and median answer, and the graphic.</summary>
public sealed class EngineWidget : HomeWidget
{
    private readonly EngineGraphic _graphic = new();
    private TextBlock _state = null!, _address = null!, _uptime = null!, _calls = null!, _median = null!;
    private Button _action = null!;
    private System.Windows.Shapes.Ellipse _dot = null!;
    private int _lastCalls = -1;

    public override string Id => "engine";
    public override string TitleKey => "home.w.engine";
    public override int Span => 4;

    public override FrameworkElement Build()
    {
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Ui.Text(Loc.T("home.w.engine"), Tokens.Type.Label, "GbDim", FontWeights.Medium, wrap: false));
        _dot = new System.Windows.Shapes.Ellipse { Width = 10, Height = 10, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Ui.Paint(_dot, Shape.FillProperty, "StageDim");
        _state = Ui.Text("", 28, "GbTx", FontWeights.Bold, wrap: false);
        left.Children.Add(Ui.Row(_dot, _state));
        _address = Literal("", Tokens.Type.Label, "GbDim"); _address.Margin = new Thickness(0, 4, 0, 14);
        left.Children.Add(_address);
        _uptime = Literal("", 18, "GbTx", false, FontWeights.Bold); _calls = Literal("", 18, "GbTx", false, FontWeights.Bold); _median = Literal("", 18, "GbTx", false, FontWeights.Bold);
        var stats = new WrapPanel();
        Stat(stats, _uptime, "home.uptime"); Stat(stats, _calls, "home.callsToday"); Stat(stats, _median, "home.median");
        left.Children.Add(stats);
        _action = Ui.Action(Loc.T("engine.start"), () => { }, "Tonal");
        _action.HorizontalAlignment = HorizontalAlignment.Left; _action.Margin = new Thickness(0, 14, 0, 0);
        left.Children.Add(_action);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 220 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star), MinWidth = 160 });
        grid.Children.Add(left); Grid.SetColumn(_graphic, 1); _graphic.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(_graphic);
        AutomationProperties.SetName(_graphic, Loc.T("home.graphic"));
        var card = Ui.Card(grid, "Gb", 22); card.CornerRadius = Tokens.Md;
        // The running dot breathes while the engine runs; reduced motion leaves it still.
        var k = Motion.Get("live-pulse");
        if (!Motion.Reduced && k.On) _dot.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0.35, Motion.Time(k)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = Motion.Ease("standard") });
        return card;
    }

    private void Stat(WrapPanel into, TextBlock value, string labelKey)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        p.Children.Add(value); p.Children.Add(Ui.Text(Loc.T(labelKey), Tokens.Type.Caption, "GbDim", wrap: false));
        into.Children.Add(p);
    }

    public override void Update(HomeData d)
    {
        var engine = Context.Engine;
        _graphic.State = d.State; _graphic.SetServices(d.Services);
        var (text, dot) = d.State switch
        {
            EngineState.Running => (Loc.T("home.running"), "StageGood"),
            EngineState.Starting => (Loc.T("home.waking"), "StageWarn"),
            EngineState.Stopping => (Loc.T("home.stopping"), "StageWarn"),
            EngineState.Failed => (Loc.T("home.failed"), "StageBad"),
            _ => (Loc.T("home.stoppedState"), "StageDim"),
        };
        _state.Text = text; Ui.Paint(_dot, Shape.FillProperty, dot);
        _address.Text = d.Endpoint is { } a ? "http://" + a : Loc.T("home.noAddress"); _address.Tag = d.Endpoint is null ? null : "literal";
        _uptime.Text = d.Uptime is { } u ? HomeData.Duration(u) : "-";
        _calls.Text = d.Running ? d.CallsToday.ToString("N0", CultureInfo.InvariantCulture) : "-";
        _median.Text = d.Running ? d.MedianMs.ToString("0", CultureInfo.InvariantCulture) + " ms" : "-";
        var running = d.State == EngineState.Running; var busy = d.State is EngineState.Starting or EngineState.Stopping;
        var label = running ? Loc.T("engine.stop") : Loc.T("engine.start");
        _action.Content = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_action, label);
        _action.IsEnabled = !busy;
        _action.Click -= OnAction; _action.Click += OnAction;
        // One packet for each call that arrived since the last refresh.
        if (d.Running)
        {
            if (_lastCalls >= 0) for (var i = 0; i < Math.Min(6, d.CallsToday - _lastCalls); i++) _graphic.Pulse(d.Requests.ElementAtOrDefault(i)?.Service.GetHashCode() ?? i);
            _lastCalls = d.CallsToday;
        }
        else _lastCalls = -1;
        _ = engine;
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        if (Context.Engine.State == EngineState.Running) _ = Context.Engine.StopAsync(); else _ = Context.Engine.StartAsync();
    }
}

/// <summary>Calls per second over the last minute.</summary>
public sealed class CallsWidget : HomeWidget
{
    private readonly LineChart _chart = new() { Unit = "calls" };
    private TextBlock _now = null!;
    public override string Id => "calls";
    public override string TitleKey => "home.w.calls";

    public override FrameworkElement Build()
    {
        _now = Literal("", Tokens.Type.Body, "Tx", false, FontWeights.Bold);
        var axis = new Grid();
        axis.ColumnDefinitions.Add(new ColumnDefinition()); axis.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        axis.Children.Add(Literal("-60 s", Tokens.Type.Caption, "Mut")); var end = Literal(Loc.T("home.nowWord"), Tokens.Type.Caption, "Mut", false); end.Tag = null; Grid.SetColumn(end, 1); axis.Children.Add(end);
        return Ui.Card(Ui.Column(4, TitleRow(Loc.T("home.w.calls"), _now), _chart, axis));
    }

    public override void Update(HomeData d)
    {
        _chart.SetValues(d.PerSecond);
        _now.Text = d.Running ? Loc.T("home.nowCalls", d.CallsLastSecond) : "";
    }
}

/// <summary>The services the person opened last, as links.</summary>
public sealed class RecentWidget : HomeWidget
{
    private readonly WrapPanel _panel = new();
    public override string Id => "recent";
    public override string TitleKey => "home.w.recent";

    public override FrameworkElement Build() => Ui.Card(Ui.Column(4, TitleRow(Loc.T("home.w.recent")), _panel));

    public override void Update(HomeData d)
    {
        _panel.Children.Clear();
        var ids = Context.Settings.GetList("recents").ToList();
        foreach (var f in ServiceCatalogue.DefaultFavourites) if (ids.Count < 6 && !ids.Contains(f)) ids.Add(f);
        var pages = PageRegistry.Discover().Select(p => p.Meta.Id).ToHashSet();
        foreach (var id in ids.Take(8))
        {
            var svc = ServiceCatalogue.All.FirstOrDefault(s => s.Id == id);
            if (svc is null) continue;
            var link = Ui.Link(svc.Name, () => { if (pages.Contains(id)) Context.Open(id); else Context.Notify(Loc.T("svc.pageSoon", svc.Name)); });
            link.Margin = new Thickness(0, 0, 16, 6); link.Tag = "literal";
            ((FrameworkElement)link.Content).Tag = "literal";
            _panel.Children.Add(link);
        }
        if (_panel.Children.Count == 0) _panel.Children.Add(Ui.Muted(Loc.T("home.noRecent")));
    }
}

/// <summary>Whether each service the engine reports answers, from the engine's own health call.</summary>
public sealed class HealthWidget : HomeWidget
{
    private readonly UniformGrid _grid = new() { Columns = 2 };
    private readonly Border _pill = new() { CornerRadius = Tokens.Pill, Padding = new Thickness(10, 3, 10, 3) };
    private readonly TextBlock _pillText = Ui.Text("", Tokens.Type.Caption, "Good", FontWeights.Medium, wrap: false);
    public override string Id => "health";
    public override string TitleKey => "home.w.health";

    public override FrameworkElement Build()
    {
        _pill.Child = _pillText; Ui.Paint(_pill, Border.BackgroundProperty, "GoodC");
        return Ui.Card(Ui.Column(4, TitleRow(Loc.T("home.w.health"), _pill), _grid));
    }

    public override void Update(HomeData d)
    {
        _grid.Children.Clear();
        var names = d.Running ? d.Services : ServiceCatalogue.All.Where(s => s.Engine).Select(s => s.Id).ToList();
        foreach (var n in names)
        {
            var row = new Grid { Margin = new Thickness(0, 4, 28, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Literal(n, Tokens.Type.Body, "Tx"));
            var status = StatusIndicator.Create(d.Running ? "good" : "stopped", d.Running ? Loc.T("home.ready") : Loc.T("home.stoppedState"));
            Grid.SetColumn(status, 1); row.Children.Add(status);
            _grid.Children.Add(row);
        }
        _pillText.Text = d.Running ? Loc.T("home.nReady", d.Services.Count) : Loc.T("home.stoppedState");
        Ui.Paint(_pill, Border.BackgroundProperty, d.Running ? "GoodC" : "S3"); Ui.Paint(_pillText, TextBlock.ForegroundProperty, d.Running ? "Good" : "Mut");
    }
}

/// <summary>What the engine has really used: data folder, calls and errors today, median answer. Always free.</summary>
public sealed class UsageWidget : HomeWidget
{
    private readonly StackPanel _rows = new();
    public override string Id => "usage";
    public override string TitleKey => "home.w.usage";

    public override FrameworkElement Build()
    {
        var pill = Ui.Pill(Loc.T("home.free"), "GoodC", "Good");
        return Ui.Card(Ui.Column(4, TitleRow(Loc.T("home.w.usage"), pill), _rows));
    }

    public override void Update(HomeData d)
    {
        _rows.Children.Clear();
        void Row(string labelKey, string value, double? fraction = null)
        {
            var g = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Ui.Text(Loc.T(labelKey), Tokens.Type.Body, "Tx", wrap: false));
            var v = Literal(value, Tokens.Type.Label, "Dim"); Grid.SetColumn(v, 1); g.Children.Add(v);
            _rows.Children.Add(g);
            if (fraction is { } f)
            {
                var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = Math.Clamp(f, 0.02, 1), Height = 6, Margin = new Thickness(0, 4, 0, 0) };
                AutomationProperties.SetName(bar, Loc.T(labelKey));
                Ui.Paint(bar, ProgressBar.ForegroundProperty, "Accent"); Ui.Paint(bar, ProgressBar.BackgroundProperty, "S3");
                _rows.Children.Add(bar);
            }
        }
        Row("home.storage", d.DiskBytes > 0 ? $"{HomeData.Size(d.DataBytes)} / {HomeData.Size(d.DiskBytes)}" : HomeData.Size(d.DataBytes), d.DiskBytes > 0 ? (double)d.DataBytes / d.DiskBytes : 0);
        Row("home.callsToday", d.Running ? d.CallsToday.ToString("N0", CultureInfo.InvariantCulture) : "-");
        Row("home.errorsToday", d.Running ? d.ErrorsToday.ToString("N0", CultureInfo.InvariantCulture) : "-");
        Row("home.median", d.Running ? d.MedianMs.ToString("0", CultureInfo.InvariantCulture) + " ms" : "-");
    }
}

/// <summary>The latest requests the engine answered, newest first.</summary>
public sealed class HappenedWidget : HomeWidget
{
    private readonly StackPanel _rows = new();
    public override string Id => "happened";
    public override string TitleKey => "home.w.happened";

    public override FrameworkElement Build()
    {
        var all = Ui.Link(Loc.T("home.allRequests"), () => Context.Open("requests"));
        return Ui.Card(Ui.Column(4, TitleRow(Loc.T("home.w.happened"), all), _rows));
    }

    public override void Update(HomeData d)
    {
        _rows.Children.Clear();
        foreach (var r in d.Requests.Take(7))
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            Ui.Paint(dot, Shape.FillProperty, r.Status >= 500 ? "Bad" : r.Status >= 400 ? "Warn" : "Good");
            g.Children.Add(dot);
            var text = Literal($"{r.Service}:{r.Operation}  {r.Status}", Tokens.Type.Label, "Tx"); text.Margin = new Thickness(0, 0, 8, 0); Grid.SetColumn(text, 1); g.Children.Add(text);
            var time = Literal(r.Time.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), Tokens.Type.Caption, "Mut"); Grid.SetColumn(time, 2); g.Children.Add(time);
            AutomationProperties.SetName(g, $"{r.Service} {r.Operation} {r.Status}"); g.Tag = "literal-name";
            _rows.Children.Add(g);
        }
        if (_rows.Children.Count == 0) _rows.Children.Add(Ui.Muted(d.Running ? Loc.T("home.none") : Loc.T("home.stopped")));
    }
}
