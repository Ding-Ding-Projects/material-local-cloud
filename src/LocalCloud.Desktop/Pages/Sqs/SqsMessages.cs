using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Sqs;

public sealed partial class SqsPage
{
    private readonly List<QueueMessage> _received = [];

    // ---- send and receive -----------------------------------------------------------------------------------

    private FrameworkElement MessagesSection()
    {
        if (_known.Count == 0 && Client is not null) _ = LoadKnownThenRebuild("messages");
        if (_messageQueue is null || _known.All(q => q.Url != _messageQueue)) _messageQueue = _known.FirstOrDefault()?.Url;
        if (_known.Count == 0) return Frame(Loc.T("sqs.nav.messages"), Loc.T("sqs.m.help"), K.Notice("info", Client is null ? Loc.T("kit.stopped") : Loc.T("sqs.m.noQueues"), Loc.T("sqs.create"), CreateQueue));

        var queue = new Drop(_known.Select(q => (q.Url, q.Name)).ToList(), _messageQueue!, Loc.T("sqs.m.queue"), literal: true, minWidth: 260);
        var fifo = () => _known.FirstOrDefault(q => q.Url == _messageQueue)?.Fifo == true;

        // Send
        var body = K.Code("", Loc.T("sqs.m.body"), 110);
        var delay = K.Line("0", Loc.T("sqs.m.delay"));
        var attrs = new TagEditor();
        var group = K.Line("console", Loc.T("sqs.m.group"));
        var dedup = K.Line("", Loc.T("sqs.m.dedup"));
        var fifoFields = new StackPanel { Children = { K.Field(Loc.T("sqs.m.group"), group), K.Field(Loc.T("sqs.m.dedup"), dedup) } };
        var send = Ui.Action(Loc.T("sqs.m.sendBtn"), async () =>
        {
            if (body.Text.Length == 0) { Say("warn", Loc.T("sqs.m.bodyEmpty")); return; }
            _ = int.TryParse(delay.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d);
            string id = "";
            if (await Do(async () => id = await Ops.SendAsync(_messageQueue!, body.Text, Math.Clamp(d, 0, 900), attrs.Tags, group.Text, dedup.Text))) { Say("good", Loc.T("sqs.m.sent", id)); body.Text = ""; }
        }, "Filled", 0xe163);
        var sendCard = Container.Create(Loc.T("sqs.m.send"), new StackPanel
        {
            Children = { K.Field(Loc.T("sqs.m.body"), body), K.Field(Loc.T("sqs.m.delay"), delay), fifoFields, K.Field(Loc.T("sqs.m.attrs"), attrs, Loc.T("sqs.m.attrsHint")), send },
        });

        // Receive
        var max = K.Line("10", Loc.T("sqs.m.max"));
        var wait = K.Line("0", Loc.T("sqs.m.wait"));
        var vis = K.Line("", Loc.T("sqs.m.vis"));
        var table = ReceivedTable();
        async Task Poll()
        {
            _ = int.TryParse(max.Text.Trim(), out var m); _ = int.TryParse(wait.Text.Trim(), out var w);
            int? v = int.TryParse(vis.Text.Trim(), out var vv) ? vv : null;
            List<QueueMessage> got = [];
            if (!await Do(async () => got = await Ops.ReceiveAsync(_messageQueue!, m == 0 ? 10 : m, w, v))) return;
            foreach (var g in got) { _received.RemoveAll(r => r.Id == g.Id); _received.Add(g); }
            table.SetItems(_received.OrderByDescending(r => r.Received).ToList());
            if (got.Count == 0) Say("info", Loc.T("sqs.m.empty"));
        }
        var poll = Ui.Action(Loc.T("sqs.m.poll"), () => _ = Poll(), "Filled", 0xe5d5);
        var auto = Ui.Switch(Loc.T("sqs.m.auto"), false, _ => { });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        timer.Tick += async (_, _) => { if (auto.IsChecked == true) await Poll(); };
        var receiveCard = Container.Create(Loc.T("sqs.m.receive"), new StackPanel
        {
            Children = { K.Field(Loc.T("sqs.m.max"), max), K.Field(Loc.T("sqs.m.wait"), wait, "0 - 20"), K.Field(Loc.T("sqs.m.vis"), vis), K.Buttons(poll), auto },
        });

        void Sync()
        {
            fifoFields.Visibility = fifo() ? Visibility.Visible : Visibility.Collapsed;
            delay.IsEnabled = !fifo();
        }
        queue.Changed += url => { _messageQueue = url; _received.Clear(); table.SetItems([]); Sync(); };
        Sync();

        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition()); columns.ColumnDefinitions.Add(new ColumnDefinition());
        sendCard.Margin = new Thickness(0, 0, 8, 0); receiveCard.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(receiveCard, 1); columns.Children.Add(sendCard); columns.Children.Add(receiveCard);

