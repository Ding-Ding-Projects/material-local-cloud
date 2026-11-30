using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Pages.Sqs;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Sns;

public sealed partial class SnsPage
{
    private ListView<TopicSubscription>? _subs;

    private static IEnumerable<(string Name, string Type, string Value)> Typed(IEnumerable<(string Key, string Value)> pairs) =>
        pairs.Select(p => (p.Key, SnsOps.TypeOf(p.Value), p.Value.Trim()));

    // ---- every subscription ---------------------------------------------------------------------------------

    private FrameworkElement SubscriptionsSection()
    {
        _subs = new ListView<TopicSubscription>(this, Loc.T("sns.nav.subscriptions"), SubscriptionColumns(true), s => s.Arn + s.Endpoint, "sns.subscriptions", Loc.T("sns.subs.filter"), Loc.T("sns.subs.empty"),
            () => Ops.SubscriptionsAsync(), s => SubscriptionDetails(s, () => _subs!.ReloadAndReopenAsync()));
        AddSubscriptionActions(_subs.Table, () => _ = _subs.ReloadAsync(false));
        OnReload(() => _ = _subs.ReloadAsync(true));
        _ = _subs.ReloadAsync(false);
        return Frame(Loc.T("sns.nav.subscriptions"), Loc.T("sns.subs.help"), _subs.Split, null, null, _subs.Table.RefreshButton(), _subs.Table.ActionsButton());
    }

    private static Column<TopicSubscription>[] SubscriptionColumns(bool withTopic) =>
    [
        new("endpoint", Loc.T("sns.s.endpoint"), s => s.Endpoint, 0, IsLink: true, Mono: true),
        new("protocol", Loc.T("sns.s.protocol"), s => s.Protocol, 90),
        new("status", Loc.T("sns.s.status"), s => s.Pending ? Loc.T("sns.s.pending") : Loc.T("sns.s.confirmed"), 130, LiteralText: false,
            Cell: s => Ui.Pill(s.Pending ? Loc.T("sns.s.pending") : Loc.T("sns.s.confirmed"), s.Pending ? "WarnC" : "GoodC", s.Pending ? "Warn" : "Good")),
        new("topic", Loc.T("sns.s.topic"), s => s.TopicArn[(s.TopicArn.LastIndexOf(':') + 1)..], withTopic ? 180 : 0, Default: withTopic),
        new("arn", Loc.T("sns.s.arn"), s => s.Arn, 0, Mono: true, Default: false),
    ];

