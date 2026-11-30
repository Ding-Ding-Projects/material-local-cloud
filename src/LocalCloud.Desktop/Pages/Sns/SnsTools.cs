using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Sns;

public sealed partial class SnsPage
{
    // ---- publish --------------------------------------------------------------------------------------------

    private FrameworkElement PublishSection()
    {
        if (_known.Count == 0 && Client is not null) _ = LoadKnownThenRebuild("publish");
        if (_publishTopic is null || _known.All(t => t.Arn != _publishTopic)) _publishTopic = _known.FirstOrDefault()?.Arn;
        if (_known.Count == 0) return Frame(Loc.T("sns.nav.publish"), Loc.T("sns.p.help"), K.Notice("info", Client is null ? Loc.T("kit.stopped") : Loc.T("sns.p.noTopics"), Loc.T("sns.create"), CreateTopic));

        var topic = new Drop(_known.Select(t => (t.Arn, t.Name)).ToList(), _publishTopic!, Loc.T("sns.p.topic"), literal: true, minWidth: 280);
        var fifo = () => _known.FirstOrDefault(t => t.Arn == _publishTopic)?.Fifo == true;
        var subject = K.Line("", Loc.T("sns.p.subject"));
        var message = K.Code("", Loc.T("sns.p.message"), 120);
        var structured = K.Check(Loc.T("sns.p.structured"), false);
        var attrs = new TagEditor();
        var group = K.Line("console", Loc.T("sns.p.group"));
        var dedup = K.Line("", Loc.T("sns.p.dedup"));
        var fifoFields = new StackPanel { Children = { K.Field(Loc.T("sns.p.group"), group), K.Field(Loc.T("sns.p.dedup"), dedup) } };
        var result = new StackPanel();
        void Sync() => fifoFields.Visibility = fifo() ? Visibility.Visible : Visibility.Collapsed;
        topic.Changed += arn => { _publishTopic = arn; Sync(); };
        Sync();
        var send = Ui.Action(Loc.T("sns.p.send"), async () =>
        {
            if (message.Text.Length == 0) { Say("warn", Loc.T("sns.p.empty")); return; }
            PublishResult? published = null;
            if (!await Do(async () => published = await Ops.PublishAsync(_publishTopic!, message.Text, subject.Text, Typed(attrs.Tags), group.Text, dedup.Text, structured.IsChecked == true, _known.FirstOrDefault(t => t.Arn == _publishTopic)?.ContentDedup == true))) return;
            result.Children.Clear();
            result.Children.Add(K.Notice("good", Loc.T("sns.p.sent", published!.MessageId) + (published.Sequence is null ? "" : "  " + Loc.T("sns.p.sequence", published.Sequence))));
            Say("good", Loc.T("sns.p.sent", published.MessageId));
        }, "Filled", 0xe163);
        var openDelivery = Ui.Action(Loc.T("sns.p.watch"), () => { _tab = "delivery"; Go("topics"); _ = ActivateTopicAsync(_publishTopic!); }, "Outlined", 0xe8b5);
        var card = Container.Create(Loc.T("sns.p.card"), new StackPanel
        {
            Children =
            {
                K.Field(Loc.T("sns.p.topic"), topic), K.Field(Loc.T("sns.p.subject"), subject, Loc.T("sns.p.subjectHint")), K.Field(Loc.T("sns.p.message"), message),
                structured, Ui.Muted(Loc.T("sns.p.structuredHint")), new Border { Height = 8 },
                K.Field(Loc.T("sns.p.attrs"), attrs, Loc.T("sns.t.attrsHint")), fifoFields, K.Buttons(send, openDelivery), result,
            },
        });
        return Frame(Loc.T("sns.nav.publish"), Loc.T("sns.p.help"), card);
    }

