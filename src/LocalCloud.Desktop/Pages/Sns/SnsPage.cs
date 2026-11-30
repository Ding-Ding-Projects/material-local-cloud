using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Sns;

/// <summary>The SNS console: topics with details, subscriptions with filter policies, publishing and delivery status.</summary>
[Page("sns", 38, "sns.title", Icon = 0xe7f4)]
public sealed partial class SnsPage : ConsolePage
{
    private ListView<TopicInfo>? _topics;
    private List<TopicInfo> _known = [];
    private string _tab = "details";
    private string? _publishTopic;

    public override IReadOnlyDictionary<string, Str> Strings => SnsStrings.All;
    protected override string DefaultSection => "topics";
    protected override string ProductKey => "sns.title";
    private SnsOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("sns.group.topics"), [new("topics", Loc.T("sns.nav.topics"), _known.Count), new("subscriptions", Loc.T("sns.nav.subscriptions"))]),
        new(Loc.T("sns.group.tools"), [new("publish", Loc.T("sns.nav.publish")), new("filters", Loc.T("sns.nav.filters"))]),
    ];

    protected override FrameworkElement Section(string key) => key switch
    {
        "subscriptions" => SubscriptionsSection(),
        "publish" => PublishSection(),
        "filters" => FiltersSection(),
        _ => TopicsSection(),
    };

    // ---- topics ---------------------------------------------------------------------------------------------

    private FrameworkElement TopicsSection()
    {
        Column<TopicInfo>[] columns =
        [
            new("name", Loc.T("sns.col.name"), t => t.Name, 0, IsLink: true),
            new("type", Loc.T("sns.col.type"), t => t.Fifo ? Loc.T("sns.fifo") : Loc.T("sns.standard"), 100, LiteralText: false),
            new("confirmed", Loc.T("sns.col.confirmed"), t => t.Confirmed.ToString(CultureInfo.InvariantCulture), 120, Mono: true, Sort: t => t.Confirmed),
            new("pending", Loc.T("sns.col.pending"), t => t.Pending.ToString(CultureInfo.InvariantCulture), 100, Mono: true, Default: false, Sort: t => t.Pending),
            new("display", Loc.T("sns.col.display"), t => t.DisplayName, 160, Default: false),
            new("arn", Loc.T("sns.col.arn"), t => t.Arn, 0, Mono: true, Default: false),
        ];
        _topics = new ListView<TopicInfo>(this, Loc.T("sns.title"), columns, t => t.Arn, "sns.topics", Loc.T("sns.filter"), Loc.T("sns.empty"), () => Ops.ListAsync(), Details);
        _topics.Table.EmptyAction = (Loc.T("sns.create"), CreateTopic);
        _topics.Loaded += list => { _known = list.ToList(); NavChanged?.Invoke(); };
        _topics.Table.BulkActions.Add(new(Loc.T("sns.act.publish"), s => { _publishTopic = s[0].Arn; Go("publish"); }, Single: true));
        _topics.Table.BulkActions.Add(new(Loc.T("sns.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        _topics.Table.BulkActions.Add(new(Loc.T("sns.act.delete"), s => _ = DeleteAsync(s)));
        OnReload(() => _ = _topics.ReloadAsync(true));
        _ = _topics.ReloadAsync(false);
        var create = Ui.Action(Loc.T("sns.create"), CreateTopic, "Filled", 0xe145);
        return Frame(Loc.T("sns.nav.topics"), Loc.T("sns.topics.help"), _topics.Split, null, () => Show(Loc.T("sns.title"), Ui.Text(Loc.T("sns.topics.help"))), _topics.Table.RefreshButton(), _topics.Table.ActionsButton(), create);
    }

    private async Task DeleteAsync(IReadOnlyList<TopicInfo> selected)
    {
        var facts = selected.Select(t => (Loc.T("kit.name"), t.Name)).Append((Loc.T("sns.confirm.subs"), K.Num(selected.Sum(t => (long)t.Confirmed + t.Pending)))).ToList();
        var title = Loc.T("sns.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture));
        var ok = await Destroy(title, Loc.T("sns.confirm.deleteWarn"), facts, async () => { foreach (var t in selected) await Ops.DeleteAsync(t.Arn); });
        if (ok) { Say("good", Loc.T("sns.deleted", string.Join(", ", selected.Select(t => t.Name)))); await _topics!.ReloadAsync(false); }
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement Details(TopicInfo t)
    {
        var name = Ui.Heading(t.Name); name.Tag = "literal";
        var head = Ui.Row(name, new Border { Width = 10 }, Ui.Pill(t.Fifo ? Loc.T("sns.fifo") : Loc.T("sns.standard"), "S3", "Dim"));
        var tabs = new TabStrip(
        [
            ("details", Loc.T("sns.tab.details"), () => DetailsTab(t)),
            ("subscriptions", Loc.T("sns.tab.subscriptions"), () => SubscriptionsTab(t)),
            ("policy", Loc.T("sns.tab.policy"), () => PolicyTab(t)),
            ("delivery", Loc.T("sns.tab.delivery"), () => DeliveryTab(t)),
            ("tags", Loc.T("sns.tab.tags"), () => TagsTab(t)),
        ], _tab);
        tabs.Changed += key => _tab = key;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(head); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement DetailsTab(TopicInfo t)
    {
        var props = K.Props(
        [
            (Loc.T("sns.col.type"), t.Fifo ? Loc.T("sns.fifo") : Loc.T("sns.standard"), false),
            (Loc.T("sns.f.confirmed"), t.Confirmed.ToString(CultureInfo.InvariantCulture), true),
            (Loc.T("sns.f.pending"), t.Pending.ToString(CultureInfo.InvariantCulture), true),
            (Loc.T("sns.f.signature"), t.Signature, true),
            (Loc.T("sns.col.display"), t.DisplayName, true),
            (Loc.T("sns.f.owner"), t.Get("Owner"), true),
            (Loc.T("sns.f.dedup"), t.Fifo ? (t.ContentDedup ? Loc.T("kit.on") : Loc.T("kit.off")) : "-", false),
        ], 3);
        var edit = Ui.Action(Loc.T("sns.edit"), () => EditTopic(t), "Outlined", 0xe3c9);
        var publish = Ui.Action(Loc.T("sns.act.publish"), () => { _publishTopic = t.Arn; Go("publish"); }, "Tonal", 0xe163);
        return new StackPanel
        {
            Margin = new Thickness(0, 12, 0, 0),
            Children = { K.Copyable(Loc.T("sns.f.arn"), t.Arn, Context), Ui.Muted(Loc.T("sns.f.local")), new Border { Height = 8 }, props, K.Buttons(edit, publish) },
        };
    }

    private void EditTopic(TopicInfo t)
    {
        var display = K.Line(t.DisplayName, Loc.T("sns.col.display"));
        var dedup = K.Check(Loc.T("sns.w.dedup"), t.ContentDedup);
        var signature = new Drop([("1", Loc.T("sns.sig1")), ("2", Loc.T("sns.sig2"))], t.Signature.Length == 0 ? "1" : t.Signature, Loc.T("sns.f.signature"));
        var body = new StackPanel { Children = { K.Field(Loc.T("sns.col.display"), display, Loc.T("sns.displayHint")), K.Field(Loc.T("sns.f.signature"), signature, Loc.T("sns.sigHint")) } };
        if (t.Fifo) body.Children.Add(dedup);
        Form(Loc.T("sns.edit"), body, Loc.T("sns.edit.save"), async () =>
        {
            if (display.Text.Length > 100) return Loc.T("sns.displayLong");
            await Ops.SetAttributeAsync(t.Arn, "DisplayName", display.Text);
            await Ops.SetAttributeAsync(t.Arn, "SignatureVersion", signature.Value);
            if (t.Fifo) await Ops.SetAttributeAsync(t.Arn, "ContentBasedDeduplication", dedup.IsChecked == true ? "true" : "false");
            Say("good", Loc.T("sns.saved", t.Name));
            return null;
        }, () => _ = _topics!.ReloadAndReopenAsync());
    }

    private FrameworkElement PolicyTab(TopicInfo t)
    {
        var account = Account;
        var shown = t.Policy.Contains("__default_statement_ID", StringComparison.Ordinal) ? "" : t.Policy;
        var editor = new PolicyEditor(Loc.T("sns.tab.policy"), shown.Length == 0 ? "" : K.Pretty(shown), PolicyKind.Resource,
        [
            (Loc.T("sns.policy.tPublish"), SnsOps.AccessTemplate(t.Arn, account, "sns:Publish")),
            (Loc.T("sns.policy.tSubscribe"), SnsOps.AccessTemplate(t.Arn, account, "sns:Subscribe")),
            (Loc.T("sns.policy.tS3"), SnsOps.ServiceTemplate(t.Arn, "s3", "arn:aws:s3:::my-bucket")),
            (Loc.T("sns.policy.tEvents"), SnsOps.ServiceTemplate(t.Arn, "events", "arn:aws:events:" + Region + ":" + account + ":rule/my-rule")),
            (Loc.T("sns.policy.tAll"), SnsOps.AccessTemplate(t.Arn, account, "sns:*")),
        ]);
        var save = Ui.Action(Loc.T("sns.policy.save"), async () =>
        {
            if (editor.Text.Trim().Length > 0 && editor.Check() > 0) { Say("warn", Loc.T("sns.policy.errors")); return; }
            var text = editor.Text.Trim().Length == 0 ? "" : K.Compact(editor.Text);
            if (await Do(() => Ops.SetAttributeAsync(t.Arn, "Policy", text), Loc.T("sns.saved", t.Name))) await _topics!.ReloadAndReopenAsync();
        }, "Filled", 0xe161);
        var remove = Ui.Action(Loc.T("sns.policy.remove"), async () =>
        {
            if (await Do(() => Ops.SetAttributeAsync(t.Arn, "Policy", ""), Loc.T("sns.saved", t.Name))) await _topics!.ReloadAndReopenAsync();
        }, "Outlined");
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("sns.policy.help")), new Border { Height = 8 }, editor, new Border { Height = 8 }, K.Buttons(save, remove) } };
    }

    private FrameworkElement TagsTab(TopicInfo t)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Fill(IEnumerable<(string Key, string Value)> tags)
        {
            host.Children.Clear();
            var editor = new TagEditor(tags);
            var save = Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(t.Arn, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161);
            host.Children.Add(editor); host.Children.Add(new Border { Height = 8 }); host.Children.Add(save);
        }
        Fill([]);
        _ = Task.Run(async () =>
        {
            try
            {
                var tags = await new SnsOps(Client!).TagsAsync(t.Arn);
                await Application.Current.Dispatcher.InvokeAsync(() => Fill(tags.Select(x => (x.Key, x.Value))));
            }
            catch (Exception) { }
        });
        return host;
    }

    // ---- delivery status ------------------------------------------------------------------------------------

    private FrameworkElement DeliveryTab(TopicInfo t)
    {
        Column<DeliveryInfo>[] columns =
        [
            new("status", Loc.T("sns.d.status"), d => d.Status, 120, Cell: d => StatusIndicator.Create(DeliveryKind(d.Status), Loc.T("sns.d.s." + d.Status.ToLowerInvariant()))),
            new("endpoint", Loc.T("sns.d.endpoint"), d => d.Endpoint, 0, Mono: true),
            new("protocol", Loc.T("sns.d.protocol"), d => d.Protocol, 90),
            new("attempts", Loc.T("sns.d.attempts"), d => d.Attempts.ToString(CultureInfo.InvariantCulture), 90, Mono: true, Sort: d => d.Attempts),
            new("created", Loc.T("sns.d.created"), d => K.Time(d.Created), 170, Mono: true, Sort: d => d.Created ?? default),
            new("next", Loc.T("sns.d.next"), d => d.Status is "PENDING" or "REDRIVE" ? K.Time(d.Next) : "-", 170, Mono: true, Default: false),
            new("error", Loc.T("sns.d.error"), d => d.Error, 0, Default: false),
            new("message", Loc.T("sns.d.message"), d => d.MessageId, 260, Mono: true, Default: false),
        ];
        var table = new ResourceTable<DeliveryInfo>(Loc.T("sns.tab.delivery"), columns, d => d.MessageId + d.SubscriptionArn, Context.Settings, "sns.deliveries", Loc.T("sns.d.filter")) { EmptyText = Loc.T("sns.d.none") };
        async Task Load()
        {
            if (Client is null) { table.SetItems([]); return; }
            try { table.SetItems(await Ops.DeliveriesAsync(t.Arn)); }
            catch (Exception e) when (e is not OperationCanceledException) { table.SetError(Describe(e)); }
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += async (_, _) => await Load();
        table.Loaded += (_, _) => timer.Start();
        table.Unloaded += (_, _) => timer.Stop();
        _ = Load();
        var refresh = Ui.Action(Loc.T("kit.refresh"), () => _ = Load(), "Outlined", 0xe5d5);
        var legend = Ui.Muted(Loc.T("sns.d.help"));
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { legend, new Border { Height = 8 }, K.Buttons(refresh), table } };
    }

    private static string DeliveryKind(string status) => status switch { "DONE" => "good", "PENDING" or "REDRIVE" => "warn", "DLQ" => "info", _ => "bad" };
}