    private void AddSubscriptionActions(ResourceTable<TopicSubscription> table, Action reload)
    {
        table.BulkActions.Add(new(Loc.T("sns.s.edit"), s => _ = EditSubscriptionAsync(s[0], reload), Single: true));
        table.BulkActions.Add(new(Loc.T("sns.s.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("sns.s.unsubscribe"), s => _ = UnsubscribeAsync(s, reload)));
    }

    private async Task UnsubscribeAsync(IReadOnlyList<TopicSubscription> selected, Action reload)
    {
        var real = selected.Where(s => !s.Pending).ToList();
        if (real.Count == 0) { Say("warn", Loc.T("sns.s.pendingCannot")); return; }
        var facts = real.Select(s => (Loc.T("sns.s.endpoint"), s.Endpoint)).ToList();
        var title = Loc.T("sns.confirm.unsub", real.Count == 1 ? real[0].Endpoint : real.Count.ToString(CultureInfo.InvariantCulture));
        var ok = await Destroy(title, Loc.T("sns.confirm.unsubWarn"), facts, async () => { foreach (var s in real) await Ops.UnsubscribeAsync(s.Arn); });
        if (ok) { Say("good", Loc.T("sns.s.removed", real.Count)); reload(); }
    }

    private FrameworkElement SubscriptionDetails(TopicSubscription s, Func<Task> reopen)
    {
        var name = Ui.Heading(s.Endpoint); name.Tag = "literal";
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var edit = Ui.Action(Loc.T("sns.s.edit"), () => _ = EditSubscriptionAsync(s, () => _ = reopen()), "Filled", 0xe3c9);
        edit.IsEnabled = !s.Pending;
        host.Children.Add(Ui.Muted(Loc.T("sns.s.loading")));
        _ = Task.Run(async () =>
        {
            if (s.Pending || Client is null) return;
            try
            {
                var a = await new SnsOps(Client).SubscriptionAttributesAsync(s.Arn);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    host.Children.Add(K.Copyable(Loc.T("sns.s.arn"), s.Arn, Context));
                    host.Children.Add(K.Props(
                    [
                        (Loc.T("sns.s.topic"), s.TopicArn, true), (Loc.T("sns.s.protocol"), s.Protocol, true),
                        (Loc.T("sns.s.raw"), a.GetValueOrDefault("RawMessageDelivery") == "true" ? Loc.T("kit.on") : Loc.T("kit.off"), false),
                        (Loc.T("sns.s.scope"), a.TryGetValue("FilterPolicyScope", out var scope) ? ScopeLabel(scope) : "-", false),
                        (Loc.T("sns.s.dlq"), a.TryGetValue("RedrivePolicy", out var r) ? SqsOps.ParseRedrive(r)?.Arn ?? "-" : "-", true),
                    ], 2));
                    host.Children.Add(Ui.Text(Loc.T("sns.s.filter"), Tokens.Type.Body, "Tx", FontWeights.Medium));
                    host.Children.Add(K.Code(a.TryGetValue("FilterPolicy", out var f) ? K.Pretty(f) : Loc.T("sns.s.noFilter"), Loc.T("sns.s.filter"), 90, true));
                });
            }
            catch (Exception) { }
        });
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { name, host, new Border { Height = 8 }, K.Buttons(edit) } });
    }

    private static string ScopeLabel(string scope) => scope == "MessageBody" ? Loc.T("sns.scope.body") : Loc.T("sns.scope.attributes");

    // ---- the subscriptions of one topic ---------------------------------------------------------------------

    private FrameworkElement SubscriptionsTab(TopicInfo t)
    {
        var table = new ResourceTable<TopicSubscription>(Loc.T("sns.tab.subscriptions"), SubscriptionColumns(false), s => s.Arn + s.Endpoint, Context.Settings, "sns.topicsubs", Loc.T("sns.subs.filter")) { EmptyText = Loc.T("sns.subs.none") };
        async Task Load()
        {
            if (Client is null) { table.SetItems([]); return; }
            try { table.SetItems(await Ops.SubscriptionsAsync(t.Arn)); }
            catch (Exception e) when (e is not OperationCanceledException) { table.SetError(Describe(e)); }
        }
        AddSubscriptionActions(table, () => { _ = Load(); _ = _topics?.ReloadAndReopenAsync(); });
        _ = Load();
        var add = Ui.Action(Loc.T("sns.s.add"), () => _ = AddSubscriptionAsync(t, () => { _ = Load(); _ = _topics?.ReloadAsync(true); }), "Filled", 0xe145);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("sns.s.help")), new Border { Height = 8 }, K.Buttons(add), table } };
    }

    private async Task AddSubscriptionAsync(TopicInfo topic, Action done)
    {
        var queues = new List<QueueInfo>();
        if (Client is not null)
        {
            try { queues = await new SqsOps(Client).ListAsync(); }
            catch (Exception e) when (e is not OperationCanceledException) { Say("warn", Describe(e)); }
        }
        var protocol = new Drop([("sqs", Loc.T("sns.s.pSqs")), ("lambda", Loc.T("sns.s.pLambda"))], "sqs", Loc.T("sns.s.protocol"));
        var pick = new Drop(queues.Count == 0 ? [("", Loc.T("sns.s.pickQueue"))] : queues.Select(q => (q.Arn, q.Name)).Prepend(("", Loc.T("sns.s.pickQueue"))).ToList(), "", Loc.T("sns.s.queue"), literal: true, minWidth: 280);
        var endpoint = K.Line("", Loc.T("sns.s.endpoint"), "arn:aws:sqs:...");
        pick.Changed += v => { if (v.Length > 0) endpoint.Text = v; };
        var raw = K.Check(Loc.T("sns.s.raw"), false);
        var refused = Ui.Muted(Loc.T("sns.s.refused"));
        var body = new StackPanel
        {
            Children =
            {
                K.InfoCard(Loc.T("sns.s.add"), Loc.T("sns.s.addInfo")), K.Field(Loc.T("sns.s.protocol"), protocol), K.Field(Loc.T("sns.s.queue"), pick),
                K.Field(Loc.T("sns.s.endpoint"), endpoint, Loc.T("sns.s.endpointHint")), raw, refused,
            },
        };
        Form(Loc.T("sns.s.add"), body, Loc.T("sns.s.subscribe"), async () =>
        {
            if (endpoint.Text.Trim().Length == 0) return Loc.T("sns.s.needEndpoint");
            var attributes = new Dictionary<string, string>();
            if (raw.IsChecked == true) attributes["RawMessageDelivery"] = "true";
            var arn = await Ops.SubscribeAsync(topic.Arn, protocol.Value, endpoint.Text.Trim(), attributes);
            Say(arn == "pending confirmation" ? "info" : "good", Loc.T(arn == "pending confirmation" ? "sns.s.pendingMade" : "sns.s.made", endpoint.Text.Trim()));
            return null;
        }, done);
    }

    // ---- the subscription editor with a live filter tester ---------------------------------------------------

    private async Task EditSubscriptionAsync(TopicSubscription sub, Action done)
    {
        if (sub.Pending) { Say("warn", Loc.T("sns.s.pendingCannot")); return; }
        Dictionary<string, string> current;
        var queues = new List<QueueInfo>();
        if (Client is null) { Say("warn", Loc.T("kit.stopped")); return; }
        try
        {
            current = await Ops.SubscriptionAttributesAsync(sub.Arn);
            queues = await new SqsOps(Client).ListAsync();
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); return; }

        var raw = K.Check(Loc.T("sns.s.raw"), current.GetValueOrDefault("RawMessageDelivery") == "true");
        raw.IsEnabled = sub.Protocol == "sqs";
        var scope = new Drop([("MessageAttributes", Loc.T("sns.scope.attributes")), ("MessageBody", Loc.T("sns.scope.body"))], current.GetValueOrDefault("FilterPolicyScope", "MessageAttributes"), Loc.T("sns.s.scope"));
        var policy = K.Code(current.TryGetValue("FilterPolicy", out var f) ? K.Pretty(f) : "", Loc.T("sns.s.filter"), 130);
        var dlq = new Drop(queues.Select(q => (q.Arn, q.Name)).Prepend(("", Loc.T("kit.none"))).ToList(), SqsOps.ParseRedrive(current.GetValueOrDefault("RedrivePolicy", ""))?.Arn ?? "", Loc.T("sns.s.dlq"), literal: true, minWidth: 280);
        dlq.IsEnabled = sub.Protocol == "sqs";

        var sampleAttrs = new TagEditor([("color", "red")]);
        var sampleBody = K.Code("{\n  \"color\": \"red\"\n}", Loc.T("sns.t.sampleBody"), 80);
        var verdict = Ui.Text("", Tokens.Type.Body, "Tx");
        var bodyPanel = new StackPanel { Children = { K.Field(Loc.T("sns.t.sampleBody"), sampleBody) } };
        var attrPanel = new StackPanel { Children = { K.Field(Loc.T("sns.t.sampleAttrs"), sampleAttrs, Loc.T("sns.t.attrsHint")) } };
        var tester = new FilterTester(Ops, () => policy.Text, () => scope.Value == "MessageBody", () => sampleBody.Text, () => Typed(sampleAttrs.Tags), verdict);
        void Layout() { bodyPanel.Visibility = scope.Value == "MessageBody" ? Visibility.Visible : Visibility.Collapsed; attrPanel.Visibility = scope.Value == "MessageBody" ? Visibility.Collapsed : Visibility.Visible; }
        scope.Changed += _ => { Layout(); tester.Soon(); };
        policy.TextChanged += (_, _) => tester.Soon();
        sampleBody.TextChanged += (_, _) => tester.Soon();
        sampleAttrs.Changed += () => tester.Soon();
        Layout(); tester.Soon();

        var body = new StackPanel
        {
            Children =
            {
                K.Copyable(Loc.T("sns.s.arn"), sub.Arn, Context), raw, K.Field(Loc.T("sns.s.dlq"), dlq, Loc.T("sns.s.dlqHint")), K.Divider(),
                Ui.Text(Loc.T("sns.t.title"), Tokens.Type.Body, "Tx", FontWeights.Medium), Ui.Muted(Loc.T("sns.t.help")), new Border { Height = 6 },
                K.Field(Loc.T("sns.s.scope"), scope), K.Field(Loc.T("sns.s.filter"), policy, Loc.T("sns.s.filterHint")), verdict, new Border { Height = 8 }, attrPanel, bodyPanel,
            },
        };
        Form(Loc.T("sns.s.editTitle"), body, Loc.T("sns.edit.save"), async () =>
        {
            tester.Stop();
            var text = policy.Text.Trim();
            if (text.Length > 0)
            {
                var check = await Ops.TestFilterAsync(text, scope.Value == "MessageBody", sampleBody.Text, Typed(sampleAttrs.Tags));
                if (!check.Valid) return check.Error;
            }
            if (sub.Protocol == "sqs") await Ops.SetSubscriptionAttributeAsync(sub.Arn, "RawMessageDelivery", raw.IsChecked == true ? "true" : "false");
            await Ops.SetSubscriptionAttributeAsync(sub.Arn, "FilterPolicy", text.Length == 0 ? "" : K.Compact(text));
            if (text.Length > 0) await Ops.SetSubscriptionAttributeAsync(sub.Arn, "FilterPolicyScope", scope.Value);
            if (sub.Protocol == "sqs") await Ops.SetSubscriptionAttributeAsync(sub.Arn, "RedrivePolicy", dlq.Value.Length == 0 ? "" : new System.Text.Json.Nodes.JsonObject { ["deadLetterTargetArn"] = dlq.Value }.ToJsonString());
            Say("good", Loc.T("sns.s.saved", sub.Endpoint));
            return null;
        }, done, 640);
    }

    /// <summary>Asks the engine to check a policy and test a sample after the typing pauses, and shows the answer.</summary>
    private sealed class FilterTester(SnsOps ops, Func<string> policy, Func<bool> body, Func<string> sampleBody, Func<IEnumerable<(string Name, string Type, string Value)>> attributes, TextBlock output)
    {
        private readonly DispatcherTimer _timer = Make();
        private int _serial;
        private bool _wired;

        private static DispatcherTimer Make() => new() { Interval = TimeSpan.FromMilliseconds(350) };

        public void Soon()
        {
            if (!_wired) { _timer.Tick += async (_, _) => { _timer.Stop(); await Run(); }; _wired = true; }
            _timer.Stop(); _timer.Start();
        }

        public void Stop() => _timer.Stop();

        private async Task Run()
        {
            var text = policy().Trim();
            if (text.Length == 0) { Show(Loc.T("sns.t.noPolicy"), "Mut"); return; }
            var serial = ++_serial;
            try
            {
                var verdict = await ops.TestFilterAsync(text, body(), sampleBody(), attributes());
                if (serial != _serial) return;
                if (!verdict.Valid) Show(verdict.Error, "Bad", true);
                else if (verdict.Matches) Show(Loc.T("sns.t.matches"), "Good");
                else Show(Loc.T("sns.t.noMatch"), "Warn");
            }
            catch (Exception e) when (e is not OperationCanceledException) { if (serial == _serial) Show(ConsolePage.Describe(e), "Bad", true); }
        }

        private void Show(string message, string brush, bool literal = false)
        {
            output.Text = message;
            output.Tag = literal ? "literal" : null;
            Ui.Paint(output, TextBlock.ForegroundProperty, brush);
        }
    }
}
