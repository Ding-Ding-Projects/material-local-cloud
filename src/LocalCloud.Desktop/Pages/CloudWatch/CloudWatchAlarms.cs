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
    private ListView<AlarmInfo>? _alarms;
    private List<AlarmInfo> _knownAlarms = [];
    private string _alarmTab = "overview";

    private static string StateLabel(string state) => state switch { "OK" => Loc.T("cw.state.ok"), "ALARM" => Loc.T("cw.state.alarm"), _ => Loc.T("cw.state.nodata") };

    private static FrameworkElement StateCell(string state) => StatusIndicator.Create(state switch { "OK" => "good", "ALARM" => "bad", _ => "stopped" }, StateLabel(state));

    private FrameworkElement AlarmsSection()
    {
        Column<AlarmInfo>[] columns =
        [
            new("name", Loc.T("cw.col.alarm"), a => a.Name, 0, IsLink: true),
            new("state", Loc.T("cw.col.state"), a => a.State, 190, Cell: a => StateCell(a.State), LiteralText: false, Sort: a => a.State == "ALARM" ? 0 : a.State == "OK" ? 2 : 1),
            new("condition", Loc.T("cw.col.condition"), a => a.Condition, 0, Mono: true),
            new("actions", Loc.T("cw.col.actions"), a => a.ActionsEnabled ? Loc.T("cw.actions.on") : Loc.T("cw.actions.off"), 110, LiteralText: false, Default: false),
            new("updated", Loc.T("cw.col.updated"), a => K.Time(a.Updated), 170, Mono: true, Default: false, Sort: a => a.Updated),
        ];
        _alarms = new ListView<AlarmInfo>(this, Loc.T("cw.nav.alarms"), columns, a => a.Name, "cw.alarms", Loc.T("cw.alarms.filter"), Loc.T("cw.alarms.empty"), () => Ops.AlarmsAsync(), AlarmDetails);
        _alarms.Loaded += list => { _knownAlarms = list.ToList(); NavChanged?.Invoke(); };
        _alarms.Table.EmptyAction = (Loc.T("cw.alarm.create"), () => CreateAlarm(null));
        var table = _alarms.Table;
        table.BulkActions.Add(new(Loc.T("cw.alarm.setState"), s => SetState(s)));
        table.BulkActions.Add(new(Loc.T("cw.alarm.enable"), s => _ = ToggleActions(s, true)));
        table.BulkActions.Add(new(Loc.T("cw.alarm.disable"), s => _ = ToggleActions(s, false)));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteAlarms(s)));
        OnReload(() => _ = _alarms.ReloadAsync(true));
        _ = _alarms.ReloadAsync(false);
        var create = Ui.Action(Loc.T("cw.alarm.create"), () => CreateAlarm(null), "Filled", 0xe145);
        var composite = Ui.Action(Loc.T("cw.composite.create"), CreateComposite, "Outlined", 0xe3c9);
        return Frame(Loc.T("cw.nav.alarms"), Loc.T("cw.alarms.help"), _alarms.Split, null, () => Show(Loc.T("cw.title"), Ui.Text(Loc.T("cw.alarms.help"))), table.RefreshButton(), table.ActionsButton(), composite, create);
    }

    private async Task ToggleActions(IReadOnlyList<AlarmInfo> selected, bool enabled)
    {
        if (await Do(() => Ops.ActionsAsync(selected.Select(a => a.Name), enabled), Loc.T(enabled ? "cw.alarm.enabled" : "cw.alarm.disabled", selected.Count))) await _alarms!.ReloadAndReopenAsync();
    }

    private async Task DeleteAlarms(IReadOnlyList<AlarmInfo> selected)
    {
        var facts = selected.Select(a => (Loc.T("cw.col.alarm"), a.Name)).ToList();
        var ok = await Destroy(Loc.T("cw.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("cw.confirm.deleteWarn"), facts, () => Ops.DeleteAlarmsAsync(selected.Select(a => a.Name)));
        if (ok) { Say("good", Loc.T("cw.alarm.deleted", string.Join(", ", selected.Select(a => a.Name)))); await _alarms!.ReloadAsync(false); }
    }

    private void SetState(IReadOnlyList<AlarmInfo> selected)
    {
        var state = new Drop([("OK", Loc.T("cw.state.ok")), ("ALARM", Loc.T("cw.state.alarm")), ("INSUFFICIENT_DATA", Loc.T("cw.state.nodata"))], "ALARM", Loc.T("cw.col.state"));
        var reason = K.Line(Loc.T("cw.setState.defaultReason"), Loc.T("cw.setState.reason"), literal: false); reason.MinWidth = 320;
        Form(Loc.T("cw.alarm.setState"), new StackPanel { Children = { K.Notice("info", Loc.T("cw.setState.info")), new Border { Height = 10 }, K.Field(Loc.T("cw.col.state"), state), K.Field(Loc.T("cw.setState.reason"), reason) } }, Loc.T("kit.save"), async () =>
        {
            if (reason.Text.Trim().Length == 0) return Loc.T("cw.setState.reasonNeeded");
            foreach (var a in selected) await Ops.SetStateAsync(a.Name, state.Value, reason.Text.Trim());
            Say("good", Loc.T("cw.setState.done", string.Join(", ", selected.Select(a => a.Name))));
            return null;
        }, () => _ = _alarms!.ReloadAndReopenAsync());
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement AlarmDetails(AlarmInfo alarm)
    {
        var title = Ui.Heading(alarm.Name); title.Tag = "literal";
        var tabs = new TabStrip(
        [
            ("overview", Loc.T("cw.tab.overview"), () => AlarmOverview(alarm)), ("history", Loc.T("cw.tab.history"), () => AlarmHistory(alarm)), ("actions", Loc.T("cw.tab.actions"), () => AlarmActionsTab(alarm)),
        ], _alarmTab);
        tabs.Changed += k => _alarmTab = k;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(title); root.Children.Add(StateCell(alarm.State)); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement AlarmOverview(AlarmInfo alarm)
    {
        var strip = new StateStrip(); var chart = new MetricChart { Height = 170 };
        var chartHost = new StackPanel();
        var load = async () =>
        {
            try
            {
                var now = DateTimeOffset.UtcNow;
                var history = await Ops.HistoryAsync(alarm.Name, 100);
                var changes = history.Where(h => h.Type == "StateUpdate").Select(h => (h.Time, State: NewState(h.Data))).Where(c => c.State.Length > 0).ToList();
                var from = now.AddHours(-24);
                var firstOld = history.Where(h => h.Type == "StateUpdate" && h.Time > from).OrderBy(h => h.Time).Select(h => OldState(h.Data)).FirstOrDefault(s => s.Length > 0);
                strip.SetStates(changes, firstOld ?? alarm.State, from, now);
                if (alarm.Metric is { } metric && !alarm.Statistic.StartsWith('p'))
                {
                    var series = await Ops.SeriesAsync(metric, alarm.Statistic.Length == 0 ? "Average" : alarm.Statistic, Math.Max(60, alarm.Period), now.AddMinutes(-180), now);
                    chart.SetSeries(series, null, now.AddMinutes(-180), now, alarm.Threshold, alarm.Comparison.StartsWith("Greater", StringComparison.Ordinal));
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
        };
        chartHost.Children.Add(K.Field(Loc.T("cw.strip.title"), strip, Loc.T("cw.strip.hint")));
        if (alarm.Composite) chartHost.Children.Add(K.Notice("info", Loc.T("cw.composite.note")));
        else if (alarm.Math) chartHost.Children.Add(K.Notice("info", Loc.T("cw.math.note")));
        else chartHost.Children.Add(K.Field(Loc.T("cw.chart.title"), chart, Loc.T("cw.chart.hint")));
        var reason = Ui.Text(alarm.Reason.Length == 0 ? "-" : alarm.Reason, Tokens.Type.Label, "Mut"); reason.Tag = "literal";
        var set = Ui.Action(Loc.T("cw.alarm.setState"), () => SetState([alarm]), "Filled", 0xe3c9);
        var toggle = Ui.Action(alarm.ActionsEnabled ? Loc.T("cw.alarm.disable") : Loc.T("cw.alarm.enable"), () => _ = ToggleActions([alarm], !alarm.ActionsEnabled), "Outlined", 0xe7f4);
        var delete = Ui.Action(Loc.T("kit.delete"), () => _ = DeleteAlarms([alarm]), "Quiet", 0xe872);
        var props = K.Props([
            (Loc.T("cw.col.condition"), alarm.Condition, true), (Loc.T("cw.col.updated"), K.Time(alarm.Updated), true), (Loc.T("cw.missing"), alarm.Composite ? "-" : alarm.TreatMissing, true),
            (Loc.T("cw.col.actions"), alarm.ActionsEnabled ? Loc.T("cw.actions.on") : Loc.T("cw.actions.off"), false), (Loc.T("kit.description"), alarm.Description.Length == 0 ? "-" : alarm.Description, true),
        ], 2);
        var root = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Copyable(Loc.T("kit.arn"), alarm.Arn, Context), props, reason, new Border { Height = 10 }, chartHost, K.Buttons(set, toggle, delete) } };
        root.Loaded += (_, _) => _ = load();
        return root;
    }

    private static string NewState(string data) => State(data, "newState");
    private static string OldState(string data) => State(data, "oldState");

    private static string State(string data, string side)
    {
        try { return JsonNode.Parse(data)?[side]?["stateValue"]?.ToString() ?? ""; }
        catch (System.Text.Json.JsonException) { return ""; }
    }

    private FrameworkElement AlarmHistory(AlarmInfo alarm)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        _ = Task.Run(async () =>
        {
            try
            {
                var items = await new CloudWatchOps(Client!).HistoryAsync(alarm.Name);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (items.Count == 0) host.Children.Add(Ui.Muted(Loc.T("cw.history.none")));
                    foreach (var h in items)
                    {
                        var line = Ui.Text(h.Summary, Tokens.Type.Body, "Tx", wrap: true); line.Tag = "literal";
                        var when = Ui.Text(K.Time(h.Time) + "  ·  " + h.Type, Tokens.Type.Caption, "Mut", mono: true, wrap: false); when.Tag = "literal";
                        host.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 0, 10), Children = { line, when } });
                    }
                });
            }
            catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
        });
        return host;
    }

    private static FrameworkElement AlarmActionsTab(AlarmInfo alarm)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Group(string label, IReadOnlyList<string> arns)
        {
            host.Children.Add(Ui.Text(label, Tokens.Type.Label, "Tx", FontWeights.Medium));
            if (arns.Count == 0) host.Children.Add(Ui.Muted(Loc.T("kit.none")));
            foreach (var a in arns) { var t = Ui.Text(a, Tokens.Type.Label, "Mut", mono: true, wrap: true); t.Tag = "literal"; host.Children.Add(t); }
            host.Children.Add(new Border { Height = 10 });
        }
        Group(Loc.T("cw.actions.alarm"), alarm.AlarmActions);
        Group(Loc.T("cw.actions.ok"), alarm.OkActions);
        Group(Loc.T("cw.actions.nodata"), alarm.InsufficientActions);
        return host;
    }

    // ---- creating -------------------------------------------------------------------------------------------

    private void CreateAlarm(MetricRef? from)
    {
        var known = new Drop(_knownMetrics.Select(m => (m.Id, m.Namespace + " / " + m.Name + (m.Dimensions.Count == 0 ? "" : "  " + m.DimensionText))).Prepend(("", Loc.T("cw.wiz.pick"))).ToList(), from?.Id ?? "", Loc.T("cw.wiz.pick"), literal: true, minWidth: 360);
        var ns = K.Line(from?.Namespace ?? "", Loc.T("cw.col.namespace")); var name = K.Line(from?.Name ?? "", Loc.T("cw.col.metric"));
        var dims = K.Line(from is null ? "" : string.Join(", ", from.Dimensions.Select(d => d.Name + "=" + d.Value)), Loc.T("cw.col.dimensions"), "Host=a");
        var stat = new Drop(CloudWatchOps.Statistics.Select(s => (s, s)).ToList(), "Average", Loc.T("cw.stat"), literal: true);
        var period = new Drop(PeriodOptions().ToList(), "60", Loc.T("cw.period"));
        known.Changed += id =>
        {
            if (_knownMetrics.FirstOrDefault(m => m.Id == id) is not { } m) return;
            ns.Text = m.Namespace; name.Text = m.Name; dims.Text = string.Join(", ", m.Dimensions.Select(d => d.Name + "=" + d.Value));
        };
        var compare = new Drop(CloudWatchOps.Comparisons.Select(c => (c, Loc.T("cw.cmp." + c))).ToList(), "GreaterThanThreshold", Loc.T("cw.wiz.compare"));
        var threshold = K.Line("80", Loc.T("cw.wiz.threshold")); var periods = K.Line("1", Loc.T("cw.wiz.periods")); var points = K.Line("1", Loc.T("cw.wiz.points"));
        var missing = new Drop(CloudWatchOps.Missing.Select(m => (m, Loc.T("cw.missing." + m))).ToList(), "missing", Loc.T("cw.missing"));
        var expression = K.Line("", Loc.T("cw.expression")); expression.MinWidth = 300;
        var alarmAction = K.Line("", Loc.T("cw.actions.alarm")); alarmAction.MinWidth = 380; var okAction = K.Line("", Loc.T("cw.actions.ok")); okAction.MinWidth = 380;
        var alarmName = K.Line(from is null ? "" : from.Name + "-alarm", Loc.T("cw.col.alarm")); alarmName.MinWidth = 320; var description = K.Line("", Loc.T("kit.description"), literal: false); description.MinWidth = 380;

        AlarmDraft Draft() => new(alarmName.Text.Trim(), description.Text.Trim(), ns.Text.Trim(), name.Text.Trim(), ParseDimensions(dims.Text), stat.Value, int.Parse(period.Value, CultureInfo.InvariantCulture), int.Parse(periods.Text, CultureInfo.InvariantCulture),
            int.Parse(points.Text, CultureInfo.InvariantCulture), double.Parse(threshold.Text, CultureInfo.InvariantCulture), compare.Value, missing.Value,
            alarmAction.Text.Trim().Length == 0 ? [] : [alarmAction.Text.Trim()], okAction.Text.Trim().Length == 0 ? [] : [okAction.Text.Trim()], true, expression.Text.Trim().Length == 0 ? null : expression.Text.Trim());

        string? ValidateMetric() => ns.Text.Trim().Length == 0 || name.Text.Trim().Length == 0 ? Loc.T("cw.wiz.metricNeeded") : null;
        string? ValidateCondition()
        {
            if (!double.TryParse(threshold.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return Loc.T("cw.wiz.thresholdBad");
            if (!int.TryParse(periods.Text, out var p) || p < 1 || !int.TryParse(points.Text, out var d) || d < 1 || d > p) return Loc.T("cw.wiz.periodsBad");
            return null;
        }
        string? ValidateName()
        {
            if (alarmName.Text.Trim().Length == 0) return Loc.T("cw.wiz.nameNeeded");
            if (_knownAlarms.Any(a => a.Name == alarmName.Text.Trim())) return Loc.T("cw.wiz.nameUsed");
            return null;
        }

        var steps = new List<WizardStep>
        {
            new(Loc.T("cw.wiz.metric"), () => new StackPanel { Children = { K.InfoCard(Loc.T("cw.wiz.metric"), Loc.T("cw.wiz.metric.info")), K.Field(Loc.T("cw.wiz.pick"), known), K.Field(Loc.T("cw.col.namespace"), ns), K.Field(Loc.T("cw.col.metric"), name), K.Field(Loc.T("cw.col.dimensions"), dims, Loc.T("cw.put.dimsHint")), new WrapPanel { Children = { Pad(K.Field(Loc.T("cw.stat"), stat)), K.Field(Loc.T("cw.period"), period) } } } }, ValidateMetric),
            new(Loc.T("cw.wiz.condition"), () => new StackPanel { Children = { K.InfoCard(Loc.T("cw.wiz.condition"), Loc.T("cw.wiz.condition.info")), K.Field(Loc.T("cw.wiz.compare"), compare), K.Field(Loc.T("cw.wiz.threshold"), threshold), new WrapPanel { Children = { Pad(K.Field(Loc.T("cw.wiz.periods"), periods)), K.Field(Loc.T("cw.wiz.points"), points) } }, K.Field(Loc.T("cw.missing"), missing, Loc.T("cw.missing.hint")), K.Field(Loc.T("cw.expression"), expression, Loc.T("cw.wiz.expressionHint")) } }, ValidateCondition),
            new(Loc.T("cw.wiz.actions"), () => new StackPanel { Children = { K.InfoCard(Loc.T("cw.wiz.actions"), Loc.T("cw.wiz.actions.info")), K.Field(Loc.T("cw.actions.alarm"), alarmAction, Loc.T("cw.wiz.arnHint")), K.Field(Loc.T("cw.actions.ok"), okAction) } }),
            new(Loc.T("cw.wiz.name"), () => new StackPanel { Children = { K.Field(Loc.T("cw.col.alarm"), alarmName), K.Field(Loc.T("kit.description"), description) } }, ValidateName),
        };
        Wizard(Loc.T("cw.alarm.create"), steps, Loc.T("kit.create"), async () =>
        {
            AlarmDraft draft;
            try { draft = Draft(); } catch (FormatException) { return Loc.T("cw.wiz.thresholdBad"); }
            await Ops.PutAlarmAsync(draft);
            Say("good", Loc.T("cw.alarm.created", draft.Name));
            return null;
        }, () => { Go("alarms"); });
    }

    private void CreateComposite()
    {
        var name = K.Line("", Loc.T("cw.col.alarm")); name.MinWidth = 320;
        var rule = K.Code("ALARM(\"first\") AND NOT OK(\"second\")", Loc.T("cw.composite.rule"), 90);
        var description = K.Line("", Loc.T("kit.description"), literal: false); var action = K.Line("", Loc.T("cw.actions.alarm")); action.MinWidth = 380;
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("cw.composite.create"), Loc.T("cw.composite.info")), K.Field(Loc.T("cw.col.alarm"), name), K.Field(Loc.T("cw.composite.rule"), rule, Loc.T("cw.composite.ruleHint")), K.Field(Loc.T("kit.description"), description), K.Field(Loc.T("cw.actions.alarm"), action) } };
        Form(Loc.T("cw.composite.create"), body, Loc.T("kit.create"), async () =>
        {
            if (name.Text.Trim().Length == 0 || rule.Text.Trim().Length == 0) return Loc.T("cw.composite.needed");
            await Ops.PutCompositeAsync(name.Text.Trim(), rule.Text.Trim(), description.Text.Trim(), action.Text.Trim().Length == 0 ? [] : [action.Text.Trim()]);
            Say("good", Loc.T("cw.alarm.created", name.Text.Trim()));
            return null;
        }, () => _ = _alarms?.ReloadAsync(false), 680);
    }
}
