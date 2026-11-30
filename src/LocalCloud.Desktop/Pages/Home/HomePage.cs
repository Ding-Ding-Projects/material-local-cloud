using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shapes;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Home;

[Page("home", 10, "home.title", Icon = 0xe9b0)]
public sealed class HomePage : PageBase
{
    private WrapPanel _tileWrap = new();
    private Canvas _chart = new() { Height = 120, ClipToBounds = true };
    private StackPanel _recent = new();
    private TextBlock _summary = Ui.Muted("");
    private readonly List<DateTimeOffset> _times = new();
    private bool _refreshing;

    public override IReadOnlyDictionary<string, Str> Strings => HomeStrings.All;

    public override FrameworkElement Build()
    {
        _tileWrap = new WrapPanel(); _chart = new Canvas { Height = 120, ClipToBounds = true }; _recent = new StackPanel(); _summary = Ui.Muted("");
        var chartCard = Ui.Card(Ui.Column(8, Ui.Heading(Loc.T("home.chart")), _summary, _chart));
        _chart.SizeChanged += (_, _) => Draw();
        var recent = Ui.Card(Ui.Column(8, Ui.Heading(Loc.T("home.recent")), _recent));
        var services = Ui.Card(Ui.Column(8, Ui.Heading(Loc.T("home.services")), _tileWrap));
        var body = Ui.Column(16, services, chartCard, recent);
        Fill(null, null);
        Refresh();
        return Ui.PageFrame(Loc.T("home.title"), Loc.T("home.help"), body);
    }

    public override async void Refresh()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var engine = Context.Engine;
            if (engine.Client is null || engine.State != EngineState.Running) { Fill(null, null); return; }
            var health = await engine.Client.ControlAsync<JsonObject>("/health");
            var requests = await engine.Client.ControlAsync<JsonArray>("/requests?count=300");
            Fill(health, requests);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { Fill(null, null); }
        finally { _refreshing = false; }
    }

    private void Fill(JsonObject? health, JsonArray? requests)
    {
        _tileWrap.Children.Clear(); _recent.Children.Clear(); _times.Clear();
        if (health is null)
        {
            _tileWrap.Children.Add(Ui.Muted(Loc.T("home.stopped")));
            _recent.Children.Add(Ui.Muted(Loc.T("home.none")));
            _summary.Text = ""; Draw();
            return;
        }
        foreach (var s in health["services"]?.AsArray() ?? [])
        {
            var name = s?.GetValue<string>() ?? "";
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            Ui.Paint(dot, Shape.FillProperty, "Good");
            var label = Ui.Text(name, Tokens.Type.Body, "Tx", mono: true, wrap: false); label.Tag = "literal";
            var tile = Ui.Card(Ui.Row(dot, label), "S2", 12); tile.Margin = new Thickness(0, 0, 8, 8); tile.CornerRadius = Tokens.Sm;
            _tileWrap.Children.Add(tile);
        }
        var now = DateTimeOffset.Now;
        foreach (var r in requests ?? [])
            if (r is JsonObject o && o["time"]?.GetValue<DateTimeOffset>() is { } t) _times.Add(t);
        _summary.Text = Loc.T("home.perMin", _times.Count(t => now - t < TimeSpan.FromMinutes(1)));
        foreach (var r in (requests ?? []).Take(8))
        {
            var o = r!.AsObject();
            var line = $"{o["method"]} {o["service"]}:{o["operation"]}  {o["status"]}  {o["milliseconds"]?.GetValue<double>():0.0} ms";
            var t = Ui.Text(line, Tokens.Type.Label, "Dim", mono: true, wrap: false); t.Tag = "literal";
            _recent.Children.Add(t);
        }
        if (_recent.Children.Count == 0) _recent.Children.Add(Ui.Muted(Loc.T("home.none")));
        Draw();
    }

    private void Draw()
    {
        _chart.Children.Clear();
        var w = _chart.ActualWidth; var h = _chart.ActualHeight;
        if (w < 10) return;
        var buckets = new int[60]; var now = DateTimeOffset.Now;
        foreach (var t in _times) { var age = (int)(now - t).TotalSeconds; if (age is >= 0 and < 60) buckets[59 - age]++; }
        var max = Math.Max(1, buckets.Max());
        var step = w / 60;
        for (var i = 0; i < 60; i++)
        {
            var bh = buckets[i] == 0 ? 2 : Math.Max(4, h * buckets[i] / max);
            var bar = new Rectangle { Width = Math.Max(1, step - 2), Height = bh, RadiusX = 2, RadiusY = 2 };
            Ui.Paint(bar, Shape.FillProperty, buckets[i] == 0 ? "S4" : "Accent");
            Canvas.SetLeft(bar, i * step + 1); Canvas.SetTop(bar, h - bh);
            _chart.Children.Add(bar);
        }
    }
}
