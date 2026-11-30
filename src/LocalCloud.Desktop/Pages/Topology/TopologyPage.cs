using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Topology;

/// <summary>A map of every resource and the relations between them, read from the engine, with a pulse on the services that just handled a request.</summary>
[Page("topology", 37, "topo.title", Icon = 0xe9e4)]
public sealed class TopologyPage : ConsolePage
{
    private TopoGraph _graph = new([], [], []);
    private bool _loaded;
    private string? _selected;
    private readonly HashSet<string> _hidden = [];
    private double _zoom = 1;
    private DateTime _lastGraph = DateTime.MinValue;
    private Border? _mapHost;
    private ResourceTable<TopoEdge>? _relations;
    private readonly Dictionary<string, Border> _pulses = [];
    private readonly Dictionary<string, int> _activity = [];
    private DateTimeOffset _seen = DateTimeOffset.MinValue;
    private readonly HashSet<string> _seenIds = [];
    private DateTime _quietFrom, _quietUntil;
    private TextBlock? _activityText;

    public override IReadOnlyDictionary<string, Str> Strings => TopologyStrings.All;
    protected override string DefaultSection => "map";
    protected override string ProductKey => "topo.title";
    protected override IReadOnlyList<NavGroup> Groups() => [new(Loc.T("topo.group"), [new("map", Loc.T("topo.nav.map"), _loaded ? _graph.Nodes.Count : null)])];

    private static string Brush(string service) => service switch { "s3" => "C2", "sqs" => "C1", "dynamodb" => "C3", "kms" => "Warn", "iam" => "Info", "logs" => "Good", _ => "Mut" };
    private static string ServiceName(string service) => service switch { "s3" => "S3", "sqs" => "SQS", "dynamodb" => "DynamoDB", "kms" => "KMS", "iam" => "IAM", "logs" => "Logs", _ => Loc.T("topo.external") };

    protected override FrameworkElement Section(string key)
    {
        _pulses.Clear();
        var map = _mapHost = new Border();
        var refresh = Ui.IconButton(0xe5d5, Loc.T("kit.refresh"), () => _ = LoadGraph());
        var relations = _relations = new ResourceTable<TopoEdge>(Loc.T("topo.relations"), RelationColumns(), e => e.From + ">" + e.To + ">" + e.Kind, Context.Settings, "topo.relations", Loc.T("topo.relations.filter")) { EmptyText = Loc.T("topo.relations.empty") };
        relations.SetItems(_graph.Edges);
        _activityText = Ui.Text("", Tokens.Type.Label, "Mut"); _activityText.Tag = "literal";

        var filters = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var s in TopologyOps.Services.Where(s => s != "external" || _graph.Nodes.Any(n => n.External)))
        {
            var service = s;
            var box = K.Check(ServiceName(s), !_hidden.Contains(s), on => { if (on) _hidden.Remove(service); else _hidden.Add(service); Draw(); });
            box.Margin = new Thickness(0, 0, 16, 0); box.Tag = "literal"; filters.Children.Add(box);
        }
        var zoom = Ui.Segments([("0.75", "75%"), ("1", "100%"), ("1.25", "125%"), ("1.5", "150%")], _zoom.ToString("0.##", CultureInfo.InvariantCulture), v => { _zoom = double.Parse(v, CultureInfo.InvariantCulture); Draw(); }, Loc.T("topo.zoom"));