    private async Task LoadKnownThenRebuild(string section)
    {
        try { _known = await Ops.ListAsync(); }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); return; }
        if (_known.Count > 0 && CurrentSection == section) Go(section);
    }

    private async Task ActivateTopicAsync(string arn)
    {
        if (_topics is null) return;
        await _topics.ReloadAsync(false);
        _topics.Table.Activate(arn);
    }

    // ---- filter policy tester -------------------------------------------------------------------------------

    private static readonly (string Key, string Policy)[] FilterExamples =
    [
        ("exact", "{\n  \"color\": [\"red\", \"blue\"]\n}"),
        ("prefix", "{\n  \"event\": [{\"prefix\": \"order.\"}]\n}"),
        ("numeric", "{\n  \"price\": [{\"numeric\": [\">\", 0, \"<=\", 100]}]\n}"),
        ("anything", "{\n  \"state\": [{\"anything-but\": [\"draft\", \"deleted\"]}]\n}"),
        ("exists", "{\n  \"priority\": [{\"exists\": true}]\n}"),
        ("cidr", "{\n  \"source\": [{\"cidr\": \"10.0.0.0/24\"}]\n}"),
        ("or", "{\n  \"$or\": [\n    {\"color\": [\"red\"]},\n    {\"size\": [{\"numeric\": [\">=\", 10]}]}\n  ]\n}"),
    ];

    private FrameworkElement FiltersSection()
    {
        var scope = new Drop([("MessageAttributes", Loc.T("sns.scope.attributes")), ("MessageBody", Loc.T("sns.scope.body"))], "MessageAttributes", Loc.T("sns.s.scope"));
        var example = new Drop(FilterExamples.Select(e => (e.Key, Loc.T("sns.ex." + e.Key))).ToList(), "exact", Loc.T("sns.t.example"));
        var policy = K.Code(FilterExamples[0].Policy, Loc.T("sns.s.filter"), 150);
        var sampleAttrs = new TagEditor([("color", "red")]);
        var sampleBody = K.Code("{\n  \"color\": \"red\"\n}", Loc.T("sns.t.sampleBody"), 100);
        var verdict = Ui.Text("", Tokens.Type.Body, "Tx");
        var attrPanel = new StackPanel { Children = { K.Field(Loc.T("sns.t.sampleAttrs"), sampleAttrs, Loc.T("sns.t.attrsHint")) } };
        var bodyPanel = new StackPanel { Children = { K.Field(Loc.T("sns.t.sampleBody"), sampleBody) } };
        var tester = new FilterTester(Ops, () => policy.Text, () => scope.Value == "MessageBody", () => sampleBody.Text, () => Typed(sampleAttrs.Tags), verdict);
        void Layout() { bodyPanel.Visibility = scope.Value == "MessageBody" ? Visibility.Visible : Visibility.Collapsed; attrPanel.Visibility = scope.Value == "MessageBody" ? Visibility.Collapsed : Visibility.Visible; }
        scope.Changed += _ => { Layout(); tester.Soon(); };
        example.Changed += key => policy.Text = FilterExamples.First(e => e.Key == key).Policy;
        policy.TextChanged += (_, _) => tester.Soon();
        sampleBody.TextChanged += (_, _) => tester.Soon();
        sampleAttrs.Changed += () => tester.Soon();
        Layout(); tester.Soon();
        var card = Container.Create(Loc.T("sns.t.title"), new StackPanel
        {
            Children = { Ui.Muted(Loc.T("sns.t.help")), new Border { Height = 8 }, K.Field(Loc.T("sns.s.scope"), scope), K.Field(Loc.T("sns.t.example"), example), K.Field(Loc.T("sns.s.filter"), policy, Loc.T("sns.s.filterHint")), attrPanel, bodyPanel, verdict },
        });
        return Frame(Loc.T("sns.nav.filters"), Loc.T("sns.f.help"), card);
    }

    // ---- create wizard --------------------------------------------------------------------------------------

    private void CreateTopic()
    {
        var type = "standard";
        var name = K.Line("", Loc.T("sns.w.name"), null);
        var suffix = Ui.Muted(""); suffix.Tag = "literal";
        var display = K.Line("", Loc.T("sns.col.display"));
        var dedup = K.Check(Loc.T("sns.w.dedup"), false);
        var signature = new Drop([("1", Loc.T("sns.sig1")), ("2", Loc.T("sns.sig2"))], "1", Loc.T("sns.f.signature"));
        var access = new Drop([("basic", Loc.T("sns.w.accessBasic")), ("advanced", Loc.T("sns.w.accessAdv"))], "basic", Loc.T("sns.w.access"));
        var policy = new PolicyEditor(Loc.T("sns.tab.policy"), "", PolicyKind.Resource, null, 150);
        var tags = new TagEditor();
        var review = new StackPanel();
        string FullName() => type == "fifo" && !name.Text.Trim().EndsWith(".fifo", StringComparison.Ordinal) ? name.Text.Trim() + ".fifo" : name.Text.Trim();
        string Arn() => "arn:aws:sns:" + Region + ":" + Account + ":" + FullName();

        var typeSegments = Ui.Segments([("standard", Loc.T("sns.standard")), ("fifo", Loc.T("sns.fifo"))], type, v => { type = v; suffix.Text = v == "fifo" ? FullName() : ""; }, Loc.T("sns.col.type"));
        name.TextChanged += (_, _) => suffix.Text = type == "fifo" ? FullName() : "";

        FrameworkElement StepType() => new StackPanel { Children = { K.InfoCard(Loc.T("sns.w.type"), Loc.T("sns.w.typeInfo")), K.Field(Loc.T("sns.col.type"), typeSegments), K.Field(Loc.T("sns.w.name"), name, Loc.T("sns.w.nameHint")), suffix } };
        string? ValidType()
        {
            var full = FullName();
            if (!SnsOps.ValidName(full, type == "fifo")) return Loc.T("sns.w.nameBad");
            return _known.Any(t => t.Name == full) ? Loc.T("sns.w.nameUsed") : null;
        }

        var fifoPanel = new StackPanel { Children = { K.Divider(), dedup } };
        FrameworkElement StepConfig()
        {
            var panel = new StackPanel
            {
                Children = { K.InfoCard(Loc.T("sns.w.config"), Loc.T("sns.w.configInfo")), K.Field(Loc.T("sns.col.display"), display, Loc.T("sns.displayHint")), K.Field(Loc.T("sns.f.signature"), signature, Loc.T("sns.sigHint")), fifoPanel },
            };
            panel.IsVisibleChanged += (_, _) => fifoPanel.Visibility = type == "fifo" ? Visibility.Visible : Visibility.Collapsed;
            fifoPanel.Visibility = type == "fifo" ? Visibility.Visible : Visibility.Collapsed;
            return panel;
        }
        string? ValidConfig() => display.Text.Length > 100 ? Loc.T("sns.displayLong") : null;

        FrameworkElement StepAccess()
        {
            policy.Text = K.Pretty(SnsOps.AccessTemplate(Arn(), Account, "sns:Publish"));
            var policyCard = new StackPanel { Children = { policy }, Visibility = Visibility.Collapsed };
            access.Changed += v => policyCard.Visibility = v == "advanced" ? Visibility.Visible : Visibility.Collapsed;
            return new StackPanel { Children = { K.InfoCard(Loc.T("sns.w.access"), Loc.T("sns.w.accessInfo")), K.Field(Loc.T("sns.w.access"), access), policyCard } };
        }
        string? ValidAccess() => access.Value == "advanced" && policy.Check() > 0 ? Loc.T("sns.policy.errors") : null;

        Dictionary<string, string> Attributes()
        {
            var map = new Dictionary<string, string>();
            if (display.Text.Length > 0) map["DisplayName"] = display.Text;
            if (signature.Value != "1") map["SignatureVersion"] = signature.Value;
            if (type == "fifo" && dedup.IsChecked == true) map["ContentBasedDeduplication"] = "true";
            if (access.Value == "advanced" && policy.Text.Trim().Length > 0) map["Policy"] = K.Compact(policy.Text);
            return map;
        }

        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                review.Children.Clear();
                review.Children.Add(K.Props(
                [
                    (Loc.T("sns.w.name"), FullName(), true), (Loc.T("sns.col.type"), type == "fifo" ? Loc.T("sns.fifo") : Loc.T("sns.standard"), false),
                    (Loc.T("sns.col.display"), display.Text, true), (Loc.T("sns.f.signature"), signature.Value, true),
                    (Loc.T("sns.w.access"), access.Value == "advanced" ? Loc.T("sns.w.accessAdv") : Loc.T("sns.w.accessBasic"), false),
                ], 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("sns.w.review"), Loc.T("sns.w.reviewInfo")));
            host.Children.Add(review);
            host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium));
            host.Children.Add(tags);
            return host;
        }

        Wizard(Loc.T("sns.w.title"),
        [
            new(Loc.T("sns.w.type"), StepType, ValidType),
            new(Loc.T("sns.w.config"), StepConfig, ValidConfig),
            new(Loc.T("sns.w.access"), StepAccess, ValidAccess),
            new(Loc.T("sns.w.tags"), StepReview),
        ], Loc.T("sns.w.finish"), async () =>
        {
            var full = FullName();
            try
            {
                var arn = await Ops.CreateAsync(full, Attributes(), tags.Tags);
                Say("good", Loc.T("sns.created", full));
                _tab = "details";
                _ = ReloadAndSelect(arn);
                return null;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadAndSelect(string arn)
    {
        if (_topics is null) { if (CurrentSection != "topics") Go("topics"); return; }
        await _topics.ReloadAsync(false);
        _topics.Table.Activate(arn);
    }
}
