using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.CloudWatch;

public sealed partial class CloudWatchPage
{
    private ListView<DashboardInfo>? _dashboards;
    private string _dashTab = "preview";

    private FrameworkElement DashboardsSection()
    {
        Column<DashboardInfo>[] columns =
        [
            new("name", Loc.T("cw.col.dashboard"), d => d.Name, 0, IsLink: true),
            new("size", Loc.T("cw.col.size"), d => K.Bytes(d.Size), 110, Mono: true, Sort: d => d.Size),
            new("modified", Loc.T("cw.col.modified"), d => K.Time(d.Modified), 170, Mono: true, Sort: d => d.Modified),
        ];
        _dashboards = new ListView<DashboardInfo>(this, Loc.T("cw.nav.dashboards"), columns, d => d.Name, "cw.dashboards", Loc.T("cw.dash.filter"), Loc.T("cw.dash.empty"), () => Ops.DashboardsAsync(), DashboardDetails);
        _dashboards.Table.EmptyAction = (Loc.T("cw.dash.create"), CreateDashboard);
        var table = _dashboards.Table;
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteDashboards(s)));
        OnReload(() => _ = _dashboards.ReloadAsync(true));
        _ = _dashboards.ReloadAsync(false);
        var create = Ui.Action(Loc.T("cw.dash.create"), CreateDashboard, "Filled", 0xe145);
        return Frame(Loc.T("cw.nav.dashboards"), Loc.T("cw.dash.help"), _dashboards.Split, null, () => Show(Loc.T("cw.title"), Ui.Text(Loc.T("cw.dash.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private void CreateDashboard()
    {
        var name = K.Line("", Loc.T("cw.col.dashboard")); name.MinWidth = 320;
        Form(Loc.T("cw.dash.create"), new StackPanel { Children = { K.InfoCard(Loc.T("cw.dash.create"), Loc.T("cw.dash.create.info")), K.Field(Loc.T("cw.col.dashboard"), name, Loc.T("cw.dash.nameHint")) } }, Loc.T("kit.create"), async () =>
        {
            var n = name.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, "^[a-zA-Z0-9_-]{1,255}$")) return Loc.T("cw.dash.nameBad");
            await Ops.PutDashboardAsync(n, "{\"widgets\":[]}");
            Say("good", Loc.T("cw.dash.created", n));
            _ = SelectDashboard(n);
            return null;
        });
    }

    private async Task SelectDashboard(string name)
    {
        if (_dashboards is null) return;
        await _dashboards.ReloadAsync(false);
        _dashboards.Table.Activate(name);
    }

    private async Task DeleteDashboards(IReadOnlyList<DashboardInfo> selected)
    {
        var facts = selected.Select(d => (Loc.T("cw.col.dashboard"), d.Name)).ToList();
        var ok = await Destroy(Loc.T("cw.dash.confirm", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("cw.dash.confirmWarn"), facts, () => Ops.DeleteDashboardsAsync(selected.Select(d => d.Name)));
        if (ok) { Say("good", Loc.T("cw.dash.deleted", string.Join(", ", selected.Select(d => d.Name)))); await _dashboards!.ReloadAsync(false); }
    }

    // ---- widgets --------------------------------------------------------------------------------------------

    public static JsonObject MetricWidget(string title, MetricRef metric, string stat, int period, int x, int y)
    {
        var line = new JsonArray { metric.Namespace, metric.Name };
        foreach (var (n, v) in metric.Dimensions) { line.Add(n); line.Add(v); }
        return new JsonObject
        {
            ["type"] = "metric", ["x"] = x, ["y"] = y, ["width"] = 12, ["height"] = 6,
            ["properties"] = new JsonObject { ["title"] = title, ["metrics"] = new JsonArray(line), ["stat"] = stat, ["period"] = period, ["view"] = "timeSeries" },
        };
    }

    /// <summary>Adds a widget below the existing ones and returns the new body, or null when the body is not a dashboard.</summary>
    public static string? AppendWidget(string body, JsonObject widgetAt0)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject root) return null;
            var widgets = root["widgets"] as JsonArray ?? [];
            var y = widgets.OfType<JsonObject>().Select(w => (int)(w["y"]?.GetValue<double>() ?? 0) + (int)(w["height"]?.GetValue<double>() ?? 0)).DefaultIfEmpty(0).Max();
            widgetAt0["y"] = y;
            widgets.Add(widgetAt0);
            root["widgets"] = widgets;
            return root.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }

    private async void AddToDashboard(MetricRef metric)
    {
        if (Client is null) { Say("warn", Loc.T("kit.stopped")); return; }
        List<DashboardInfo> list;
        try { list = await Ops.DashboardsAsync(); }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); return; }
        var existing = new Drop(list.Select(d => (d.Name, d.Name)).Prepend(("", Loc.T("cw.widget.new"))).ToList(), list.FirstOrDefault()?.Name ?? "", Loc.T("cw.col.dashboard"), literal: true, minWidth: 280);
        var fresh = K.Line(metric.Namespace.Replace('/', '-').Replace(':', '-') + "-" + metric.Name, Loc.T("cw.widget.newName")); fresh.MinWidth = 280;
        var title = K.Line(metric.Name, Loc.T("cw.widget.title")); title.MinWidth = 280;
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("cw.act.widget"), Loc.T("cw.widget.info")), K.Field(Loc.T("cw.col.dashboard"), existing), K.Field(Loc.T("cw.widget.newName"), fresh), K.Field(Loc.T("cw.widget.title"), title) } };
        Form(Loc.T("cw.act.widget"), body, Loc.T("kit.add"), async () =>
        {
            var name = existing.Value.Length > 0 ? existing.Value : fresh.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-zA-Z0-9_-]{1,255}$")) return Loc.T("cw.dash.nameBad");
            var current = existing.Value.Length > 0 ? await Ops.DashboardBodyAsync(name) : "{\"widgets\":[]}";
            var next = AppendWidget(current, MetricWidget(title.Text.Trim().Length == 0 ? metric.Name : title.Text.Trim(), metric, _stat, _period, 0, 0));
            if (next is null) return Loc.T("cw.widget.bad");
            await Ops.PutDashboardAsync(name, next);
            Say("good", Loc.T("cw.widget.added", name));
            return null;
        });
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement DashboardDetails(DashboardInfo dashboard)
    {
        var title = Ui.Heading(dashboard.Name); title.Tag = "literal";
        var host = new ContentControl();
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { title, host } };
        host.Content = Ui.Muted(Loc.T("cw.dash.loading"));
        root.Loaded += async (_, _) =>
        {
            try { host.Content = DashboardBody(dashboard, await Ops.DashboardBodyAsync(dashboard.Name)); }
            catch (Exception e) when (e is not OperationCanceledException) { host.Content = K.Notice("bad", Describe(e)); }
        };
        return Ui.Scroll(root);
    }

    private FrameworkElement DashboardBody(DashboardInfo dashboard, string body)
    {
        var editor = K.Code(K.Pretty(body), Loc.T("cw.dash.source"), 280);
        var problem = Ui.Text("", Tokens.Type.Body, "Bad"); problem.Tag = "literal"; problem.Visibility = Visibility.Collapsed;
        var preview = new ContentControl { Content = Preview(body) };
        void Report(string? text, bool ok = false)
        {
            problem.Text = text ?? ""; problem.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
            Ui.Paint(problem, TextBlock.ForegroundProperty, ok ? "Good" : "Bad");
        }
        string? LocalCheck()
        {
            try
            {
                if (JsonNode.Parse(editor.Text) is not JsonObject o) return Loc.T("cw.dash.notObject");
                if (o["widgets"] is { } w && w is not JsonArray) return Loc.T("cw.dash.widgetsList");
                return null;
            }
            catch (System.Text.Json.JsonException e) { return Loc.T("cw.dash.badJson", e.Message); }
        }
        var validate = Ui.Action(Loc.T("kit.validate"), () => { var p = LocalCheck(); Report(p ?? Loc.T("kit.valid"), p is null); if (p is null) preview.Content = Preview(editor.Text); }, "Outlined", 0xe86c);
        var format = Ui.Action(Loc.T("kit.format"), () => { if (LocalCheck() is null) editor.Text = K.Pretty(editor.Text); }, "Quiet", 0xe8a5);
        var save = Ui.Action(Loc.T("kit.save"), async () =>
        {
            if (LocalCheck() is { } p) { Report(p); return; }
            if (await Do(() => Ops.PutDashboardAsync(dashboard.Name, K.Compact(editor.Text)), Loc.T("cw.dash.saved", dashboard.Name))) { Report(null); preview.Content = Preview(editor.Text); await _dashboards!.ReloadAsync(true); }
        }, "Filled", 0xe161);
        var addWidget = Ui.Action(Loc.T("cw.dash.addWidget"), () => AddWidgetToEditor(editor, preview), "Tonal", 0xe145);
        var source = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { editor, problem, new Border { Height = 8 }, K.Buttons(validate, format, addWidget, save) } };
        var tabs = new TabStrip([("preview", Loc.T("cw.dash.preview"), () => new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { preview } }), ("source", Loc.T("cw.dash.source"), () => source)], _dashTab);
        tabs.Changed += k => { _dashTab = k; if (k == "preview" && LocalCheck() is null) preview.Content = Preview(editor.Text); };
        return tabs;
    }

    private void AddWidgetToEditor(TextBox editor, ContentControl preview)
    {
        var ns = K.Line(_knownMetrics.FirstOrDefault()?.Namespace ?? "", Loc.T("cw.col.namespace")); var name = K.Line(_knownMetrics.FirstOrDefault()?.Name ?? "", Loc.T("cw.col.metric"));
        var dims = K.Line("", Loc.T("cw.col.dimensions"), "Host=a"); var title = K.Line("", Loc.T("cw.widget.title"));
        var stat = new Drop(CloudWatchOps.Statistics.Select(s => (s, s)).ToList(), "Average", Loc.T("cw.stat"), literal: true);
        var period = new Drop(PeriodOptions().ToList(), "60", Loc.T("cw.period"));
        var body = new StackPanel { Children = { K.Field(Loc.T("cw.widget.title"), title), K.Field(Loc.T("cw.col.namespace"), ns), K.Field(Loc.T("cw.col.metric"), name), K.Field(Loc.T("cw.col.dimensions"), dims), new WrapPanel { Children = { Pad(K.Field(Loc.T("cw.stat"), stat)), K.Field(Loc.T("cw.period"), period) } } } };
        Form(Loc.T("cw.dash.addWidget"), body, Loc.T("kit.add"), () =>
        {
            if (ns.Text.Trim().Length == 0 || name.Text.Trim().Length == 0) return Task.FromResult<string?>(Loc.T("cw.wiz.metricNeeded"));
            var metric = new MetricRef(ns.Text.Trim(), name.Text.Trim(), ParseDimensions(dims.Text));
            var next = AppendWidget(editor.Text, MetricWidget(title.Text.Trim().Length == 0 ? metric.Name : title.Text.Trim(), metric, stat.Value, int.Parse(period.Value, CultureInfo.InvariantCulture), 0, 0));
            if (next is null) return Task.FromResult<string?>(Loc.T("cw.widget.bad"));
            editor.Text = next; preview.Content = Preview(next);
            return Task.FromResult<string?>(null);
        });
    }

    /// <summary>Draws the widgets of a dashboard body: charts for metric widgets with real data, text widgets and alarm widgets.</summary>
    private FrameworkElement Preview(string body)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(body) as JsonObject; }
        catch (System.Text.Json.JsonException) { return K.Notice("bad", Loc.T("cw.dash.badJson", "")); }
        var widgets = (root?["widgets"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (widgets.Count == 0) return K.Notice("info", Loc.T("cw.dash.noWidgets"));
        var wrap = new WrapPanel();
        foreach (var w in widgets)
        {
            var props = w["properties"] as JsonObject ?? [];
            var type = w["type"]?.ToString() ?? "";
            var width = Math.Clamp((w["width"]?.GetValue<double>() ?? 12) / 24 * 640, 220, 680);
            var heading = Ui.Text(props["title"]?.ToString() ?? type, Tokens.Type.Body, "Tx", System.Windows.FontWeights.Medium, wrap: false); heading.Tag = "literal";
            FrameworkElement content;
            switch (type)
            {
                case "metric": content = MetricWidgetView(props); break;
                case "text": { var t = Ui.Text(props["markdown"]?.ToString() ?? "", Tokens.Type.Body, "Tx"); t.Tag = "literal"; content = t; break; }
                case "alarm":
                    var names = (props["alarms"] as JsonArray ?? []).Select(a => a?.ToString() ?? "").Select(a => a.Split(':')[^1]).ToList();
                    var stack = new StackPanel();
                    foreach (var n in names)
                    {
                        var line = Ui.Text(n, Tokens.Type.Label, "Mut", mono: true, wrap: false); line.Tag = "literal";
                        var known = _knownAlarms.FirstOrDefault(a => a.Name == n);
                        stack.Children.Add(Ui.Row(known is null ? Ui.Muted("-") : StateCell(known.State), new Border { Width = 10 }, line));
                    }
                    content = stack; break;
                default: content = Ui.Muted(Loc.T("cw.widget.unsupported", type)); break;
            }
            var card = Ui.Card(new StackPanel { Children = { heading, new Border { Height = 6 }, content } }, "S2", 12);
            card.Width = width; card.Margin = new Thickness(0, 0, 12, 12);
            wrap.Children.Add(card);
        }
        return wrap;
    }

    private FrameworkElement MetricWidgetView(JsonObject props)
    {
        var lines = (props["metrics"] as JsonArray ?? []).OfType<JsonArray>().Take(2).Select(l => l.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0 && !x.StartsWith('{')).ToList()).Where(l => l.Count >= 2).ToList();
        if (lines.Count == 0) return Ui.Muted(Loc.T("cw.widget.noMetric"));
        MetricRef Of(List<string> l) => new(l[0], l[1], Enumerable.Range(0, (l.Count - 2) / 2).Select(i => (l[2 + i * 2], l[3 + i * 2])).ToList());
        var stat = props["stat"]?.ToString() is { Length: > 0 } s ? s : "Average";
        var period = int.TryParse(props["period"]?.ToString(), out var p) && p >= 60 ? p : 60;
        var single = props["view"]?.ToString() == "singleValue";
        var chart = new MetricChart { Height = single ? 80 : 150 };
        var value = Ui.Text("-", Tokens.Type.Headline, "Tx", System.Windows.FontWeights.SemiBold, wrap: false); value.Tag = "literal";
        var root = new StackPanel();
        if (single) root.Children.Add(value);
        root.Children.Add(chart);
        root.Loaded += async (_, _) =>
        {
            try
            {
                var now = DateTimeOffset.UtcNow; var from = now.AddHours(-3);
                var first = await Ops.SeriesAsync(Of(lines[0]), stat, period, from, now);
                var second = lines.Count > 1 ? await Ops.SeriesAsync(Of(lines[1]), stat, period, from, now) : null;
                chart.SetSeries(first, second, from, now);
                if (first.Count > 0) value.Text = first[^1].Value.ToString("0.###", CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is not OperationCanceledException) { root.Children.Add(K.Notice("bad", Describe(e))); }
        };
        return root;
    }
}