        var purge = Ui.Action(Loc.T("sqs.m.purge"), async () =>
        {
            if (_known.FirstOrDefault(q => q.Url == _messageQueue) is { } q) await PurgeAsync([q]);
        }, "Outlined", 0xe872);
        var root = new StackPanel
        {
            Children = { K.Field(Loc.T("sqs.m.queue"), queue), columns, new Border { Height = 16 }, Container.Create(Loc.T("sqs.m.received"), table, null, purge) },
        };
        root.Unloaded += (_, _) => timer.Stop();
        root.Loaded += (_, _) => timer.Start();
        return Frame(Loc.T("sqs.nav.messages"), Loc.T("sqs.m.help"), root);
    }

    private ResourceTable<QueueMessage> ReceivedTable()
    {
        var countdowns = new Dictionary<string, (TextBlock Label, QueueMessage Message)>();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        string Left(QueueMessage m)
        {
            var seconds = (int)Math.Ceiling((m.Received.AddSeconds(m.VisibilitySeconds) - DateTimeOffset.UtcNow).TotalSeconds);
            return seconds <= 0 ? Loc.T("sqs.m.expired") : Loc.T("sqs.m.seconds", seconds);
        }
        Column<QueueMessage>[] columns =
        [
            new("id", Loc.T("sqs.m.col.id"), m => m.Id, 260, Mono: true, Default: false),
            new("body", Loc.T("sqs.m.col.body"), m => m.Body.ReplaceLineEndings(" "), 0, IsLink: true),
            new("count", Loc.T("sqs.m.col.count"), m => m.ReceiveCount.ToString(CultureInfo.InvariantCulture), 90, Mono: true, Sort: m => m.ReceiveCount),
            new("sent", Loc.T("sqs.m.col.sent"), m => K.Time(m.Sent), 170, Mono: true, Sort: m => m.Sent ?? default),
            new("visible", Loc.T("sqs.m.col.visible"), m => Left(m), 150, Sortable: false, Cell: m =>
            {
                var t = Ui.Text(Left(m), Tokens.Type.Body, "Tx", mono: true, wrap: false); t.Tag = "literal";
                countdowns[m.Id] = (t, m); return t;
            }),
        ];
        var table = new ResourceTable<QueueMessage>(Loc.T("sqs.m.received"), columns, m => m.Id, Context.Settings, "sqs.received", Loc.T("sqs.m.filter")) { EmptyText = Loc.T("sqs.m.none") };
        timer.Tick += (_, _) =>
        {
            foreach (var (id, (label, message)) in countdowns.ToList())
            {
                if (!label.IsLoaded) { countdowns.Remove(id); continue; }
                label.Text = Left(message);
            }
        };
        table.Loaded += (_, _) => timer.Start();
        table.Unloaded += (_, _) => timer.Stop();
        table.ActiveChanged += m =>
        {
            if (m is null) return;
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            panel.Children.Add(Ui.Heading(Loc.T("sqs.m.detail")));
            panel.Children.Add(K.Field(Loc.T("sqs.m.col.id"), K.Line(m.Id, Loc.T("sqs.m.col.id"))));
            panel.Children.Add(K.Field(Loc.T("sqs.m.col.body"), K.Code(m.Body, Loc.T("sqs.m.col.body"), 120, readOnly: true)));
            panel.Children.Add(Ui.Muted(Loc.T("sqs.m.detailAttrs")));
            panel.Children.Add(K.Props(m.Attributes.Select(a => (a.Key, a.Value, true)), 1));
            Context.Inspect(panel);
        };
        table.BulkActions.Add(new(Loc.T("sqs.m.delete"), selected => _ = DeleteReceivedAsync(table, selected)));
        table.BulkActions.Add(new(Loc.T("sqs.m.extend"), selected => _ = ExtendAsync(table, selected)));
        table.BulkActions.Add(new(Loc.T("sqs.m.copy"), selected => { Ui.CopyToClipboard(selected[0].Body); Context.Notify(Loc.T("kit.copied", Loc.T("sqs.m.col.body")), "good"); }, Single: true));
        table.OnRefresh = () => table.SetItems(_received.OrderByDescending(r => r.Received).ToList());
        return table;
    }

    private async Task DeleteReceivedAsync(ResourceTable<QueueMessage> table, IReadOnlyList<QueueMessage> selected)
    {
        var count = 0;
        if (!await Do(async () => count = await Ops.DeleteMessagesAsync(_messageQueue!, selected.Select(m => m.Receipt).ToList()))) return;
        _received.RemoveAll(r => selected.Any(s => s.Id == r.Id));
        table.SetItems(_received.OrderByDescending(r => r.Received).ToList());
        Say("good", Loc.T("sqs.m.deleted", count));
    }

    private async Task ExtendAsync(ResourceTable<QueueMessage> table, IReadOnlyList<QueueMessage> selected)
    {
        if (!await Do(async () => { foreach (var m in selected) await Ops.ChangeVisibilityAsync(_messageQueue!, m.Receipt, 30); }, Loc.T("sqs.m.extended"))) return;
        for (var i = 0; i < _received.Count; i++)
            if (selected.Any(s => s.Id == _received[i].Id)) _received[i] = _received[i] with { Received = DateTimeOffset.UtcNow, VisibilitySeconds = 30 };
        table.SetItems(_received.OrderByDescending(r => r.Received).ToList());
    }

    private async Task LoadKnownThenRebuild(string section)
    {
        try
        {
            var list = await Ops.ListAsync();
            if (list.Count == 0) return;
            _known = list;
            if (CurrentSection == section) Go(section);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
    }

    // ---- message moves --------------------------------------------------------------------------------------

    private FrameworkElement MovesSection()
    {
        if (_known.Count == 0 && Client is not null) _ = LoadKnownThenRebuild("moves");
        Column<MoveTask>[] columns =
        [
            new("source", Loc.T("sqs.mv.col.source"), t => ArnName(t.Source), 0, IsLink: true),
            new("dest", Loc.T("sqs.mv.col.dest"), t => t.Destination.Length == 0 ? Loc.T("sqs.mv.original") : ArnName(t.Destination), 0, LiteralText: false),
            new("status", Loc.T("sqs.mv.col.status"), t => t.Status, 130, Cell: t => K.State(t.Status == "RUNNING" ? "pending" : t.Status == "COMPLETED" ? "active" : t.Status == "FAILED" ? "failed" : "stopped")),
            new("moved", Loc.T("sqs.mv.col.moved"), t => $"{t.Moved} / {t.Total}", 110, Mono: true, Sort: t => t.Moved),
            new("started", Loc.T("sqs.mv.col.started"), t => K.Time(t.Started), 170, Mono: true, Sort: t => t.Started ?? default),
        ];
        var list = new ListView<MoveTask>(this, Loc.T("sqs.nav.moves"), columns, t => t.Handle + t.Source, "sqs.moves", Loc.T("sqs.mv.filter"), Loc.T("sqs.mv.empty"), LoadMoves,
            t => new StackPanel { Margin = new Thickness(16, 12, 48, 12), Children = { Ui.Heading(ArnName(t.Source)), new Border { Height = 8 }, K.Props([(Loc.T("sqs.mv.col.status"), t.Status, false), ("Handle", t.Handle, true), (Loc.T("sqs.mv.col.dest"), t.Destination.Length == 0 ? Loc.T("sqs.mv.original") : t.Destination, t.Destination.Length > 0), (Loc.T("sqs.mv.col.moved"), $"{t.Moved} / {t.Total}", true), (Loc.T("kit.error"), t.Reason, true)], 3) } });
        list.Table.BulkActions.Add(new(Loc.T("sqs.mv.cancel"), selected => _ = CancelMovesAsync(list, selected)));
        OnReload(() => _ = list.ReloadAsync(true));
        _ = list.ReloadAsync(false);
        var start = Ui.Action(Loc.T("sqs.mv.start"), () => StartMove(list), "Filled", 0xe5d5);
        return Frame(Loc.T("sqs.nav.moves"), Loc.T("sqs.mv.help"), list.Split, null, null, list.Table.RefreshButton(), list.Table.ActionsButton(), start);
    }

    private static string ArnName(string arn) => arn[(arn.LastIndexOf(':') + 1)..];

    private async Task<List<MoveTask>> LoadMoves()
    {
        var all = new List<MoveTask>();
        foreach (var q in _known)
        {
            try { all.AddRange(await Ops.MoveTasksAsync(q.Arn)); }
            catch (LocalCloud.Client.EngineException) { }
        }
        return all.OrderByDescending(t => t.Started).ToList();
    }

    private async Task CancelMovesAsync(ListView<MoveTask> list, IReadOnlyList<MoveTask> selected)
    {
        if (await Do(async () => { foreach (var t in selected.Where(t => t.Status == "RUNNING")) await Ops.CancelMoveAsync(t.Handle); }, Loc.T("sqs.mv.cancelled"))) await list.ReloadAsync(false);
    }

    private void StartMove(ListView<MoveTask> list)
    {
        if (_known.Count == 0) { Say("warn", Loc.T("sqs.m.noQueues")); return; }
        var source = new Drop(_known.Select(q => (q.Arn, q.Name)).ToList(), _known[0].Arn, Loc.T("sqs.mv.source"), literal: true, minWidth: 260);
        var dest = new Drop(_known.Select(q => (q.Arn, q.Name)).Prepend(("", Loc.T("sqs.mv.original"))).ToList(), "", Loc.T("sqs.mv.dest"), literal: true, minWidth: 260);
        var body = new StackPanel { Children = { K.Field(Loc.T("sqs.mv.source"), source), K.Field(Loc.T("sqs.mv.dest"), dest) } };
        Form(Loc.T("sqs.mv.start"), body, Loc.T("sqs.mv.start"), async () =>
        {
            if (source.Value.Length == 0) return Loc.T("sqs.mv.needSource");
            var handle = await Ops.StartMoveAsync(source.Value, dest.Value);
            Say("good", Loc.T("sqs.rd.moveStarted", handle));
            return null;
        }, () => _ = list.ReloadAsync(false));
    }

    // ---- create wizard --------------------------------------------------------------------------------------

    private void CreateQueue()
    {
        var type = "standard";
        var name = K.Line("", Loc.T("sqs.w.name"), null);
        var suffix = Ui.Muted("");
        var visibility = K.Line("30", Loc.T("sqs.f.visibility")); var retention = K.Line("345600", Loc.T("sqs.f.retention"));
        var delay = K.Line("0", Loc.T("sqs.f.delay")); var size = K.Line("262144", Loc.T("sqs.f.maxSize")); var wait = K.Line("0", Loc.T("sqs.f.wait"));
        var dedup = K.Check(Loc.T("sqs.w.dedup"), false);
        var scope = new Drop([("queue", Loc.T("sqs.w.scopeQueue")), ("messageGroup", Loc.T("sqs.w.scopeGroup"))], "queue", Loc.T("sqs.w.scope"));
        var throughput = new Drop([("perQueue", Loc.T("sqs.w.tpQueue")), ("perMessageGroupId", Loc.T("sqs.w.tpGroup"))], "perQueue", Loc.T("sqs.w.throughput"));
        var access = new Drop([("basic", Loc.T("sqs.w.accessBasic")), ("advanced", Loc.T("sqs.w.accessAdv"))], "basic", Loc.T("sqs.w.access"));
        var policy = new PolicyEditor(Loc.T("sqs.tab.policy"), "", PolicyKind.Resource, null, 150);
        var enc = new Drop([("none", Loc.T("sqs.w.encNone")), ("sse", Loc.T("sqs.w.encSse")), ("kms", Loc.T("sqs.w.encKms"))], "none", Loc.T("sqs.tab.encryption"));
        var kms = K.Line("", Loc.T("sqs.enc.kms"));
        var useDlq = K.Check(Loc.T("sqs.rd.enable"), false);
        var dlq = new Drop(_known.Count == 0 ? [("", Loc.T("sqs.rd.pick"))] : _known.Select(q => (q.Arn, q.Name)).ToList(), _known.FirstOrDefault()?.Arn ?? "", Loc.T("sqs.rd.dlq"), literal: true, minWidth: 260);
        var maxReceives = K.Line("10", Loc.T("sqs.rd.max"));
        var tags = new TagEditor();
        var review = new StackPanel();
        string FullName() => type == "fifo" && !name.Text.Trim().EndsWith(".fifo", StringComparison.Ordinal) ? name.Text.Trim() + ".fifo" : name.Text.Trim();

        var typeSegments = Ui.Segments([("standard", Loc.T("sqs.standard")), ("fifo", Loc.T("sqs.fifo"))], type, v => { type = v; suffix.Text = v == "fifo" ? FullName() : ""; }, Loc.T("sqs.col.type"));
        name.TextChanged += (_, _) => suffix.Text = type == "fifo" ? FullName() : "";
        suffix.Tag = "literal";

        FrameworkElement StepType() => new StackPanel { Children = { K.InfoCard(Loc.T("sqs.w.type"), Loc.T("sqs.w.typeInfo")), K.Field(Loc.T("sqs.col.type"), typeSegments), K.Field(Loc.T("sqs.w.name"), name, Loc.T("sqs.w.nameHint")), suffix } };
        string? ValidType()
        {
            var full = FullName();
            if (!SqsOps.ValidName(full, type == "fifo")) return Loc.T("sqs.w.nameBad");
            return _known.Any(q => q.Name == full) ? Loc.T("sqs.w.nameUsed") : null;
        }

        var fifoPanel = new StackPanel { Children = { K.Divider(), dedup, K.Field(Loc.T("sqs.w.scope"), scope), K.Field(Loc.T("sqs.w.throughput"), throughput) } };
        FrameworkElement StepConfig()
        {
            var panel = new StackPanel
            {
                Children =
                {
                    K.InfoCard(Loc.T("sqs.w.config"), Loc.T("sqs.w.configInfo")),
                    K.Field(Loc.T("sqs.f.visibility"), visibility, "0 - 43200"), K.Field(Loc.T("sqs.f.retention"), retention, "60 - 1,209,600"), K.Field(Loc.T("sqs.f.delay"), delay, "0 - 900"),
                    K.Field(Loc.T("sqs.f.maxSize"), size, "1,024 - 262,144"), K.Field(Loc.T("sqs.f.wait"), wait, "0 - 20"), fifoPanel,
                },
            };
            panel.IsVisibleChanged += (_, _) => fifoPanel.Visibility = type == "fifo" ? Visibility.Visible : Visibility.Collapsed;
            fifoPanel.Visibility = type == "fifo" ? Visibility.Visible : Visibility.Collapsed;
            return panel;
        }
        string? ValidConfig()
        {
            foreach (var (label, box, min, max) in new[] { (Loc.T("sqs.f.visibility"), visibility, 0, 43200), (Loc.T("sqs.f.retention"), retention, 60, 1209600), (Loc.T("sqs.f.delay"), delay, 0, 900), (Loc.T("sqs.f.maxSize"), size, 1024, 262144), (Loc.T("sqs.f.wait"), wait, 0, 20) })
                if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) || n < min || n > max) return Loc.T("sqs.range", label, min, max);
            return null;
        }

        FrameworkElement StepAccess()
        {
            policy.Text = SqsOps.AccessTemplate("arn:aws:sqs:" + Region + ":" + Account + ":" + FullName(), Account, "sqs:SendMessage");
            policy.Text = K.Pretty(policy.Text);
            var policyCard = new StackPanel { Children = { policy }, Visibility = Visibility.Collapsed };
            access.Changed += v => policyCard.Visibility = v == "advanced" ? Visibility.Visible : Visibility.Collapsed;
            return new StackPanel
            {
                Children =
                {
                    K.InfoCard(Loc.T("sqs.w.access"), Loc.T("sqs.w.accessInfo")),
                    K.Field(Loc.T("sqs.w.access"), access), policyCard, K.Divider(),
                    K.Field(Loc.T("sqs.tab.encryption"), enc), K.Field(Loc.T("sqs.enc.kms"), kms), K.Divider(),
                    useDlq, K.Field(Loc.T("sqs.rd.dlq"), dlq), K.Field(Loc.T("sqs.rd.max"), maxReceives, "1 - 1000"),
                },
            };
        }
        string? ValidAccess()
        {
            if (access.Value == "advanced" && policy.Check() > 0) return Loc.T("sqs.policy.errors");
            if (enc.Value == "kms" && kms.Text.Trim().Length == 0) return Loc.T("sqs.enc.kms");
            if (useDlq.IsChecked == true)
            {
                if (dlq.Value.Length == 0) return Loc.T("sqs.rd.needQueue");
                if (!int.TryParse(maxReceives.Text.Trim(), out var n) || n is < 1 or > 1000) return Loc.T("sqs.rd.maxRange");
            }
            return null;
        }

        Dictionary<string, string> Attributes()
        {
            var map = new Dictionary<string, string>
            {
                ["VisibilityTimeout"] = visibility.Text.Trim(), ["MessageRetentionPeriod"] = retention.Text.Trim(), ["DelaySeconds"] = delay.Text.Trim(),
                ["MaximumMessageSize"] = size.Text.Trim(), ["ReceiveMessageWaitTimeSeconds"] = wait.Text.Trim(),
            };
            if (type == "fifo")
            {
                map["ContentBasedDeduplication"] = dedup.IsChecked == true ? "true" : "false";
                map["DeduplicationScope"] = scope.Value;
                map["FifoThroughputLimit"] = scope.Value == "messageGroup" ? "perMessageGroupId" : throughput.Value;
                map.Remove("DelaySeconds");
            }
            if (access.Value == "advanced" && policy.Text.Trim().Length > 0) map["Policy"] = K.Compact(policy.Text);
            if (enc.Value == "sse") map["SqsManagedSseEnabled"] = "true";
            if (enc.Value == "kms") map["KmsMasterKeyId"] = kms.Text.Trim();
            if (useDlq.IsChecked == true) map["RedrivePolicy"] = SqsOps.RedrivePolicy(dlq.Value, int.Parse(maxReceives.Text.Trim(), CultureInfo.InvariantCulture));
            return map;
        }

        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                review.Children.Clear();
                var a = Attributes();
                review.Children.Add(K.Props(
                [
                    (Loc.T("sqs.w.name"), FullName(), true), (Loc.T("sqs.col.type"), type == "fifo" ? Loc.T("sqs.fifo") : Loc.T("sqs.standard"), false),
                    (Loc.T("sqs.f.visibility"), visibility.Text, true), (Loc.T("sqs.f.retention"), retention.Text, true), (Loc.T("sqs.f.wait"), wait.Text, true),
                    (Loc.T("sqs.w.access"), access.Value == "advanced" ? Loc.T("sqs.w.accessAdv") : Loc.T("sqs.w.accessBasic"), false),
                    (Loc.T("sqs.tab.encryption"), enc.Value == "kms" ? kms.Text : enc.Value == "sse" ? Loc.T("sqs.w.encSse") : Loc.T("sqs.w.encNone"), enc.Value == "kms"),
                    (Loc.T("sqs.rd.dlq"), a.ContainsKey("RedrivePolicy") ? ArnName(dlq.Value) : Loc.T("kit.none"), a.ContainsKey("RedrivePolicy")),
                ], 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("sqs.w.review"), Loc.T("sqs.w.reviewInfo")));
            host.Children.Add(review);
            host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium));
            host.Children.Add(tags);
            return host;
        }

        Wizard(Loc.T("sqs.w.title"),
        [
            new(Loc.T("sqs.w.type"), StepType, ValidType),
            new(Loc.T("sqs.w.config"), StepConfig, ValidConfig),
            new(Loc.T("sqs.w.access"), StepAccess, ValidAccess),
            new(Loc.T("sqs.w.tags"), StepReview),
        ], Loc.T("sqs.w.finish"), async () =>
        {
            var full = FullName();
            try
            {
                var url = await Ops.CreateAsync(full, Attributes(), tags.Tags);
                Say("good", Loc.T("sqs.created", full));
                _tab = "details";
                _ = ReloadAndSelect(url);
                return null;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadAndSelect(string url)
    {
        if (_queues is null) { if (CurrentSection != "queues") Go("queues"); return; }
        await _queues.ReloadAsync(false);
        _queues.Table.Activate(url);
    }
}
