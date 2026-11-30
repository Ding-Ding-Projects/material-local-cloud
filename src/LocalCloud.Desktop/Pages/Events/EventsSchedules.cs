using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;
using LocalCloud.Schedules;

namespace LocalCloud.Desktop.Pages.Events;

public sealed partial class EventsPage
{
    private ListView<RuleInfo>? _scheduleList;

    /// <summary>The next run times of a schedule expression, in UTC and local time, or the reason the expression is not valid.</summary>
    public static string NextRunsText(string expression, int count, DateTimeOffset? from = null)
    {
        if (expression.Length == 0) return Loc.T("ev.schedule.empty");
        try
        {
            var schedule = ScheduleExpression.Parse(expression);
            var lines = new List<string>();
            var cursor = from ?? DateTimeOffset.UtcNow;
            for (var i = 0; i < count; i++)
            {
                if (schedule.Next(cursor) is not { } next) break;
                lines.Add(next.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture) + "   " + next.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
                cursor = next;
            }
            return lines.Count == 0 ? Loc.T("ev.schedule.never") : string.Join("\n", lines);
        }
        catch (ScheduleException e) { return e.Message; }
    }

    private static readonly string[] ScheduleExamples = ["rate(1 minute)", "rate(5 minutes)", "rate(1 hour)", "rate(1 day)", "cron(0 12 * * ? *)", "cron(0/15 8-17 ? * MON-FRI *)", "cron(0 0 1 * ? *)", "cron(15 10 L * ? *)"];

