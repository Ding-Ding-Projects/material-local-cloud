using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Sqs;

/// <summary>The SQS console: queues with details, a send and receive tool, and message moves out of dead-letter queues.</summary>
[Page("sqs", 30, "sqs.title", Icon = 0xe0ee)]
public sealed partial class SqsPage : ConsolePage
{
    private ListView<QueueInfo>? _queues;
    private List<QueueInfo> _known = [];
    private string _tab = "details";
    private string? _messageQueue;
    private readonly Dictionary<string, List<int>> _history = [];
    private Action? _redrawTrend;

    public override IReadOnlyDictionary<string, Str> Strings => SqsStrings.All;
    protected override string DefaultSection => "queues";
    protected override string ProductKey => "sqs.title";
    private SqsOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("sqs.group.queues"), [new("queues", Loc.T("sqs.nav.queues"), _known.Count)]),
        new(Loc.T("sqs.group.tools"), [new("messages", Loc.T("sqs.nav.messages")), new("moves", Loc.T("sqs.nav.moves"))]),
    ];

    protected override FrameworkElement Section(string key) => key switch
    {
        "messages" => MessagesSection(),
        "moves" => MovesSection(),
        _ => QueuesSection(),
    };

    // ---- queues ---------------------------------------------------------------------------------------------

    private FrameworkElement QueuesSection()
    {
        Column<QueueInfo>[] columns =
        [
            new("name", Loc.T("sqs.col.name"), q => q.Name, 0, IsLink: true),
            new("type", Loc.T("sqs.col.type"), q => q.Fifo ? Loc.T("sqs.fifo") : Loc.T("sqs.standard"), 100, LiteralText: false),
            new("available", Loc.T("sqs.col.available"), q => q.Available.ToString(CultureInfo.InvariantCulture), 110, Mono: true, Sort: q => q.Available),
            new("inflight", Loc.T("sqs.col.inflight"), q => q.InFlight.ToString(CultureInfo.InvariantCulture), 100, Mono: true, Sort: q => q.InFlight),
            new("delayed", Loc.T("sqs.col.delayed"), q => q.Delayed.ToString(CultureInfo.InvariantCulture), 90, Mono: true, Default: false, Sort: q => q.Delayed),
            new("visibility", Loc.T("sqs.col.visibility"), q => q.Visibility + " s", 130, Mono: true, Default: false, Sort: q => q.Visibility),
            new("created", Loc.T("sqs.col.created"), q => K.Time(q.Created), 170, Mono: true, Default: false, Sort: q => q.Created),
            new("arn", Loc.T("sqs.col.arn"), q => q.Arn, 0, Mono: true, Default: false),
        ];
        _queues = new ListView<QueueInfo>(this, Loc.T("sqs.title"), columns, q => q.Url, "sqs.queues", Loc.T("sqs.filter"), Loc.T("sqs.empty"), LoadQueues, Details);
        _queues.Table.EmptyAction = (Loc.T("sqs.create"), CreateQueue);
        _queues.Loaded += list => { _known = list.ToList(); NavChanged?.Invoke(); };
        _queues.Table.BulkActions.Add(new(Loc.T("sqs.act.send"), s => { _messageQueue = s[0].Url; Go("messages"); }, Single: true));
        _queues.Table.BulkActions.Add(new(Loc.T("sqs.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        _queues.Table.BulkActions.Add(new(Loc.T("sqs.act.copyUrl"), s => { Ui.CopyToClipboard(s[0].Url); Context.Notify(Loc.T("kit.copied", Loc.T("kit.url")), "good"); }, Single: true));
        _queues.Table.BulkActions.Add(new(Loc.T("sqs.act.purge"), s => _ = PurgeAsync(s)));
        _queues.Table.BulkActions.Add(new(Loc.T("sqs.act.delete"), s => _ = DeleteAsync(s)));
        OnReload(() => _ = _queues.ReloadAsync(true));
        _ = _queues.ReloadAsync(false);
        var create = Ui.Action(Loc.T("sqs.create"), CreateQueue, "Filled", 0xe145);
        return Frame(Loc.T("sqs.nav.queues"), Loc.T("sqs.queues.help"), _queues.Split, null, () => Show(Loc.T("sqs.title"), Ui.Text(Loc.T("sqs.queues.help"))), _queues.Table.RefreshButton(), _queues.Table.ActionsButton(), create);
    }

    private async Task<List<QueueInfo>> LoadQueues()
    {
        var list = await Ops.ListAsync();
        foreach (var q in list)
        {
            if (!_history.TryGetValue(q.Url, out var h)) _history[q.Url] = h = [];
            h.Add(q.Available); if (h.Count > 40) h.RemoveAt(0);
        }
        _redrawTrend?.Invoke();
        return list;
    }

    private async Task DeleteAsync(IReadOnlyList<QueueInfo> selected)
    {
        var facts = selected.Select(q => (Loc.T("kit.name"), q.Name)).Append((Loc.T("sqs.confirm.messages"), K.Num(selected.Sum(q => (long)q.Available + q.InFlight + q.Delayed)))).ToList();
        var title = Loc.T("sqs.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture));
        var ok = await Destroy(title, Loc.T("sqs.confirm.deleteWarn"), facts, async () => { foreach (var q in selected) await Ops.DeleteAsync(q.Url); });
        if (ok) { Say("good", Loc.T("sqs.deleted", string.Join(", ", selected.Select(q => q.Name)))); await _queues!.ReloadAsync(false); }
    }

    private async Task PurgeAsync(IReadOnlyList<QueueInfo> selected)
    {
        var facts = selected.Select(q => (Loc.T("kit.name"), q.Name)).Append((Loc.T("sqs.confirm.messages"), K.Num(selected.Sum(q => (long)q.Available + q.InFlight + q.Delayed)))).ToList();
        var title = Loc.T("sqs.confirm.purge", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture));
        var ok = await Destroy(title, Loc.T("sqs.confirm.purgeWarn"), facts, async () => { foreach (var q in selected) await Ops.PurgeAsync(q.Url); });
        if (ok) { Say("good", Loc.T("sqs.purged", string.Join(", ", selected.Select(q => q.Name)))); await _queues!.ReloadAsync(false); }
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement Details(QueueInfo q)
    {
        var name = Ui.Heading(q.Name); name.Tag = "literal";
        var head = Ui.Row(name, new Border { Width = 10 }, Ui.Pill(q.Fifo ? Loc.T("sqs.fifo") : Loc.T("sqs.standard"), "S3", "Dim"));
        var tabs = new TabStrip(
        [
            ("details", Loc.T("sqs.tab.details"), () => DetailsTab(q)),
            ("policy", Loc.T("sqs.tab.policy"), () => PolicyTab(q)),
            ("redrive", Loc.T("sqs.tab.redrive"), () => RedriveTab(q)),
            ("encryption", Loc.T("sqs.tab.encryption"), () => EncryptionTab(q)),
            ("tags", Loc.T("sqs.tab.tags"), () => TagsTab(q)),
            ("monitoring", Loc.T("sqs.tab.monitoring"), () => MonitoringTab(q)),
        ], _tab);
        tabs.Changed += key => _tab = key;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(head); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement DetailsTab(QueueInfo q)
    {
        var props = K.Props(
        [
            (Loc.T("sqs.col.type"), q.Fifo ? Loc.T("sqs.fifo") : Loc.T("sqs.standard"), false),
            (Loc.T("sqs.f.visibility"), q.Visibility.ToString(CultureInfo.InvariantCulture), true),
            (Loc.T("sqs.f.retention"), K.Num(q.Retention), true),
            (Loc.T("sqs.f.delay"), q.DelaySeconds.ToString(CultureInfo.InvariantCulture), true),
            (Loc.T("sqs.f.maxSize"), K.Num(q.MaxSize), true),
            (Loc.T("sqs.f.wait"), q.Wait.ToString(CultureInfo.InvariantCulture), true),
            (Loc.T("kit.created"), K.Time(q.Created), true),
            (Loc.T("sqs.f.modified"), K.Time(q.Modified), true),
        ], 4);
        var edit = Ui.Action(Loc.T("sqs.edit"), () => EditConfiguration(q), "Outlined", 0xe3c9);
        edit.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel
        {
            Margin = new Thickness(0, 12, 0, 0),
            Children = { K.Copyable(Loc.T("sqs.f.url"), q.Url, Context), K.Copyable(Loc.T("sqs.f.arn"), q.Arn, Context), props, edit },
        };
    }

    private void EditConfiguration(QueueInfo q)
    {
        var visibility = K.Line(q.Visibility.ToString(CultureInfo.InvariantCulture), Loc.T("sqs.f.visibility"));
        var retention = K.Line(q.Retention.ToString(CultureInfo.InvariantCulture), Loc.T("sqs.f.retention"));
        var delay = K.Line(q.DelaySeconds.ToString(CultureInfo.InvariantCulture), Loc.T("sqs.f.delay"));
        var size = K.Line(q.MaxSize.ToString(CultureInfo.InvariantCulture), Loc.T("sqs.f.maxSize"));
        var wait = K.Line(q.Wait.ToString(CultureInfo.InvariantCulture), Loc.T("sqs.f.wait"));
        var body = new StackPanel
        {
            Children =
            {
                K.Field(Loc.T("sqs.f.visibility"), visibility, "0 - 43200"), K.Field(Loc.T("sqs.f.retention"), retention, "60 - 1,209,600"),
                K.Field(Loc.T("sqs.f.delay"), delay, "0 - 900"), K.Field(Loc.T("sqs.f.maxSize"), size, "1,024 - 262,144"), K.Field(Loc.T("sqs.f.wait"), wait, "0 - 20"),
            },
        };
        Form(Loc.T("sqs.edit"), body, Loc.T("sqs.edit.save"), async () =>
        {
            var map = new Dictionary<string, string>();
            foreach (var (label, box, key, min, max) in new[]
            {
                (Loc.T("sqs.f.visibility"), visibility, "VisibilityTimeout", 0, 43200), (Loc.T("sqs.f.retention"), retention, "MessageRetentionPeriod", 60, 1209600),
                (Loc.T("sqs.f.delay"), delay, "DelaySeconds", 0, 900), (Loc.T("sqs.f.maxSize"), size, "MaximumMessageSize", 1024, 262144), (Loc.T("sqs.f.wait"), wait, "ReceiveMessageWaitTimeSeconds", 0, 20),
            })
            {
                if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < min || n > max) return Loc.T("sqs.range", label, min, max);
                map[key] = n.ToString(CultureInfo.InvariantCulture);
            }
            await Ops.SetAttributesAsync(q.Url, map);
            Say("good", Loc.T("sqs.saved", q.Name));
            return null;
        }, () => _ = _queues!.ReloadAndReopenAsync());
    }

    private FrameworkElement PolicyTab(QueueInfo q)
    {
        var account = Account;
        var editor = new PolicyEditor(Loc.T("sqs.tab.policy"), q.Policy.Length == 0 ? "" : K.Pretty(q.Policy), PolicyKind.Resource,
        [
            (Loc.T("sqs.policy.tSend"), SqsOps.AccessTemplate(q.Arn, account, "sqs:SendMessage")),
            (Loc.T("sqs.policy.tReceive"), SqsOps.AccessTemplate(q.Arn, account, "sqs:ReceiveMessage")),
            (Loc.T("sqs.policy.tAll"), SqsOps.AccessTemplate(q.Arn, account, "sqs:*")),
        ]);
        var save = Ui.Action(Loc.T("sqs.policy.save"), async () =>
        {
            if (editor.Text.Trim().Length > 0 && editor.Check() > 0) { Say("warn", Loc.T("sqs.policy.errors")); return; }
            var text = editor.Text.Trim().Length == 0 ? "" : K.Compact(editor.Text);
            if (await Do(() => Ops.SetAttributesAsync(q.Url, new Dictionary<string, string> { ["Policy"] = text }), Loc.T("sqs.saved", q.Name))) await _queues!.ReloadAndReopenAsync();
        }, "Filled", 0xe161);
        var remove = Ui.Action(Loc.T("sqs.policy.remove"), async () =>
        {
            if (await Do(() => Ops.SetAttributesAsync(q.Url, new Dictionary<string, string> { ["Policy"] = "" }), Loc.T("sqs.saved", q.Name))) await _queues!.ReloadAndReopenAsync();
        }, "Outlined");
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("sqs.policy.help")), new Border { Height = 8 }, editor, new Border { Height = 8 }, K.Buttons(save, remove) } };
    }

    private FrameworkElement RedriveTab(QueueInfo q)
    {
        var current = SqsOps.ParseRedrive(q.RedrivePolicy);
        var others = _known.Where(o => o.Url != q.Url).Select(o => (o.Arn, o.Name)).ToList();
        var enable = K.Check(Loc.T("sqs.rd.enable"), current is not null);
        var target = new Drop(others.Count == 0 ? [("", Loc.T("sqs.rd.pick"))] : others, current?.Arn ?? others.FirstOrDefault().Arn ?? "", Loc.T("sqs.rd.dlq"), literal: true, minWidth: 260);
        var max = K.Line((current?.Max ?? 10).ToString(CultureInfo.InvariantCulture), Loc.T("sqs.rd.max"));
        var save = Ui.Action(Loc.T("sqs.rd.save"), async () =>
        {
            string policy;
            if (enable.IsChecked == true)
            {
                if (target.Value.Length == 0) { Say("warn", Loc.T("sqs.rd.needQueue")); return; }
                if (!int.TryParse(max.Text.Trim(), out var n) || n is < 1 or > 1000) { Say("warn", Loc.T("sqs.rd.maxRange")); return; }
                policy = SqsOps.RedrivePolicy(target.Value, n);
            }
            else policy = "";
            if (await Do(() => Ops.SetAttributesAsync(q.Url, new Dictionary<string, string> { ["RedrivePolicy"] = policy }), Loc.T("sqs.saved", q.Name))) await _queues!.ReloadAndReopenAsync();
        }, "Filled", 0xe161);

        var allowValue = q.RedriveAllow.Contains("denyAll", StringComparison.Ordinal) ? "denyAll" : "allowAll";
        var allow = new Drop([("allowAll", Loc.T("sqs.rd.allowAll")), ("denyAll", Loc.T("sqs.rd.allowNone"))], allowValue, Loc.T("sqs.rd.allow"));
        allow.Changed += async v => await Do(() => Ops.SetAttributesAsync(q.Url, new Dictionary<string, string> { ["RedriveAllowPolicy"] = "{\"redrivePermission\":\"" + v + "\"}" }), Loc.T("sqs.saved", q.Name));

        var sources = new StackPanel { Children = { Ui.Muted(Loc.T("sqs.rd.noSources")) } };
        var move = Ui.Action(Loc.T("sqs.rd.move"), async () =>
        {
            string handle = "";
            if (await Do(async () => handle = await Ops.StartMoveAsync(q.Arn, null), null)) Say("good", Loc.T("sqs.rd.moveStarted", handle));
        }, "Outlined", 0xe5d5);
        _ = LoadSources(q, sources);
        return new StackPanel
        {
            Margin = new Thickness(0, 12, 0, 0),
            Children =
            {
                enable, K.Field(Loc.T("sqs.rd.dlq"), target), K.Field(Loc.T("sqs.rd.max"), max, "1 - 1000"), K.Buttons(save),
                K.Divider(), K.Field(Loc.T("sqs.rd.allow"), allow),
                K.Divider(), Ui.Text(Loc.T("sqs.rd.sources"), Tokens.Type.Body, "Tx", FontWeights.Medium), sources, new Border { Height = 8 },
                Ui.Muted(Loc.T("sqs.rd.moveHelp")), new Border { Height = 6 }, K.Buttons(move),
            },
        };
    }

    private async Task LoadSources(QueueInfo q, StackPanel host)
    {
        if (Client is null) return;
        try
        {
            var urls = await Ops.DeadLetterSourcesAsync(q.Url);
            if (urls.Count == 0) return;
            host.Children.Clear();
            foreach (var url in urls) { var t = Ui.Text(url[(url.LastIndexOf('/') + 1)..], Tokens.Type.Body, "Link", mono: true, wrap: false); t.Tag = "literal"; host.Children.Add(t); }
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
    }

    private FrameworkElement EncryptionTab(QueueInfo q)
    {
        var state = q.KmsKey.Length > 0 ? Loc.T("sqs.enc.custom") + ": " + q.KmsKey : q.ManagedSse ? Loc.T("sqs.enc.managed") : Loc.T("sqs.enc.none");
        var mode = q.KmsKey.Length > 0 ? "kms" : q.ManagedSse ? "sse" : "none";
        var pick = new Drop([("none", Loc.T("sqs.w.encNone")), ("sse", Loc.T("sqs.w.encSse")), ("kms", Loc.T("sqs.w.encKms"))], mode, Loc.T("sqs.tab.encryption"));
        var key = K.Line(q.KmsKey, Loc.T("sqs.enc.kms"));
        var save = Ui.Action(Loc.T("sqs.enc.save"), async () =>
        {
            var map = pick.Value switch
            {
                "kms" => new Dictionary<string, string> { ["KmsMasterKeyId"] = key.Text.Trim() },
                "sse" => new Dictionary<string, string> { ["SqsManagedSseEnabled"] = "true", ["KmsMasterKeyId"] = "" },
                _ => new Dictionary<string, string> { ["SqsManagedSseEnabled"] = "false", ["KmsMasterKeyId"] = "" },
            };
            if (pick.Value == "kms" && key.Text.Trim().Length == 0) { Say("warn", Loc.T("sqs.enc.kms")); return; }
            if (await Do(() => Ops.SetAttributesAsync(q.Url, map), Loc.T("sqs.saved", q.Name))) await _queues!.ReloadAndReopenAsync();
        }, "Filled", 0xe161);
        var current = Ui.Text(state, Tokens.Type.Body, "Tx", FontWeights.Medium); current.Tag = "literal";
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("sqs.enc.state")), current, new Border { Height = 12 }, K.Field(Loc.T("sqs.tab.encryption"), pick), K.Field(Loc.T("sqs.enc.kms"), key), K.Buttons(save) } };
    }

    private FrameworkElement TagsTab(QueueInfo q)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var editor = new TagEditor();
        var save = Ui.Action(Loc.T("kit.saveTags"), async () =>
        {
            await Do(() => Ops.SetTagsAsync(q.Url, editor.Tags.ToList()), Loc.T("kit.tagsSaved"));
        }, "Filled", 0xe161);
        host.Children.Add(editor); host.Children.Add(new Border { Height = 8 }); host.Children.Add(save);
        _ = Task.Run(async () =>
        {
            try
            {
                var tags = await new SqsOps(Client!).TagsAsync(q.Url);
                await Application.Current.Dispatcher.InvokeAsync(() => { host.Children.Clear(); var loaded = new TagEditor(tags.Select(t => (t.Key, t.Value))); host.Children.Add(loaded); host.Children.Add(new Border { Height = 8 }); var s = Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(q.Url, loaded.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161); host.Children.Add(s); });
            }
            catch (Exception) { }
        });
        return host;
    }

    private FrameworkElement MonitoringTab(QueueInfo q)
    {
        var tiles = K.Tiles([(Loc.T("sqs.f.available"), K.Num(q.Available)), (Loc.T("sqs.f.inflight"), K.Num(q.InFlight)), (Loc.T("sqs.f.delayed"), K.Num(q.Delayed))]);
        var canvas = new Canvas { Height = 90, ClipToBounds = true };
        Ui.Paint(canvas, Panel.BackgroundProperty, "S2");
        var line = new Polyline { StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round };
        line.SetResourceReference(Shape.StrokeProperty, "Accent");
        canvas.Children.Add(line);
        void Draw()
        {
            if (!_history.TryGetValue(q.Url, out var h) || h.Count == 0 || canvas.ActualWidth < 10) return;
            var top = Math.Max(1, h.Max());
            var step = h.Count > 1 ? canvas.ActualWidth / (h.Count - 1) : 0;
            var points = new PointCollection();
            for (var i = 0; i < h.Count; i++) points.Add(new Point(i * step, 80 - 70.0 * h[i] / top));
            if (points.Count == 1) points.Add(new Point(canvas.ActualWidth, points[0].Y));
            line.Points = points;
        }
        canvas.SizeChanged += (_, _) => Draw();
        canvas.Loaded += (_, _) => Draw();
        _redrawTrend = () => Application.Current.Dispatcher.InvokeAsync(Draw);
        AutomationProperties.SetName(canvas, Loc.T("sqs.mon.trend"));
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("sqs.mon.help")), new Border { Height = 8 }, tiles, new Border { Height = 12 }, Ui.Muted(Loc.T("sqs.mon.trend")), canvas } };
    }
}
