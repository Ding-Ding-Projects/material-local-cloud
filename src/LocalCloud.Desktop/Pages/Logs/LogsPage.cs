using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Logs;

/// <summary>The CloudWatch Logs console: log groups with streams, filters and tags, a live event viewer and an Insights query editor.</summary>
[Page("logs", 35, "logs.title", Icon = 0xe873)]
public sealed partial class LogsPage : ConsolePage
{
    private ListView<LogGroupInfo>? _groups;
    private List<LogGroupInfo> _known = [];
    private string _tab = "details";

    public override IReadOnlyDictionary<string, Str> Strings => LogsStrings.All;
    protected override string DefaultSection => "groups";
    protected override string ProductKey => "logs.title";
    private LogsOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("logs.group.logs"), [new("groups", Loc.T("logs.nav.groups"), _known.Count == 0 ? null : _known.Count), new("events", Loc.T("logs.nav.events"))]),
        new(Loc.T("logs.group.insights"), [new("insights", Loc.T("logs.nav.insights"))]),
    ];

    protected override FrameworkElement Section(string key) => key switch { "events" => EventsSection(), "insights" => InsightsSection(), _ => GroupsSection() };

    private static string Retention(int? days) => days is { } d ? d.ToString(CultureInfo.InvariantCulture) + " d" : "-";

    private async Task LoadKnownThenRebuild(string section)
    {
        try
        {
            var list = await Ops.GroupsAsync();
            if (list.Count == 0) return;
            _known = list;
            if (CurrentSection == section) Go(section);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
    }

    // ---- groups ---------------------------------------------------------------------------------------------

    private FrameworkElement GroupsSection()
    {
        Column<LogGroupInfo>[] columns =
        [
            new("name", Loc.T("logs.col.name"), g => g.Name, 0, IsLink: true),
            new("retention", Loc.T("logs.col.retention"), g => g.Retention is { } d ? Loc.T("logs.days", d) : Loc.T("logs.never"), 160, LiteralText: false, Sort: g => g.Retention ?? int.MaxValue),
            new("bytes", Loc.T("logs.col.bytes"), g => K.Bytes(g.Bytes), 110, Mono: true, Sort: g => g.Bytes),
            new("created", Loc.T("kit.created"), g => K.Time(g.Created), 170, Mono: true, Default: false, Sort: g => g.Created),
            new("kms", Loc.T("logs.col.kms"), g => g.KmsKey.Length == 0 ? "-" : g.KmsKey, 0, Mono: true, Default: false),
        ];
        _groups = new ListView<LogGroupInfo>(this, Loc.T("logs.nav.groups"), columns, g => g.Name, "logs.groups", Loc.T("logs.filter"), Loc.T("logs.empty"), () => Ops.GroupsAsync(), Details);
        _groups.Loaded += list => { _known = list.ToList(); NavChanged?.Invoke(); };
        _groups.Table.EmptyAction = (Loc.T("logs.create"), CreateGroup);
        var table = _groups.Table;
        table.BulkActions.Add(new(Loc.T("logs.act.events"), s => { _evGroup = s[0].Name; Go("events"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("logs.act.retention"), s => SetRetention(s)));
        table.BulkActions.Add(new(Loc.T("logs.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteGroups(s)));
        OnReload(() => _ = _groups.ReloadAsync(true));
        _ = _groups.ReloadAsync(false);
        var create = Ui.Action(Loc.T("logs.create"), CreateGroup, "Filled", 0xe145);
        return Frame(Loc.T("logs.nav.groups"), Loc.T("logs.groups.help"), _groups.Split, null, () => Show(Loc.T("logs.title"), Ui.Text(Loc.T("logs.groups.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private async Task DeleteGroups(IReadOnlyList<LogGroupInfo> selected)
    {
        var facts = selected.Select(g => (Loc.T("logs.col.name"), g.Name)).Append((Loc.T("logs.col.bytes"), K.Bytes(selected.Sum(g => g.Bytes)))).ToList();
        var ok = await Destroy(Loc.T("logs.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("logs.confirm.deleteWarn"), facts, async () => { foreach (var g in selected) await Ops.DeleteGroupAsync(g.Name); });
        if (ok) { Say("good", Loc.T("logs.deleted", string.Join(", ", selected.Select(g => g.Name)))); await _groups!.ReloadAsync(false); }
    }

    private void SetRetention(IReadOnlyList<LogGroupInfo> selected)
    {
        var options = LogsOps.RetentionDays.Select(d => (d.ToString(CultureInfo.InvariantCulture), Loc.T("logs.days", d))).Prepend(("", Loc.T("logs.never"))).ToList();
        var pick = new Drop(options, selected[0].Retention?.ToString(CultureInfo.InvariantCulture) ?? "", Loc.T("logs.col.retention"));
        Form(Loc.T("logs.act.retention"), new StackPanel { Children = { K.Notice("info", Loc.T("logs.retention.help")), new Border { Height = 10 }, K.Field(Loc.T("logs.col.retention"), pick) } }, Loc.T("kit.save"), async () =>
        {
            foreach (var g in selected) await Ops.SetRetentionAsync(g.Name, pick.Value.Length == 0 ? null : int.Parse(pick.Value, CultureInfo.InvariantCulture));
            Say("good", Loc.T("logs.saved", string.Join(", ", selected.Select(g => g.Name))));
            return null;
        }, () => _ = _groups!.ReloadAndReopenAsync());
    }

    private void CreateGroup()
    {
        var name = K.Line("", Loc.T("logs.col.name")); name.MinWidth = 320;
        var retention = new Drop(LogsOps.RetentionDays.Select(d => (d.ToString(CultureInfo.InvariantCulture), Loc.T("logs.days", d))).Prepend(("", Loc.T("logs.never"))).ToList(), "", Loc.T("logs.col.retention"));
        var kms = K.Line("", Loc.T("logs.col.kms"));
        var tags = new TagEditor();
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("logs.create"), Loc.T("logs.create.info")), K.Field(Loc.T("logs.col.name"), name, Loc.T("logs.create.nameHint")), K.Field(Loc.T("logs.col.retention"), retention), K.Field(Loc.T("logs.col.kms"), kms, Loc.T("logs.create.kmsHint")), K.Field(Loc.T("kit.tags"), tags) } };
        Form(Loc.T("logs.create"), body, Loc.T("kit.create"), async () =>
        {
            var n = name.Text.Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(n, @"^[\.\-_/#A-Za-z0-9]{1,512}$")) return Loc.T("logs.create.nameBad");
            if (_known.Any(g => g.Name == n)) return Loc.T("logs.create.used");
            await Ops.CreateGroupAsync(n, tags.Tags, kms.Text);
            if (retention.Value.Length > 0) await Ops.SetRetentionAsync(n, int.Parse(retention.Value, CultureInfo.InvariantCulture));
            Say("good", Loc.T("logs.created", n));
            _ = ReloadAndSelect(n);
            return null;
        }, null, 640);
    }

    private async Task ReloadAndSelect(string name)
    {
        if (_groups is null) return;
        await _groups.ReloadAsync(false);
        _groups.Table.Activate(name);
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement Details(LogGroupInfo g)
    {
        var name = Ui.Heading(g.Name); name.Tag = "literal";
        var tabs = new TabStrip(
        [
            ("details", Loc.T("logs.tab.details"), () => DetailsTab(g)), ("streams", Loc.T("logs.tab.streams"), () => StreamsTab(g)),
            ("metric", Loc.T("logs.tab.metric"), () => MetricTab(g)), ("subscription", Loc.T("logs.tab.subscription"), () => SubscriptionTab(g)), ("tags", Loc.T("kit.tags"), () => TagsTab(g)),
        ], _tab);
        tabs.Changed += k => _tab = k;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(name); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement DetailsTab(LogGroupInfo g)
    {
        var props = K.Props([(Loc.T("logs.col.retention"), g.Retention is { } d ? Loc.T("logs.days", d) : Loc.T("logs.never"), false), (Loc.T("logs.col.bytes"), K.Bytes(g.Bytes), true), (Loc.T("kit.created"), K.Time(g.Created), true), (Loc.T("logs.col.kms"), g.KmsKey.Length == 0 ? "-" : g.KmsKey, true)], 4);
        var events = Ui.Action(Loc.T("logs.act.events"), () => { _evGroup = g.Name; Go("events"); }, "Filled", 0xe8b6);
        var retention = Ui.Action(Loc.T("logs.act.retention"), () => SetRetention([g]), "Outlined", 0xe3c9);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Copyable(Loc.T("kit.arn"), g.Arn, Context), props, K.Buttons(events, retention) } };
    }

    private FrameworkElement StreamsTab(LogGroupInfo g)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var streams = await new LogsOps(Client!).StreamsAsync(g.Name);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    if (streams.Count == 0) host.Children.Add(Ui.Muted(Loc.T("logs.streams.none")));
                    foreach (var s in streams)
                    {
                        var stream = s;
                        var del = Ui.IconButton(0xe872, Loc.T("logs.streams.delete", stream.Name), async () =>
                        {
                            var ok = await Destroy(Loc.T("logs.confirm.stream", stream.Name), Loc.T("logs.confirm.streamWarn"), [(Loc.T("logs.col.name"), g.Name), (Loc.T("logs.stream"), stream.Name)], () => Ops.DeleteStreamAsync(g.Name, stream.Name));
                            if (ok) { Say("good", Loc.T("logs.streams.deleted", stream.Name)); Load(); }
                        });
                        var view = Ui.IconButton(0xe8b6, Loc.T("logs.streams.view", stream.Name), () => { _evGroup = g.Name; _evStream = stream.Name; Go("events"); });
                        host.Children.Add(Line(stream.Name, K.Time(stream.LastEvent) + "  ·  " + K.Bytes(stream.Bytes), view, del));
                    }
                    var streamName = K.Line("", Loc.T("logs.stream")); var message = K.Line("", Loc.T("logs.message")); streamName.MinWidth = 180; message.MinWidth = 320;
                    var write = Ui.Action(Loc.T("logs.write"), async () =>
                    {
                        if (streamName.Text.Trim().Length == 0 || message.Text.Length == 0) { Say("warn", Loc.T("logs.writeBad")); return; }
                        if (await Do(() => Ops.WriteAsync(g.Name, streamName.Text.Trim(), message.Text), Loc.T("logs.written"))) { message.Text = ""; Load(); }
                    }, "Filled", 0xe163);
                    host.Children.Add(K.Divider());
                    host.Children.Add(K.Field(Loc.T("logs.writeTitle"), new WrapPanel { Children = { Margin(streamName), Margin(message), write } }, Loc.T("logs.writeHint")));
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return host;
    }

    private static FrameworkElement Margin(FrameworkElement e) { e.Margin = new Thickness(0, 0, 8, 6); return e; }

    private static FrameworkElement Line(string title, string detail, params UIElement[] actions)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        var t = Ui.Text(title, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); t.Tag = "literal"; text.Children.Add(t);
        if (detail.Length > 0) { var d = Ui.Text(detail, Tokens.Type.Caption, "Mut", mono: true, wrap: false); d.Tag = "literal"; text.Children.Add(d); }
        var buttons = Ui.Row(actions); Grid.SetColumn(buttons, 1);
        grid.Children.Add(text); grid.Children.Add(buttons);
        return grid;
    }

    private FrameworkElement MetricTab(LogGroupInfo g)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var filters = await new LogsOps(Client!).MetricFiltersAsync(g.Name);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    host.Children.Add(Ui.Muted(Loc.T("logs.metric.help")));
                    if (filters.Count == 0) host.Children.Add(Ui.Muted(Loc.T("logs.metric.none")));
                    foreach (var f in filters)
                    {
                        var filter = f;
                        var del = Ui.IconButton(0xe872, Loc.T("logs.filter.delete", f.Name), async () =>
                        {
                            var ok = await Destroy(Loc.T("logs.confirm.filter", filter.Name), Loc.T("logs.confirm.filterWarn"), [(Loc.T("logs.col.name"), g.Name), (Loc.T("logs.filter.name"), filter.Name)], () => Ops.DeleteMetricFilterAsync(g.Name, filter.Name));
                            if (ok) { Say("good", Loc.T("logs.filter.deleted", filter.Name)); Load(); }
                        });
                        host.Children.Add(Line(f.Name, $"{f.Pattern}  →  {f.Namespace}/{f.Metric} = {f.Value}", del));
                    }
                    host.Children.Add(K.Buttons(Ui.Action(Loc.T("logs.metric.create"), () => PutMetric(g, Load), "Outlined", 0xe145)));
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return host;
    }

    private static readonly string[] PatternExamples = ["ERROR", "?ERROR ?WARN", "\"connection refused\"", "{ $.level = \"error\" }", "{ $.latency > 200 }", "[ip, user, status=500]"];

    private FrameworkElement PatternBox(TextBox pattern)
    {
        var drop = new Drop(PatternExamples.Select(p => (p, p)).Prepend(("", Loc.T("logs.examples"))).ToList(), "", Loc.T("logs.examples"), literal: true, minWidth: 220);
        drop.Changed += v => { if (v.Length > 0) pattern.Text = v; drop.Set(""); };
        return drop;
    }

    private void PutMetric(LogGroupInfo g, Action reload)
    {
        var name = K.Line("", Loc.T("logs.filter.name")); var pattern = K.Line("ERROR", Loc.T("logs.filter.pattern")); pattern.MinWidth = 320;
        var metric = K.Line("", Loc.T("logs.metric.name")); var ns = K.Line("", Loc.T("logs.metric.namespace")); var value = K.Line("1", Loc.T("logs.metric.value"));
        var sample = K.Code("INFO fine\nERROR bad\nERROR worse", Loc.T("logs.test.sample"), 80);
        var testResult = Ui.Text("", Tokens.Type.Body, "Tx"); testResult.Tag = "literal";
        var test = Ui.Action(Loc.T("logs.test"), async () =>
        {
            try { var m = await Ops.TestPatternAsync(pattern.Text, sample.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.TrimEnd('\r')).ToList()); testResult.Text = Loc.T("logs.test.result", m.Count); testResult.Tag = null; }
            catch (Exception e) when (e is not OperationCanceledException) { testResult.Text = Describe(e); testResult.Tag = "literal"; }
        }, "Outlined", 0xe86c);
        var body = new StackPanel
        {
            Children = { K.Field(Loc.T("logs.filter.name"), name), K.Field(Loc.T("logs.filter.pattern"), Ui.Row(pattern, new Border { Width = 8 }, PatternBox(pattern))), K.Field(Loc.T("logs.metric.name"), metric), K.Field(Loc.T("logs.metric.namespace"), ns), K.Field(Loc.T("logs.metric.value"), value, Loc.T("logs.metric.valueHint")), K.Field(Loc.T("logs.test.sample"), sample), K.Buttons(test), testResult },
        };
        Form(Loc.T("logs.metric.create"), body, Loc.T("kit.save"), async () =>
        {
            if (name.Text.Trim().Length == 0 || metric.Text.Trim().Length == 0 || ns.Text.Trim().Length == 0) return Loc.T("logs.metric.bad");
            await Ops.PutMetricFilterAsync(g.Name, new MetricFilterInfo(name.Text.Trim(), pattern.Text, metric.Text.Trim(), ns.Text.Trim(), value.Text.Trim()));
            Say("good", Loc.T("logs.saved", g.Name));
            return null;
        }, reload, 700);
    }

    private FrameworkElement SubscriptionTab(LogGroupInfo g)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var filters = await new LogsOps(Client!).SubscriptionsAsync(g.Name);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    host.Children.Add(Ui.Muted(Loc.T("logs.sub.help")));
                    if (filters.Count == 0) host.Children.Add(Ui.Muted(Loc.T("logs.sub.none")));
                    foreach (var f in filters)
                    {
                        var filter = f;
                        var del = Ui.IconButton(0xe872, Loc.T("logs.filter.delete", f.Name), async () =>
                        {
                            var ok = await Destroy(Loc.T("logs.confirm.filter", filter.Name), Loc.T("logs.confirm.filterWarn"), [(Loc.T("logs.col.name"), g.Name), (Loc.T("logs.filter.name"), filter.Name)], () => Ops.DeleteSubscriptionAsync(g.Name, filter.Name));
                            if (ok) { Say("good", Loc.T("logs.filter.deleted", filter.Name)); Load(); }
                        });
                        host.Children.Add(Line(f.Name, $"{(f.Pattern.Length == 0 ? "*" : f.Pattern)}  →  {f.Destination}", del));
                    }
                    host.Children.Add(K.Buttons(Ui.Action(Loc.T("logs.sub.create"), () => PutSubscription(g, Load), "Outlined", 0xe145)));
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return host;
    }

    private void PutSubscription(LogGroupInfo g, Action reload)
    {
        var name = K.Line("", Loc.T("logs.filter.name")); var pattern = K.Line("", Loc.T("logs.filter.pattern")); pattern.MinWidth = 320;
        var destination = K.Line("", Loc.T("logs.sub.destination")); destination.MinWidth = 420; var role = K.Line("", Loc.T("logs.sub.role")); role.MinWidth = 420;
        var body = new StackPanel { Children = { K.Field(Loc.T("logs.filter.name"), name), K.Field(Loc.T("logs.filter.pattern"), Ui.Row(pattern, new Border { Width = 8 }, PatternBox(pattern)), Loc.T("logs.sub.patternHint")), K.Field(Loc.T("logs.sub.destination"), destination, Loc.T("logs.sub.destinationHint")), K.Field(Loc.T("logs.sub.role"), role) } };
        Form(Loc.T("logs.sub.create"), body, Loc.T("kit.save"), async () =>
        {
            if (name.Text.Trim().Length == 0 || !destination.Text.Trim().StartsWith("arn:", StringComparison.Ordinal)) return Loc.T("logs.sub.bad");
            await Ops.PutSubscriptionAsync(g.Name, new SubscriptionInfo(name.Text.Trim(), pattern.Text, destination.Text.Trim(), role.Text.Trim()));
            Say("good", Loc.T("logs.saved", g.Name));
            return null;
        }, reload, 700);
    }

    private FrameworkElement TagsTab(LogGroupInfo g)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Render(IEnumerable<(string, string)> tags)
        {
            host.Children.Clear();
            var editor = new TagEditor(tags);
            host.Children.Add(editor); host.Children.Add(new Border { Height = 8 });
            host.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(g.Name, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161));
        }
        Render([]);
        _ = Task.Run(async () =>
        {
            try { var t = await new LogsOps(Client!).TagsAsync(g.Name); await Application.Current.Dispatcher.InvokeAsync(() => Render(t.Select(x => (x.Key, x.Value)))); }
            catch (Exception) { }
        });
        return host;
    }
}