        var body = new StackPanel
        {
            Children =
            {
                K.Field(Loc.T("topo.show"), filters), K.Field(Loc.T("topo.zoom"), zoom), _activityText, new Border { Height = 6 },
                Ui.Card(new ScrollViewer { Content = map, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, MaxHeight = 640 }, "S1", 8),
                new Border { Height = 16 }, Container.Create(Loc.T("topo.relations"), relations, Loc.T("topo.relations.help")),
            },
        };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
        timer.Tick += async (_, _) => await Pulse();
        body.Loaded += (_, _) => timer.Start();
        body.Unloaded += (_, _) => timer.Stop();
        OnReload(() => { if ((DateTime.UtcNow - _lastGraph).TotalSeconds > 12) _ = LoadGraph(true); });
        Draw();
        _ = LoadGraph(_loaded);
        return Frame(Loc.T("topo.nav.map"), Loc.T("topo.help"), body, null, () => Show(Loc.T("topo.title"), Ui.Text(Loc.T("topo.help"))), refresh);
    }

    private static IReadOnlyList<Column<TopoEdge>> RelationColumns() =>
    [
        new("from", Loc.T("topo.col.from"), e => e.From.Split(':', 2)[1], 0, IsLink: true), new("kind", Loc.T("topo.col.kind"), e => Loc.T("topo.kind." + e.Kind), 160, LiteralText: false),
        new("to", Loc.T("topo.col.to"), e => e.To.Split(':', 2)[1], 0, Mono: true),
    ];

    private async Task LoadGraph(bool quiet = false)
    {
        if (Client is null) { _graph = new([], [], []); _loaded = false; Draw(); _relations?.SetItems([]); return; }
        _quietFrom = DateTime.UtcNow;
        try
        {
            var graph = await TopologyOps.CollectAsync(Client);
            var changed = !_loaded || graph.Nodes.Count != _graph.Nodes.Count || graph.Edges.Count != _graph.Edges.Count || !graph.Nodes.SequenceEqual(_graph.Nodes);
            _graph = graph; _loaded = true; _lastGraph = DateTime.UtcNow;
            if (!quiet || changed) { Draw(); _relations?.SetItems(_graph.Edges); NavChanged?.Invoke(); }
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
        finally { _quietUntil = DateTime.UtcNow.AddMilliseconds(1500); }
    }

    // ---- drawing --------------------------------------------------------------------------------------------

    private void Draw()
    {
        if (_mapHost is null) return;
        _pulses.Clear();
        if (!_loaded && Client is not null) { _mapHost.Child = Ui.Muted(Loc.T("tbl.loading")); return; }
        if (_graph.Nodes.Count == 0) { _mapHost.Child = new StackPanel { Margin = new Thickness(16), Children = { Ui.Muted(Client is null ? Loc.T("kit.stopped") : Loc.T("topo.empty")) } }; return; }
        var (placed, width, height) = TopologyOps.Layout(_graph, _hidden);
        var canvas = new Canvas { Width = width, Height = height };
        var at = placed.ToDictionary(p => p.Node.Id);
        // Column titles.
        foreach (var service in TopologyOps.Services)
            if (placed.FirstOrDefault(p => p.Node.Service == service) is { } first)
            {
                var title = Ui.Text(ServiceName(service), Tokens.Type.Label, "Dim", FontWeights.Bold, wrap: false); title.Tag = "literal";
                Canvas.SetLeft(title, first.X); Canvas.SetTop(title, TopologyOps.Margin); canvas.Children.Add(title);
            }
        // Relations first, so nodes sit on top of them.
        foreach (var edge in _graph.Edges)
        {
            if (!at.TryGetValue(edge.From, out var a) || !at.TryGetValue(edge.To, out var b)) continue;
            var active = _selected is not null && (edge.From == _selected || edge.To == _selected);
            foreach (var shape in Connector(a, b, active, _selected is not null && !active)) canvas.Children.Add(shape);
        }
        foreach (var p in placed)
        {
            var node = p.Node;
            var selected = node.Id == _selected;
            var label = Ui.Text(node.Label, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); label.Tag = "literal";
            var detail = Ui.Text(node.Detail, Tokens.Type.Caption, "Mut", wrap: false); detail.Tag = "literal";
            var bar = Ui.Paint(new Border { Width = 5, CornerRadius = new CornerRadius(3, 0, 0, 3) }, Border.BackgroundProperty, Brush(node.Service));
            var text = new StackPanel { Margin = new Thickness(10, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center, Children = { label, detail } };
            var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch }; grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(text, 1); grid.Children.Add(bar); grid.Children.Add(text);
            var button = new Button { Content = grid, Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(0), Width = TopologyOps.NodeWidth, Height = TopologyOps.NodeHeight, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var card = new Border { Child = button, CornerRadius = Tokens.Sm, BorderThickness = new Thickness(selected ? 2 : 1), Width = TopologyOps.NodeWidth, Height = TopologyOps.NodeHeight, ClipToBounds = true };
            Ui.Paint(card, Border.BackgroundProperty, "S1"); Ui.Paint(card, Border.BorderBrushProperty, selected ? "Accent" : "Ln");
            AutomationProperties.SetName(button, $"{ServiceName(node.Service)}: {node.Label}"); button.Tag = "literal-name";
            button.Click += (_, _) => { _selected = node.Id; Draw(); Inspect(node); };
            Canvas.SetLeft(card, p.X); Canvas.SetTop(card, p.Y); canvas.Children.Add(card);
            // The pulse is a ring around the node that flashes when its service has just handled a request.
            var ring = new Border { Width = TopologyOps.NodeWidth + 8, Height = TopologyOps.NodeHeight + 8, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(3), Opacity = 0, IsHitTestVisible = false };
            Ui.Paint(ring, Border.BorderBrushProperty, Brush(node.Service));
            Canvas.SetLeft(ring, p.X - 4); Canvas.SetTop(ring, p.Y - 4); canvas.Children.Add(ring);
            _pulses[node.Id] = ring;
        }
        canvas.LayoutTransform = new ScaleTransform(_zoom, _zoom);
        AutomationProperties.SetName(canvas, Loc.T("topo.map"));
        _mapHost.Child = canvas;
    }

    private static IEnumerable<UIElement> Connector(Placed a, Placed b, bool active, bool dim)
    {
        var forward = b.X > a.X; var same = Math.Abs(b.X - a.X) < 1;
        var start = new Point(forward ? a.X + TopologyOps.NodeWidth : a.X, a.Y + TopologyOps.NodeHeight / 2);
        var end = new Point(same ? b.X + TopologyOps.NodeWidth : forward ? b.X : b.X + TopologyOps.NodeWidth, b.Y + TopologyOps.NodeHeight / 2);
        if (same) start = new Point(a.X + TopologyOps.NodeWidth, start.Y);
        var bend = same ? 60 : Math.Max(40, Math.Abs(end.X - start.X) / 2);
        var direction = same ? 1 : forward ? 1 : -1;
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new BezierSegment(new Point(start.X + bend * direction, start.Y), new Point(end.X + (same ? bend : -bend * direction), end.Y), end, true));
        var path = new System.Windows.Shapes.Path { Data = new PathGeometry([figure]), StrokeThickness = active ? 3 : 1.6, Opacity = dim ? 0.25 : 1, IsHitTestVisible = false };
        path.SetResourceReference(Shape.StrokeProperty, active ? "Accent" : "Ln2");
        var angle = Math.Atan2(end.Y - (same ? end.Y : start.Y), same ? -1 : (forward ? 1 : -1));
        var tip = end; var back = same ? 1 : forward ? -1 : 1;
        var arrow = new Polygon { Points = [tip, new Point(tip.X + back * 9, tip.Y - 5), new Point(tip.X + back * 9, tip.Y + 5)], Opacity = dim ? 0.25 : 1, IsHitTestVisible = false };
        _ = angle;
        arrow.SetResourceReference(Shape.FillProperty, active ? "Accent" : "Ln2");
        return [path, arrow];
    }

    private void Inspect(TopoNode node)
    {
        var related = _graph.Edges.Where(e => e.From == node.Id || e.To == node.Id).ToList();
        var panel = new StackPanel();
        var name = Ui.Heading(node.Label); name.Tag = "literal";
        panel.Children.Add(name); { var pill = Ui.Pill(ServiceName(node.Service), "S3", "Dim"); pill.Tag = "literal"; panel.Children.Add(pill); }
        panel.Children.Add(new Border { Height = 8 });
        if (node.Arn.Length > 0) panel.Children.Add(K.Copyable(Loc.T("kit.arn"), node.Arn, Context));
        var d = Ui.Text(node.Detail, Tokens.Type.Body, "Tx"); d.Tag = "literal"; panel.Children.Add(d);
        panel.Children.Add(new Border { Height = 12 });
        panel.Children.Add(Ui.Text(Loc.T("topo.related"), Tokens.Type.Body, "Tx", FontWeights.Medium));
        if (related.Count == 0) panel.Children.Add(Ui.Muted(Loc.T("topo.noRelated")));
        foreach (var e in related)
        {
            var outgoing = e.From == node.Id; var other = outgoing ? e.To : e.From;
            var line = Ui.Text((outgoing ? "→ " : "← ") + Loc.T("topo.kind." + e.Kind) + ": " + other.Split(':', 2)[1], Tokens.Type.Label, "Dim"); line.Margin = new Thickness(0, 4, 0, 0);
            panel.Children.Add(line);
        }
        var page = node.Service switch { "s3" => "s3", "sqs" => "sqs", "dynamodb" => "dynamodb", "kms" => "kms", "iam" => "iam", "logs" => "logs", _ => null };
        if (page is not null) { panel.Children.Add(new Border { Height = 12 }); panel.Children.Add(K.Buttons(Ui.Action(Loc.T("topo.open", ServiceName(node.Service)), () => Context.Open(page), "Filled", 0xe89e))); }
        Context.Inspect(panel);
    }

    // ---- the pulse ------------------------------------------------------------------------------------------

    private async Task Pulse()
    {
        if (Client is null) return;
        JsonArray? list;
        try { list = await Client.ControlAsync<JsonArray>("/requests?count=200"); }
        catch (Exception) { return; }
        if (list is null) return;
        var fresh = new List<JsonObject>();
        var first = _seen == DateTimeOffset.MinValue;
        foreach (var o in list.OfType<JsonObject>())
        {
            var id = o["id"]?.ToString() ?? ""; var time = o["time"]?.GetValue<DateTimeOffset>() ?? default;
            if (!_seenIds.Add(id)) continue;
            if (time > _seen) _seen = time;
            if (first) continue;
            // The console's own calls while it reads the map are not activity of the programs being watched.
            if (time.UtcDateTime >= _quietFrom.AddSeconds(-1) && time.UtcDateTime <= _quietUntil) continue;
            fresh.Add(o);
        }
        if (_seenIds.Count > 4000) _seenIds.Clear();
        var services = fresh.Select(o => TopologyOps.ServiceOf(o["service"]?.ToString() ?? "")).GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        foreach (var (service, count) in services) _activity[service] = _activity.GetValueOrDefault(service) + count;
        foreach (var node in _graph.Nodes.Where(n => services.ContainsKey(n.Service)))
            if (_pulses.TryGetValue(node.Id, out var ring)) Flash(ring);
        if (_activityText is not null) _activityText.Text = _activity.Count == 0 ? Loc.T("topo.activity.none") : Loc.T("topo.activity", string.Join(", ", _activity.OrderByDescending(a => a.Value).Select(a => $"{ServiceName(a.Key)} {a.Value}")));
    }

    private static void Flash(Border ring)
    {
        if (Motion.Reduced) { ring.Opacity = 1; ring.Dispatcher.BeginInvoke(async () => { await Task.Delay(700); ring.Opacity = 0; }); return; }
        ring.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(1300)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
    }
}
