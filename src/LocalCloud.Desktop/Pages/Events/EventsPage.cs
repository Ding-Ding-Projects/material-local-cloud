using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Events;

/// <summary>The EventBridge console: buses, rules with a pattern editor that tests as you type, schedules with their next runs, archives and replays.</summary>
[Page("eventbridge", 37, "ev.title", Icon = 0xe9f4)]
public sealed partial class EventsPage : ConsolePage
{
    private ListView<BusInfo>? _busList;
    private ListView<RuleInfo>? _ruleList;
    private List<BusInfo> _buses = [];
    private string _bus = "default";
    private string _ruleTab = "overview", _busTab = "details";
    private string? _labPattern;

    public override IReadOnlyDictionary<string, Str> Strings => EventsStrings.All;
    protected override string DefaultSection => "rules";
    protected override string ProductKey => "ev.title";
    private EventsOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("ev.group.events"), [new("rules", Loc.T("ev.nav.rules")), new("buses", Loc.T("ev.nav.buses"), _buses.Count == 0 ? null : _buses.Count)]),
        new(Loc.T("ev.group.schedules"), [new("schedules", Loc.T("ev.nav.schedules"))]),
        new(Loc.T("ev.group.history"), [new("archives", Loc.T("ev.nav.archives")), new("replays", Loc.T("ev.nav.replays"))]),
        new(Loc.T("ev.group.tools"), [new("lab", Loc.T("ev.nav.lab"))]),
    ];

    protected override FrameworkElement Section(string key) => key switch
    {
        "buses" => BusesSection(), "schedules" => SchedulesSection(), "archives" => ArchivesSection(), "replays" => ReplaysSection(), "lab" => LabSection(), _ => RulesSection(),
    };

    private static FrameworkElement Pad(FrameworkElement e) { e.Margin = new Thickness(0, 0, 16, 0); return e; }

    private async Task LoadBusesThenRebuild(string section)
    {
        try
        {
            var list = await Ops.BusesAsync();
            if (list.Count == 0) return;
            _buses = list;
            if (CurrentSection == section) Go(section);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
    }

    // ---- buses ----------------------------------------------------------------------------------------------

    private FrameworkElement BusesSection()
    {
        Column<BusInfo>[] columns =
        [
            new("name", Loc.T("ev.col.bus"), b => b.Name, 0, IsLink: true),
            new("description", Loc.T("kit.description"), b => b.Description.Length == 0 ? "-" : b.Description, 0, LiteralText: false),
            new("policy", Loc.T("ev.col.policy"), b => b.Policy.Length == 0 ? Loc.T("kit.no") : Loc.T("kit.yes"), 110, LiteralText: false, Default: false),
        ];
        _busList = new ListView<BusInfo>(this, Loc.T("ev.nav.buses"), columns, b => b.Name, "ev.buses", Loc.T("ev.buses.filter"), Loc.T("ev.buses.empty"), () => Ops.BusesAsync(), BusDetails);
        _busList.Loaded += list => { _buses = list.ToList(); NavChanged?.Invoke(); };
        var table = _busList.Table;
        table.BulkActions.Add(new(Loc.T("ev.act.rules"), s => { _bus = s[0].Name; Go("rules"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("ev.act.send"), s => SendEvent(s[0].Name), Single: true));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteBuses(s)));
        OnReload(() => _ = _busList.ReloadAsync(true));
        _ = _busList.ReloadAsync(false);
        var create = Ui.Action(Loc.T("ev.bus.create"), CreateBus, "Filled", 0xe145);
        return Frame(Loc.T("ev.nav.buses"), Loc.T("ev.buses.help"), _busList.Split, null, () => Show(Loc.T("ev.title"), Ui.Text(Loc.T("ev.buses.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private void CreateBus()
    {
        var name = K.Line("", Loc.T("ev.col.bus")); name.MinWidth = 320; var description = K.Line("", Loc.T("kit.description"), literal: false); var tags = new TagEditor();
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("ev.bus.create"), Loc.T("ev.bus.create.info")), K.Field(Loc.T("ev.col.bus"), name, Loc.T("ev.bus.nameHint")), K.Field(Loc.T("kit.description"), description), K.Field(Loc.T("kit.tags"), tags) } };
        Form(Loc.T("ev.bus.create"), body, Loc.T("kit.create"), async () =>
        {
            var n = name.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\.\-_A-Za-z0-9]{1,256}$") || n == "default" || n.StartsWith("aws.", StringComparison.Ordinal)) return Loc.T("ev.bus.nameBad");
            if (_buses.Any(b => b.Name == n)) return Loc.T("ev.bus.used");
            await Ops.CreateBusAsync(n, description.Text.Trim(), tags.Tags);
            Say("good", Loc.T("ev.bus.created", n));
            _ = SelectBus(n);
            return null;
        }, null, 640);
    }

    private async Task SelectBus(string name)
    {
        if (_busList is null) return;
        await _busList.ReloadAsync(false);
        _busList.Table.Activate(name);
    }

    private async Task DeleteBuses(IReadOnlyList<BusInfo> selected)
    {
        if (selected.Any(b => b.Name == "default")) { Say("warn", Loc.T("ev.bus.noDefault")); return; }
        var facts = selected.Select(b => (Loc.T("ev.col.bus"), b.Name)).ToList();
        var ok = await Destroy(Loc.T("ev.bus.confirm", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("ev.bus.confirmWarn"), facts, async () => { foreach (var b in selected) await Ops.DeleteBusAsync(b.Name); });
        if (ok) { Say("good", Loc.T("ev.bus.deleted", string.Join(", ", selected.Select(b => b.Name)))); await _busList!.ReloadAsync(false); }
    }

    private FrameworkElement BusDetails(BusInfo bus)
    {
        var title = Ui.Heading(bus.Name); title.Tag = "literal";
        var tabs = new TabStrip([("details", Loc.T("kit.details"), () => BusOverview(bus)), ("policy", Loc.T("ev.tab.policy"), () => BusPolicy(bus))], _busTab);
        tabs.Changed += k => _busTab = k;
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { title, new Border { Height = 8 }, tabs } });
    }

    private FrameworkElement BusOverview(BusInfo bus)
    {
        var rules = Ui.Action(Loc.T("ev.act.rules"), () => { _bus = bus.Name; Go("rules"); }, "Filled", 0xe8b6);
        var send = Ui.Action(Loc.T("ev.act.send"), () => SendEvent(bus.Name), "Outlined", 0xe163);
        var props = K.Props([(Loc.T("kit.description"), bus.Description.Length == 0 ? "-" : bus.Description, true), (Loc.T("kit.created"), bus.Created.Year > 1 ? K.Time(bus.Created) : "-", true)], 2);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Copyable(Loc.T("kit.arn"), bus.Arn, Context), props, K.Buttons(rules, send) } };
    }

    private FrameworkElement BusPolicy(BusInfo bus)
    {
        var text = bus.Policy.Length == 0 ? Loc.T("ev.policy.none") : K.Pretty(bus.Policy);
        var code = K.Code(text, Loc.T("ev.tab.policy"), 160, readOnly: true);
        var allow = Ui.Action(Loc.T("ev.policy.allow"), () => AllowAccount(bus), "Filled", 0xe145);
        var revoke = Ui.Action(Loc.T("ev.policy.revoke"), () => RevokeStatement(bus), "Outlined", 0xe5cd);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Notice("info", Loc.T("ev.policy.info")), new Border { Height = 8 }, code, new Border { Height = 8 }, K.Buttons(allow, revoke) } };
    }

    private void AllowAccount(BusInfo bus)
    {
        var sid = K.Line("allow-account", Loc.T("ev.policy.sid")); var principal = K.Line("", Loc.T("ev.policy.principal"), "111122223333 or *");
        Form(Loc.T("ev.policy.allow"), new StackPanel { Children = { K.Field(Loc.T("ev.policy.sid"), sid), K.Field(Loc.T("ev.policy.principal"), principal, Loc.T("ev.policy.principalHint")) } }, Loc.T("kit.add"), async () =>
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(principal.Text.Trim(), @"^(\*|\d{12})$")) return Loc.T("ev.policy.principalBad");
            await Ops.AllowAsync(bus.Name, sid.Text.Trim(), principal.Text.Trim());
            Say("good", Loc.T("ev.policy.added", principal.Text.Trim()));
            return null;
        }, () => _ = _busList!.ReloadAndReopenAsync());
    }

    private void RevokeStatement(BusInfo bus)
    {
        var sid = K.Line("", Loc.T("ev.policy.sid"));
        Form(Loc.T("ev.policy.revoke"), new StackPanel { Children = { K.Field(Loc.T("ev.policy.sid"), sid) } }, Loc.T("kit.remove"), async () =>
        {
            if (sid.Text.Trim().Length == 0) return Loc.T("ev.policy.sidNeeded");
            await Ops.RevokeAsync(bus.Name, sid.Text.Trim());
            Say("good", Loc.T("ev.policy.removed", sid.Text.Trim()));
            return null;
        }, () => _ = _busList!.ReloadAndReopenAsync());
    }

    private void SendEvent(string bus)
    {
        var source = K.Line("shop.orders", Loc.T("ev.send.source")); var type = K.Line("Order Placed", Loc.T("ev.send.type"));
        var detail = K.Code("{\n  \"state\": \"Paid\",\n  \"amount\": 42.5\n}", Loc.T("ev.send.detail"), 120);
        Form(Loc.T("ev.act.send"), new StackPanel { Children = { K.InfoCard(Loc.T("ev.act.send"), Loc.T("ev.send.info", bus)), K.Field(Loc.T("ev.send.source"), source), K.Field(Loc.T("ev.send.type"), type), K.Field(Loc.T("ev.send.detail"), detail) } }, Loc.T("ev.send.go"), async () =>
        {
            var result = await Ops.PutEventAsync(bus, source.Text.Trim(), type.Text.Trim(), K.Compact(detail.Text));
            if (result.Error is { } e) return e;
            Say("good", Loc.T("ev.send.done", result.EventId ?? ""));
            return null;
        }, null, 640);
    }

    // ---- rules ----------------------------------------------------------------------------------------------

    private static FrameworkElement RuleState(RuleInfo r) => StatusIndicator.Create(r.State == "ENABLED" ? "good" : "stopped", Loc.T(r.State == "ENABLED" ? "ev.state.on" : "ev.state.off"));

    private static string Trigger(RuleInfo r) => r.Schedule.Length > 0 ? r.Schedule : K.Compact(r.Pattern);

    private FrameworkElement RulesSection()
    {
        if (_buses.Count == 0 && Client is not null) _ = LoadBusesThenRebuild("rules");
        if (_buses.Count > 0 && _buses.All(b => b.Name != _bus)) _bus = "default";
        var busPick = new Drop((_buses.Count == 0 ? [new BusInfo("default", "", "", "", default)] : _buses).Select(b => (b.Name, b.Name)).ToList(), _bus, Loc.T("ev.col.bus"), literal: true, minWidth: 220);
        busPick.Changed += v => { _bus = v; Go("rules"); };
        Column<RuleInfo>[] columns =
        [
            new("name", Loc.T("ev.col.rule"), r => r.Name, 0, IsLink: true),
            new("state", Loc.T("kit.status"), r => r.State, 130, Cell: RuleState, LiteralText: false),
            new("trigger", Loc.T("ev.col.trigger"), Trigger, 0, Mono: true),
            new("description", Loc.T("kit.description"), r => r.Description.Length == 0 ? "-" : r.Description, 0, Default: false, LiteralText: false),
        ];
        var bus = _bus;
        _ruleList = new ListView<RuleInfo>(this, Loc.T("ev.nav.rules"), columns, r => r.Id, "ev.rules", Loc.T("ev.rules.filter"), Loc.T("ev.rules.empty"), () => Ops.RulesAsync(bus), RuleDetails);
        _ruleList.Table.EmptyAction = (Loc.T("ev.rule.create"), CreateRule);
        var table = _ruleList.Table;
        table.BulkActions.Add(new(Loc.T("ev.rule.enable"), s => _ = ToggleRules(s, true)));
        table.BulkActions.Add(new(Loc.T("ev.rule.disable"), s => _ = ToggleRules(s, false)));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteRules(s)));
        OnReload(() => _ = _ruleList.ReloadAsync(true));
        _ = _ruleList.ReloadAsync(false);
        var create = Ui.Action(Loc.T("ev.rule.create"), CreateRule, "Filled", 0xe145);
        var send = Ui.Action(Loc.T("ev.act.send"), () => SendEvent(_bus), "Outlined", 0xe163);
        var body = new StackPanel { Children = { K.Field(Loc.T("ev.col.bus"), busPick), _ruleList.Split } };
        return Frame(Loc.T("ev.nav.rules"), Loc.T("ev.rules.help"), body, null, () => Show(Loc.T("ev.title"), Ui.Text(Loc.T("ev.rules.help"))), table.RefreshButton(), table.ActionsButton(), send, create);
    }

    private async Task ToggleRules(IReadOnlyList<RuleInfo> selected, bool enabled)
    {
        if (await Do(async () => { foreach (var r in selected) await Ops.ToggleRuleAsync(r.Bus, r.Name, enabled); }, Loc.T(enabled ? "ev.rule.enabled" : "ev.rule.disabled", selected.Count))) await _ruleList!.ReloadAndReopenAsync();
    }

    private async Task DeleteRules(IReadOnlyList<RuleInfo> selected)
    {
        var facts = selected.Select(r => (Loc.T("ev.col.rule"), r.Name)).ToList();
        var ok = await Destroy(Loc.T("ev.rule.confirm", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("ev.rule.confirmWarn"), facts, async () => { foreach (var r in selected) await Ops.DeleteRuleAsync(r.Bus, r.Name); });
        if (ok) { Say("good", Loc.T("ev.rule.deleted", string.Join(", ", selected.Select(r => r.Name)))); await (_ruleList?.ReloadAsync(false) ?? Task.CompletedTask); }
    }

    private void CreateRule()
    {
        var name = K.Line("", Loc.T("ev.col.rule")); name.MinWidth = 320; var description = K.Line("", Loc.T("kit.description"), literal: false); description.MinWidth = 380;
        var kind = "pattern";
        var lab = new PatternLab(() => Client is null ? null : Ops, _labPattern is { Length: > 0 } seed ? K.Pretty(seed) : "{\n  \"source\": [\"shop.orders\"]\n}", EventsOps.SampleEvent, 110);
        var schedule = K.Line("rate(5 minutes)", Loc.T("ev.col.schedule")); schedule.MinWidth = 320;
        var runs = Ui.Text("", Tokens.Type.Label, "Mut"); runs.Tag = "literal";
        void Preview() { runs.Text = NextRunsText(schedule.Text.Trim(), 3); }
        schedule.TextChanged += (_, _) => Preview(); Preview();
        var scheduleBox = new StackPanel { Visibility = Visibility.Collapsed, Children = { K.Field(Loc.T("ev.col.schedule"), schedule, Loc.T("ev.schedule.hint")), runs } };
        var patternBox = new StackPanel { Children = { lab } };
        var target = K.Line("", Loc.T("ev.rule.target")); target.MinWidth = 380;
        var segments = Ui.Segments([("pattern", Loc.T("ev.rule.byPattern")), ("schedule", Loc.T("ev.rule.bySchedule"))], kind, v => { kind = v; patternBox.Visibility = v == "pattern" ? Visibility.Visible : Visibility.Collapsed; scheduleBox.Visibility = v == "schedule" ? Visibility.Visible : Visibility.Collapsed; }, Loc.T("ev.rule.kind"));
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("ev.rule.create"), Loc.T("ev.rule.create.info", _bus)), K.Field(Loc.T("ev.col.rule"), name), K.Field(Loc.T("kit.description"), description), K.Field(Loc.T("ev.rule.kind"), segments), patternBox, scheduleBox, K.Field(Loc.T("ev.rule.target"), target, Loc.T("ev.rule.targetHint")) } };
        Form(Loc.T("ev.rule.create"), body, Loc.T("kit.create"), async () =>
        {
            var n = name.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\.\-_A-Za-z0-9]{1,64}$")) return Loc.T("ev.rule.nameBad");
            if (kind == "schedule" && _bus != "default") return Loc.T("ev.rule.scheduleDefault");
            if (kind == "pattern" && lab.Problem is { } p) return p;
            await Ops.PutRuleAsync(_bus, n, kind == "pattern" ? K.Compact(lab.Pattern.Text) : null, kind == "schedule" ? schedule.Text.Trim() : null, true, description.Text.Trim());
            if (target.Text.Trim().Length > 0) await Ops.PutTargetAsync(_bus, n, new TargetInfo("target-1", target.Text.Trim(), "", "", "", new Dictionary<string, string>(), "", null, ""));
            Say("good", Loc.T("ev.rule.created", n));
            _ = ReloadAndSelectRule(n);
            return null;
        }, null, 820);
    }

    private async Task ReloadAndSelectRule(string name)
    {
        if (_ruleList is null) return;
        await _ruleList.ReloadAsync(false);
        _ruleList.Table.Activate(_bus + "/" + name);
    }

    private FrameworkElement RuleDetails(RuleInfo rule)
    {
        var title = Ui.Heading(rule.Name); title.Tag = "literal";
        var tabs = new TabStrip([("overview", Loc.T("ev.tab.overview"), () => RuleOverview(rule)), ("targets", Loc.T("ev.tab.targets"), () => TargetsTab(rule))], _ruleTab);
        tabs.Changed += k => _ruleTab = k;
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { title, RuleState(rule), new Border { Height = 8 }, tabs } });
    }

    private FrameworkElement RuleOverview(RuleInfo rule)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        host.Children.Add(K.Copyable(Loc.T("kit.arn"), rule.Arn, Context));
        host.Children.Add(K.Props([(Loc.T("ev.col.bus"), rule.Bus, true), (Loc.T("kit.description"), rule.Description.Length == 0 ? "-" : rule.Description, true)], 2));
        var buttons = new List<UIElement>();
        if (rule.Schedule.Length > 0)
        {
            host.Children.Add(K.Props([(Loc.T("ev.col.schedule"), rule.Schedule, true)], 1));
            host.Children.Add(K.Field(Loc.T("ev.runs.title"), Ui.Text(NextRunsText(rule.Schedule, 5), Tokens.Type.Label, "Tx", mono: true).Tagged(), Loc.T("ev.runs.hint")));
        }
        else
        {
            host.Children.Add(K.Field(Loc.T("ev.lab.pattern"), K.Code(K.Pretty(rule.Pattern), Loc.T("ev.lab.pattern"), 120, readOnly: true)));
            buttons.Add(Ui.Action(Loc.T("ev.rule.test"), () => { _labPattern = rule.Pattern; Go("lab"); }, "Tonal", 0xe86c));
        }
        buttons.Add(Ui.Action(rule.State == "ENABLED" ? Loc.T("ev.rule.disable") : Loc.T("ev.rule.enable"), () => _ = ToggleRules([rule], rule.State != "ENABLED"), "Outlined", 0xe7f4));
        buttons.Add(Ui.Action(Loc.T("kit.delete"), () => _ = DeleteRules([rule]), "Quiet", 0xe872));
        host.Children.Add(K.Buttons([.. buttons]));
        return host;
    }

    private FrameworkElement TargetsTab(RuleInfo rule)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        async Task Load()
        {
            try
            {
                var targets = await Ops.TargetsAsync(rule.Bus, rule.Name);
                host.Children.Clear();
                if (targets.Count == 0) host.Children.Add(Ui.Muted(Loc.T("ev.targets.none")));
                foreach (var t in targets)
                {
                    var target = t;
                    var arn = Ui.Text(t.Arn, Tokens.Type.Body, "Tx", System.Windows.FontWeights.Medium, mono: true, wrap: true); arn.Tag = "literal";
                    var shape = t.Input.Length > 0 ? Loc.T("ev.target.constant") : t.InputPath.Length > 0 ? Loc.T("ev.target.path") + " " + t.InputPath : t.Template.Length > 0 ? Loc.T("ev.target.transform") : Loc.T("ev.target.whole");
                    var note = Ui.Text(t.Id + "  ·  " + shape + (t.DeadLetter.Length > 0 ? "  ·  " + Loc.T("ev.target.dlq") + " " + t.DeadLetter.Split(':')[^1] : ""), Tokens.Type.Caption, "Mut", mono: true, wrap: false); note.Tag = "literal";
                    var remove = Ui.IconButton(0xe872, Loc.T("ev.target.remove", t.Id), async () =>
                    {
                        var ok = await Destroy(Loc.T("ev.target.confirm", target.Id), Loc.T("ev.target.confirmWarn"), [(Loc.T("ev.col.rule"), rule.Name), (Loc.T("ev.target.id"), target.Id)], () => Ops.RemoveTargetAsync(rule.Bus, rule.Name, target.Id));
                        if (ok) { Say("good", Loc.T("ev.target.removed", target.Id)); await Load(); }
                    });
                    var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                    grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    grid.Children.Add(new StackPanel { Children = { arn, note } }); Grid.SetColumn(remove, 1); grid.Children.Add(remove);
                    host.Children.Add(grid);
                }
                host.Children.Add(K.Buttons(Ui.Action(Loc.T("ev.target.add"), () => AddTarget(rule, () => _ = Load()), "Filled", 0xe145)));
            }
            catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
        }
        host.Loaded += (_, _) => _ = Load();
        return host;
    }

    private void AddTarget(RuleInfo rule, Action done)
    {
        var arn = K.Line("", Loc.T("ev.target.arn")); arn.MinWidth = 420; var id = K.Line("target-" + DateTime.UtcNow.ToString("HHmmss", CultureInfo.InvariantCulture), Loc.T("ev.target.id"));
        var mode = new Drop([("whole", Loc.T("ev.target.whole")), ("constant", Loc.T("ev.target.constant")), ("path", Loc.T("ev.target.path")), ("transform", Loc.T("ev.target.transform"))], "whole", Loc.T("ev.target.input"), minWidth: 260);
        var value = K.Code("", Loc.T("ev.target.value"), 70); var paths = K.Code("{\n  \"who\": \"$.detail.customer.name\"\n}", Loc.T("ev.target.paths"), 80); var template = K.Line("Order from <who>", Loc.T("ev.target.template")); template.MinWidth = 380;
        var valueBox = K.Field(Loc.T("ev.target.value"), value, Loc.T("ev.target.valueHint")); var pathsBox = new StackPanel { Children = { K.Field(Loc.T("ev.target.paths"), paths, Loc.T("ev.target.pathsHint")), K.Field(Loc.T("ev.target.template"), template) } };
        valueBox.Visibility = Visibility.Collapsed; pathsBox.Visibility = Visibility.Collapsed;
        mode.Changed += v => { valueBox.Visibility = v is "constant" or "path" ? Visibility.Visible : Visibility.Collapsed; pathsBox.Visibility = v == "transform" ? Visibility.Visible : Visibility.Collapsed; };
        var dlq = K.Line("", Loc.T("ev.target.dlq")); dlq.MinWidth = 380; var attempts = K.Line("", Loc.T("ev.target.attempts"), "185"); var group = K.Line("", Loc.T("ev.target.group"));
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("ev.target.add"), Loc.T("ev.target.add.info")), K.Field(Loc.T("ev.target.arn"), arn, Loc.T("ev.target.arnHint")), K.Field(Loc.T("ev.target.id"), id), K.Field(Loc.T("ev.target.input"), mode), valueBox, pathsBox, K.Field(Loc.T("ev.target.dlq"), dlq, Loc.T("ev.target.dlqHint")), new WrapPanel { Children = { Pad(K.Field(Loc.T("ev.target.attempts"), attempts)), K.Field(Loc.T("ev.target.group"), group, Loc.T("ev.target.groupHint")) } } } };
        Form(Loc.T("ev.target.add"), body, Loc.T("kit.add"), async () =>
        {
            if (!arn.Text.Trim().StartsWith("arn:", StringComparison.Ordinal)) return Loc.T("ev.target.arnBad");
            int? n = null;
            if (attempts.Text.Trim().Length > 0) { if (!int.TryParse(attempts.Text.Trim(), out var parsed) || parsed is < 0 or > 185) return Loc.T("ev.target.attemptsBad"); n = parsed; }
            var map = new Dictionary<string, string>();
            if (mode.Value == "transform")
            {
                try { foreach (var (k, v) in System.Text.Json.Nodes.JsonNode.Parse(paths.Text)?.AsObject() ?? []) map[k] = v?.ToString() ?? ""; }
                catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { return Loc.T("ev.target.pathsBad"); }
            }
            var info = new TargetInfo(id.Text.Trim(), arn.Text.Trim(), mode.Value == "constant" ? K.Compact(value.Text) : "", mode.Value == "path" ? value.Text.Trim() : "", mode.Value == "transform" ? template.Text : "", map, dlq.Text.Trim(), n, group.Text.Trim());
            await Ops.PutTargetAsync(rule.Bus, rule.Name, info);
            Say("good", Loc.T("ev.target.added", info.Id));
            return null;
        }, done, 700);
    }
}

internal static class EventsUi
{
    public static TextBlock Tagged(this TextBlock t) { t.Tag = "literal"; return t; }
}
