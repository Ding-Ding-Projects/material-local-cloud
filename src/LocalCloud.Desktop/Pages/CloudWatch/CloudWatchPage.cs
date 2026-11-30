using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.CloudWatch;

/// <summary>The CloudWatch console: a metrics explorer with charts and metric math, alarms with a state graphic, and a dashboard editor.</summary>
[Page("cloudwatch", 36, "cw.title", Icon = 0xe26b)]
public sealed partial class CloudWatchPage : ConsolePage
{
    private ListView<MetricRef>? _metrics;
    private List<MetricRef> _knownMetrics = [];
    private string _stat = "Average", _expression = "";
    private int _period = 60, _range = 180;

    public override IReadOnlyDictionary<string, Str> Strings => CloudWatchStrings.All;
    protected override string DefaultSection => "metrics";
    protected override string ProductKey => "cw.title";
    private CloudWatchOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("cw.group.metrics"), [new("metrics", Loc.T("cw.nav.metrics"), _knownMetrics.Count == 0 ? null : _knownMetrics.Count)]),
        new(Loc.T("cw.group.alarms"), [new("alarms", Loc.T("cw.nav.alarms"), _knownAlarms.Count == 0 ? null : _knownAlarms.Count)]),
        new(Loc.T("cw.group.dashboards"), [new("dashboards", Loc.T("cw.nav.dashboards"))]),
    ];

    protected override FrameworkElement Section(string key) => key switch { "alarms" => AlarmsSection(), "dashboards" => DashboardsSection(), _ => MetricsSection() };

    private static IReadOnlyList<(string, string)> Ranges() =>
        [("60", Loc.T("cw.range.1h")), ("180", Loc.T("cw.range.3h")), ("1440", Loc.T("cw.range.1d")), ("10080", Loc.T("cw.range.7d"))];

    private static IReadOnlyList<(string, string)> PeriodOptions() =>
        CloudWatchOps.Periods.Select(p => (p.ToString(CultureInfo.InvariantCulture), Loc.T(p switch { 60 => "cw.period.1m", 300 => "cw.period.5m", 900 => "cw.period.15m", _ => "cw.period.1h" }))).ToList();

    public static List<(string Name, string Value)> ParseDimensions(string text) =>
        text.Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Split('=', 2)).Where(p => p.Length == 2 && p[0].Trim().Length > 0).Select(p => (p[0].Trim(), p[1].Trim())).ToList();

    // ---- metrics --------------------------------------------------------------------------------------------

    private FrameworkElement MetricsSection()
    {
        Column<MetricRef>[] columns =
        [
            new("namespace", Loc.T("cw.col.namespace"), m => m.Namespace, 200),
            new("name", Loc.T("cw.col.metric"), m => m.Name, 0, IsLink: true),
            new("dimensions", Loc.T("cw.col.dimensions"), m => m.DimensionText, 0),
        ];
        _metrics = new ListView<MetricRef>(this, Loc.T("cw.nav.metrics"), columns, m => m.Id, "cw.metrics", Loc.T("cw.metrics.filter"), Loc.T("cw.metrics.empty"), () => Ops.MetricsAsync(), MetricDetails);
        _metrics.Loaded += list => { _knownMetrics = list.ToList(); NavChanged?.Invoke(); };
        _metrics.Table.EmptyAction = (Loc.T("cw.put.title"), PutData);
        var table = _metrics.Table;
        table.BulkActions.Add(new(Loc.T("cw.act.alarm"), s => CreateAlarm(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("cw.act.widget"), s => AddToDashboard(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("cw.act.copy"), s => { Ui.CopyToClipboard(s[0].Namespace + " / " + s[0].Name); Context.Notify(Loc.T("kit.copied", Loc.T("cw.col.metric")), "good"); }, Single: true));
        OnReload(() => _ = _metrics.ReloadAsync(true));
        _ = _metrics.ReloadAsync(false);
        var put = Ui.Action(Loc.T("cw.put.title"), PutData, "Filled", 0xe145);
        return Frame(Loc.T("cw.nav.metrics"), Loc.T("cw.metrics.help"), _metrics.Split, null, () => Show(Loc.T("cw.title"), Ui.Text(Loc.T("cw.metrics.help"))), table.RefreshButton(), table.ActionsButton(), put);
    }

    private FrameworkElement MetricDetails(MetricRef metric)
    {
        var title = Ui.Heading(metric.Name); title.Tag = "literal";
        var chart = new MetricChart { Unit = "", Height = 200 };
        var tiles = new ContentControl();
        var status = Ui.Text("", Tokens.Type.Label, "Mut"); status.Tag = "literal";
        var stat = new Drop(CloudWatchOps.Statistics.Select(s => (s, s)).ToList(), _stat, Loc.T("cw.stat"), literal: true, minWidth: 130);
        var period = new Drop(PeriodOptions().ToList(), _period.ToString(CultureInfo.InvariantCulture), Loc.T("cw.period"), minWidth: 130);
        var range = new Drop(Ranges().ToList(), _range.ToString(CultureInfo.InvariantCulture), Loc.T("cw.range"), minWidth: 130);
        var expression = K.Line(_expression, Loc.T("cw.expression")); expression.MinWidth = 280;
        var busy = false;
        async Task Load()
        {
            if (busy || Client is null) return; busy = true;
            try
            {
                var now = DateTimeOffset.UtcNow;
                var from = now.AddMinutes(-_range);
                var primary = await Ops.SeriesAsync(metric, _stat, _period, from, now);
                List<Datapoint>? second = null;
                if (_expression.Trim().Length > 0)
                {
                    try { second = await Ops.ExpressionAsync(metric, _stat, _period, _expression.Trim(), from, now); status.Text = Loc.T("cw.expression.ok"); status.Tag = null; }
                    catch (Exception e) when (e is not OperationCanceledException) { status.Text = Describe(e); status.Tag = "literal"; }
                }
                else status.Text = "";
                chart.NameA = _stat; chart.NameB = _expression;
                chart.SetSeries(primary, second, from, now);
                tiles.Content = primary.Count == 0
                    ? K.Notice("info", Loc.T("cw.nodata", metric.Name))
                    : K.Tiles([(Loc.T("cw.tile.latest"), primary[^1].Value.ToString("0.###", CultureInfo.InvariantCulture)), (Loc.T("cw.tile.min"), primary.Min(p => p.Value).ToString("0.###", CultureInfo.InvariantCulture)),
                        (Loc.T("cw.tile.max"), primary.Max(p => p.Value).ToString("0.###", CultureInfo.InvariantCulture)), (Loc.T("cw.tile.points"), K.Num(primary.Count))]);
            }
            catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
            finally { busy = false; }
        }
        stat.Changed += v => { _stat = v; _ = Load(); };
        period.Changed += v => { _period = int.Parse(v, CultureInfo.InvariantCulture); _ = Load(); };
        range.Changed += v => { _range = int.Parse(v, CultureInfo.InvariantCulture); _ = Load(); };
        var apply = Ui.Action(Loc.T("cw.expression.apply"), () => { _expression = expression.Text; _ = Load(); }, "Tonal", 0xe86c);
        var alarm = Ui.Action(Loc.T("cw.act.alarm"), () => CreateAlarm(metric), "Outlined", 0xe7f4);
        var widget = Ui.Action(Loc.T("cw.act.widget"), () => AddToDashboard(metric), "Outlined", 0xe9f1);
        var controls = new WrapPanel { Children = { Pad(K.Field(Loc.T("cw.stat"), stat)), Pad(K.Field(Loc.T("cw.period"), period)), Pad(K.Field(Loc.T("cw.range"), range)) } };
        var math = K.Field(Loc.T("cw.expression"), Ui.Row(expression, new Border { Width = 8 }, apply), Loc.T("cw.expression.hint"));
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(title);
        root.Children.Add(K.Props([(Loc.T("cw.col.namespace"), metric.Namespace, true), (Loc.T("cw.col.dimensions"), metric.DimensionText, true)], 2));
        root.Children.Add(controls); root.Children.Add(chart); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tiles);
        root.Children.Add(new Border { Height = 8 }); root.Children.Add(math); root.Children.Add(status);
        root.Children.Add(K.Buttons(alarm, widget));
        root.Loaded += (_, _) => _ = Load();
        return Ui.Scroll(root);
    }

    private static FrameworkElement Pad(FrameworkElement e) { e.Margin = new Thickness(0, 0, 16, 0); return e; }

    // ---- putting data ---------------------------------------------------------------------------------------

    private void PutData()
    {
        var ns = K.Line("Custom/App", Loc.T("cw.col.namespace")); var name = K.Line("", Loc.T("cw.col.metric")); var value = K.Line("1", Loc.T("kit.value"));
        var dims = K.Line("", Loc.T("cw.col.dimensions"), "Host=a, Env=dev");
        var unit = new Drop(new[] { "None", "Count", "Seconds", "Milliseconds", "Bytes", "Percent" }.Select(u => (u, u)).ToList(), "None", Loc.T("cw.unit"), literal: true);
        var body = new StackPanel
        {
            Children =
            {
                K.InfoCard(Loc.T("cw.put.title"), Loc.T("cw.put.info")), K.Field(Loc.T("cw.col.namespace"), ns, Loc.T("cw.put.nsHint")), K.Field(Loc.T("cw.col.metric"), name), K.Field(Loc.T("kit.value"), value),
                K.Field(Loc.T("cw.col.dimensions"), dims, Loc.T("cw.put.dimsHint")), K.Field(Loc.T("cw.unit"), unit),
            },
        };
        Form(Loc.T("cw.put.title"), body, Loc.T("cw.put.go"), async () =>
        {
            if (ns.Text.Trim().Length == 0 || name.Text.Trim().Length == 0) return Loc.T("cw.put.bad");
            if (!double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return Loc.T("cw.put.value");
            await Ops.PutDataAsync(ns.Text.Trim(), name.Text.Trim(), v, ParseDimensions(dims.Text), unit.Value);
            Say("good", Loc.T("cw.put.done", name.Text.Trim()));
            return null;
        }, () => _ = _metrics?.ReloadAsync(false), 600);
    }
}