    private FrameworkElement SchedulesSection()
    {
        Column<RuleInfo>[] columns =
        [
            new("name", Loc.T("ev.col.rule"), r => r.Name, 0, IsLink: true),
            new("state", Loc.T("kit.status"), r => r.State, 130, Cell: RuleState, LiteralText: false),
            new("schedule", Loc.T("ev.col.schedule"), r => r.Schedule, 0, Mono: true),
            new("next", Loc.T("ev.col.next"), r => r.State == "ENABLED" ? FirstRun(r.Schedule) : "-", 170, Mono: true, Sortable: false),
        ];
        _scheduleList = new ListView<RuleInfo>(this, Loc.T("ev.nav.schedules"), columns, r => r.Id, "ev.schedules", Loc.T("ev.schedules.filter"), Loc.T("ev.schedules.empty"), async () => (await Ops.RulesAsync("default")).Where(r => r.Schedule.Length > 0).ToList(), ScheduleDetails);
        _scheduleList.Table.EmptyAction = (Loc.T("ev.schedule.create"), CreateSchedule);
        var table = _scheduleList.Table;
        table.BulkActions.Add(new(Loc.T("ev.rule.enable"), s => _ = ToggleSchedules(s, true)));
        table.BulkActions.Add(new(Loc.T("ev.rule.disable"), s => _ = ToggleSchedules(s, false)));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteSchedules(s)));
        OnReload(() => _ = _scheduleList.ReloadAsync(true));
        _ = _scheduleList.ReloadAsync(false);
        var create = Ui.Action(Loc.T("ev.schedule.create"), CreateSchedule, "Filled", 0xe145);
        return Frame(Loc.T("ev.nav.schedules"), Loc.T("ev.schedules.help"), _scheduleList.Split, null, () => Show(Loc.T("ev.title"), Ui.Text(Loc.T("ev.schedules.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private static string FirstRun(string expression)
    {
        try { return ScheduleExpression.Parse(expression).Next(DateTimeOffset.UtcNow) is { } next ? next.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "-"; }
        catch (ScheduleException) { return "-"; }
    }

    private async Task ToggleSchedules(IReadOnlyList<RuleInfo> selected, bool enabled)
    {
        if (await Do(async () => { foreach (var r in selected) await Ops.ToggleRuleAsync(r.Bus, r.Name, enabled); }, Loc.T(enabled ? "ev.rule.enabled" : "ev.rule.disabled", selected.Count))) await _scheduleList!.ReloadAndReopenAsync();
    }

    private async Task DeleteSchedules(IReadOnlyList<RuleInfo> selected)
    {
        var facts = selected.Select(r => (Loc.T("ev.col.rule"), r.Name)).ToList();
        var ok = await Destroy(Loc.T("ev.rule.confirm", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("ev.rule.confirmWarn"), facts, async () => { foreach (var r in selected) await Ops.DeleteRuleAsync(r.Bus, r.Name); });
        if (ok) { Say("good", Loc.T("ev.rule.deleted", string.Join(", ", selected.Select(r => r.Name)))); await _scheduleList!.ReloadAsync(false); }
    }

    private FrameworkElement ScheduleDetails(RuleInfo rule)
    {
        var title = Ui.Heading(rule.Name); title.Tag = "literal";
        var runs = Ui.Text(NextRunsText(rule.Schedule, 10), Tokens.Type.Label, "Tx", mono: true); runs.Tag = "literal";
        var toggle = Ui.Action(rule.State == "ENABLED" ? Loc.T("ev.rule.disable") : Loc.T("ev.rule.enable"), () => _ = ToggleSchedules([rule], rule.State != "ENABLED"), "Outlined", 0xe7f4);
        var delete = Ui.Action(Loc.T("kit.delete"), () => _ = DeleteSchedules([rule]), "Quiet", 0xe872);
        var edit = Ui.Action(Loc.T("ev.schedule.change"), () => ChangeSchedule(rule), "Tonal", 0xe3c9);
        var root = new StackPanel
        {
            Margin = new Thickness(16, 12, 48, 16),
            Children = { title, RuleState(rule), new Border { Height = 8 }, K.Copyable(Loc.T("kit.arn"), rule.Arn, Context), K.Props([(Loc.T("ev.col.schedule"), rule.Schedule, true)], 1), K.Field(Loc.T("ev.runs.title"), runs, Loc.T("ev.runs.hint")), K.Buttons(edit, toggle, delete) },
        };
        return Ui.Scroll(root);
    }

    private void CreateSchedule() => ScheduleForm(null);

    private void ChangeSchedule(RuleInfo rule) => ScheduleForm(rule);

    private void ScheduleForm(RuleInfo? existing)
    {
        var name = K.Line(existing?.Name ?? "", Loc.T("ev.col.rule")); name.MinWidth = 320; name.IsEnabled = existing is null;
        var expression = K.Line(existing?.Schedule ?? "rate(5 minutes)", Loc.T("ev.col.schedule")); expression.MinWidth = 320;
        var examples = new Drop(ScheduleExamples.Select(e => (e, e)).Prepend(("", Loc.T("ev.lab.examples"))).ToList(), "", Loc.T("ev.lab.examples"), literal: true, minWidth: 260);
        examples.Changed += v => { if (v.Length > 0) expression.Text = v; examples.Set(""); };
        var runs = Ui.Text("", Tokens.Type.Label, "Tx", mono: true); runs.Tag = "literal";
        void Preview() => runs.Text = NextRunsText(expression.Text.Trim(), 5);
        expression.TextChanged += (_, _) => Preview(); Preview();
        var target = K.Line("", Loc.T("ev.rule.target")); target.MinWidth = 380;
        var children = new List<UIElement> { K.InfoCard(Loc.T("ev.schedule.create"), Loc.T("ev.schedule.create.info")), K.Field(Loc.T("ev.col.rule"), name), K.Field(Loc.T("ev.lab.examples"), examples), K.Field(Loc.T("ev.col.schedule"), expression, Loc.T("ev.schedule.hint")), K.Field(Loc.T("ev.runs.title"), runs, Loc.T("ev.runs.hint")) };
        if (existing is null) children.Add(K.Field(Loc.T("ev.rule.target"), target, Loc.T("ev.rule.targetHint")));
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        Form(existing is null ? Loc.T("ev.schedule.create") : Loc.T("ev.schedule.change"), panel, existing is null ? Loc.T("kit.create") : Loc.T("kit.save"), async () =>
        {
            var n = name.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\.\-_A-Za-z0-9]{1,64}$")) return Loc.T("ev.rule.nameBad");
            try { ScheduleExpression.Parse(expression.Text.Trim()); } catch (ScheduleException e) { return e.Message; }
            await Ops.PutRuleAsync("default", n, null, expression.Text.Trim(), existing is null || existing.State == "ENABLED", existing?.Description ?? "");
            if (existing is null && target.Text.Trim().Length > 0) await Ops.PutTargetAsync("default", n, new TargetInfo("target-1", target.Text.Trim(), "", "", "", new Dictionary<string, string>(), "", null, ""));
            Say("good", Loc.T("ev.rule.created", n));
            return null;
        }, () => _ = _scheduleList?.ReloadAndReopenAsync(), 700);
    }

    // ---- pattern lab ----------------------------------------------------------------------------------------

    private FrameworkElement LabSection()
    {
        var lab = new PatternLab(() => Client is null ? null : Ops, _labPattern is { Length: > 0 } p ? K.Pretty(p) : "{\n  \"source\": [\"shop.orders\"],\n  \"detail\": { \"state\": [\"Paid\"] }\n}", EventsOps.SampleEvent, 220);
        lab.Pattern.TextChanged += (_, _) => _labPattern = lab.Pattern.Text;
        var create = Ui.Action(Loc.T("ev.lab.makeRule"), () => { _labPattern = lab.Pattern.Text; Go("rules"); CreateRuleWith(lab.Pattern.Text); }, "Filled", 0xe145);
        var send = Ui.Action(Loc.T("ev.act.send"), () => SendEvent(_bus), "Outlined", 0xe163);
        var body = new StackPanel { Children = { Ui.Card(new StackPanel { Children = { lab, new Border { Height = 8 }, K.Buttons(create, send) } }, "S1", 20) } };
        return Frame(Loc.T("ev.nav.lab"), Loc.T("ev.lab.help"), body);
    }

    private void CreateRuleWith(string pattern)
    {
        _labPattern = pattern;
        CreateRule();
    }
}
