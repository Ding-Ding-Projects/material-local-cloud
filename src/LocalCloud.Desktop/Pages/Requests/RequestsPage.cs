using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Requests;

[Page("requests", 20, "req.title", Icon = 0xef6e)]
public sealed class RequestsPage : PageBase
{
    private SearchBox _search = null!;
    private StackPanel _rows = new();
    private TextBlock _count = Ui.Muted("");
    private List<JsonObject> _all = [];
    private string? _selected;
    private static readonly double[] Widths = [90, 90, 200, 70, 80];

    public override IReadOnlyDictionary<string, Str> Strings => RequestsStrings.All;

    public override FrameworkElement Build()
    {
        _rows = new StackPanel(); _count = Ui.Muted("");
        _search = new SearchBox(Loc.T("req.filter"), Loc.T("req.filter"));
        _search.Changed += Render;
        var header = new Grid();
        string[] keys = ["req.time", "req.service", "req.operation", "req.status", "req.ms"];
        foreach (var w in Widths) header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < keys.Length; i++) { var t = Ui.Text(Loc.T(keys[i]), Tokens.Type.Caption, "Mut", FontWeights.Medium, wrap: false); Grid.SetColumn(t, i); header.Children.Add(t); }
        var refresh = Ui.Action(Loc.T("req.refresh"), Refresh, "Tonal", 0xe5d5);
        var body = Ui.Column(12, Ui.Row(refresh), _search, _count, Ui.Card(Ui.Column(6, header, _rows), "S1", 12));
        Render();
        Refresh();
        return Ui.PageFrame(Loc.T("req.title"), Loc.T("req.help"), body);
    }

    public override async void Refresh()
    {
        var engine = Context.Engine;
        if (engine.Client is null || engine.State != EngineState.Running) { _all = []; Render(); return; }
        try
        {
            var list = await engine.Client.ControlAsync<JsonArray>("/requests?count=500");
            _all = (list ?? []).OfType<JsonObject>().ToList();
            Render();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }
    }

    private void Render()
    {
        _rows.Children.Clear();
        var shown = _all.Where(o => _search.Matches($"{o["service"]} {o["operation"]} {o["status"]} {o["principal"]}")).Take(200).ToList();
        _count.Text = Loc.T("req.count", shown.Count);
        if (_all.Count == 0) { _rows.Children.Add(Ui.Muted(Loc.T("req.stopped"))); return; }
        if (shown.Count == 0) { _rows.Children.Add(Ui.Muted(Loc.T("req.empty"))); return; }
        var i = 0;
        foreach (var o in shown)
        {
            var id = o["id"]?.GetValue<string>() ?? "";
            var row = new Grid();
            foreach (var w in Widths) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            string[] cells = [o["time"]?.GetValue<DateTimeOffset>().ToLocalTime().ToString("HH:mm:ss") ?? "", o["service"]?.ToString() ?? "", o["operation"]?.ToString() ?? "", o["status"]?.ToString() ?? "", $"{o["milliseconds"]?.GetValue<double>():0.0} ms"];
            for (var c = 0; c < cells.Length; c++)
            {
                var bad = c == 3 && int.TryParse(cells[3], out var s) && s >= 400;
                var t = Ui.Text(cells[c], Tokens.Type.Label, bad ? "Bad" : "Dim", mono: true, wrap: false); t.Tag = "literal";
                Grid.SetColumn(t, c); row.Children.Add(t);
            }
            var b = new ToggleButton { Content = row, Style = (Style)Application.Current.FindResource("Choice"), IsChecked = id == _selected, MinHeight = 32 };
            System.Windows.Automation.AutomationProperties.SetName(b, $"{cells[1]} {cells[2]} {cells[3]}");
            var captured = o;
            b.Click += (_, _) => { _selected = id; Inspect(captured); Render(); };
            _rows.Children.Add(b);
            Motion.Enter(b, "list-stagger", Math.Min(i++, 12));
        }
    }

    private void Inspect(JsonObject o)
    {
        var panel = new StackPanel();
        void Pair(string key, string? value)
        {
            panel.Children.Add(Ui.Muted(Loc.T(key)));
            var t = Ui.Text(value ?? "-", Tokens.Type.Body, "Tx", mono: true); t.Tag = "literal"; t.Margin = new Thickness(0, 0, 0, 10);
            panel.Children.Add(t);
        }
        Pair("req.service", o["service"]?.ToString()); Pair("req.operation", o["operation"]?.ToString()); Pair("req.status", o["status"]?.ToString());
        Pair("req.ms", o["milliseconds"]?.ToString()); Pair("req.principal", o["principal"]?.ToString()); Pair("req.error", o["errorCode"]?.ToString());
        Pair("req.auth", string.Join(", ", (o["authorization"]?.AsArray() ?? []).Select(x => x?.ToString())));
        Context.Inspect(panel);
    }
}
