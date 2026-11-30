using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Requests;

[Page("requests", 20, "req.title", Icon = 0xef6e)]
public sealed class RequestsPage : PageBase
{
    private ResourceTable<JsonObject> _table = null!;

    public override IReadOnlyDictionary<string, Str> Strings => RequestsStrings.All;

    private static string Cell(JsonObject o, string key) => o[key]?.ToString() ?? "";

    public override FrameworkElement Build()
    {
        Column<JsonObject>[] columns =
        [
            new("time", Loc.T("req.time"), o => o["time"]?.GetValue<DateTimeOffset>().ToLocalTime().ToString("HH:mm:ss") ?? "", 100, Mono: true, Sort: o => o["time"]?.GetValue<DateTimeOffset>() ?? default),
            new("service", Loc.T("req.service"), o => Cell(o, "service"), 110),
            new("operation", Loc.T("req.operation"), o => Cell(o, "operation"), 0, IsLink: true),
            new("status", Loc.T("req.status"), o => Cell(o, "status"), 90, Mono: true, Sort: o => o["status"]?.GetValue<int>() ?? 0),
            new("ms", Loc.T("req.ms"), o => $"{o["milliseconds"]?.GetValue<double>():0.0} ms", 100, Mono: true, Sort: o => o["milliseconds"]?.GetValue<double>() ?? 0),
            new("principal", Loc.T("req.principal"), o => Cell(o, "principal"), 160, Default: false),
        ];
        _table = new ResourceTable<JsonObject>(Loc.T("req.title"), columns, o => Cell(o, "id"), Context.Settings, "requests", Loc.T("req.filter"))
        {
            EmptyText = Loc.T("req.stopped"),
            OnRefresh = Refresh,
        };
        _table.ActiveChanged += o => { if (o is not null) Inspect(o); };
        Refresh();
        return Ui.PageFrame(Loc.T("req.title"), Loc.T("req.help"), _table, null, null, _table.RefreshButton());
    }

    public override async void Refresh()
    {
        var engine = Context.Engine;
        if (engine.Client is null || engine.State != EngineState.Running) { _table.SetItems([]); return; }
        try
        {
            var list = await engine.Client.ControlAsync<JsonArray>("/requests?count=500");
            _table.SetItems((list ?? []).OfType<JsonObject>());
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { _table.SetError(e.Message); }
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
