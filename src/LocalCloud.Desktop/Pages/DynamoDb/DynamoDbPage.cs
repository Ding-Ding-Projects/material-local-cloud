using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.DynamoDb;

/// <summary>The DynamoDB console: tables with indexes, streams, TTL and tags, and an item explorer with a query builder and item editor.</summary>
[Page("dynamodb", 31, "ddb.title", Icon = 0xf20e)]
public sealed partial class DynamoDbPage : ConsolePage
{
    private ListView<TableInfo>? _tables;
    private List<TableInfo> _known = [];
    private string _tab = "overview";

    public override IReadOnlyDictionary<string, Str> Strings => DynamoDbStrings.All;
    protected override string DefaultSection => "tables";
    protected override string ProductKey => "ddb.title";
    private DynamoDbOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("ddb.group.data"), [new("tables", Loc.T("ddb.nav.tables"), _known.Count), new("items", Loc.T("ddb.nav.items"))]),
    ];

    protected override FrameworkElement Section(string key) => key == "items" ? ItemsSection() : TablesSection();

    // ---- tables ---------------------------------------------------------------------------------------------

    private FrameworkElement TablesSection()
    {
        Column<TableInfo>[] columns =
        [
            new("name", Loc.T("ddb.col.name"), t => t.Name, 0, IsLink: true),
            new("status", Loc.T("ddb.col.status"), t => t.Status, 120, Cell: t => K.State(t.Status)),
            new("pk", Loc.T("ddb.col.pk"), t => t.Partition + " (" + t.TypeOf(t.Partition) + ")", 170, Mono: true),
            new("sk", Loc.T("ddb.col.sk"), t => t.Sort is null ? "-" : t.Sort + " (" + t.TypeOf(t.Sort) + ")", 170, Mono: true),
            new("billing", Loc.T("ddb.col.billing"), t => t.Billing == "PROVISIONED" ? Loc.T("ddb.provisioned") : Loc.T("ddb.onDemand"), 130, LiteralText: false),
            new("items", Loc.T("ddb.col.items"), t => K.Num(t.Items), 100, Mono: true, Sort: t => t.Items),
            new("size", Loc.T("ddb.col.size"), t => K.Bytes(t.Size), 100, Mono: true, Default: false, Sort: t => t.Size),
            new("indexes", Loc.T("ddb.col.indexes"), t => t.Indexes.Count.ToString(CultureInfo.InvariantCulture), 90, Mono: true, Default: false, Sort: t => t.Indexes.Count),
            new("created", Loc.T("kit.created"), t => K.Time(t.Created), 170, Mono: true, Default: false, Sort: t => t.Created),
        ];
        _tables = new ListView<TableInfo>(this, Loc.T("ddb.nav.tables"), columns, t => t.Name, "ddb.tables", Loc.T("ddb.filter"), Loc.T("ddb.empty"), () => Ops.ListAsync(), Details);
        _tables.Table.EmptyAction = (Loc.T("ddb.create"), CreateTable);
        _tables.Loaded += list => { _known = list.ToList(); NavChanged?.Invoke(); };
        _tables.Table.BulkActions.Add(new(Loc.T("ddb.act.explore"), s => { _exTable = s[0].Name; Go("items"); }, Single: true));
        _tables.Table.BulkActions.Add(new(Loc.T("ddb.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        _tables.Table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteTablesAsync(s)));
        OnReload(() => _ = _tables.ReloadAsync(true));
        _ = _tables.ReloadAsync(false);
        var create = Ui.Action(Loc.T("ddb.create"), CreateTable, "Filled", 0xe145);
        return Frame(Loc.T("ddb.nav.tables"), Loc.T("ddb.tables.help"), _tables.Split, null, () => Show(Loc.T("ddb.title"), Ui.Text(Loc.T("ddb.tables.help"))), _tables.Table.RefreshButton(), _tables.Table.ActionsButton(), create);
    }

    private async Task DeleteTablesAsync(IReadOnlyList<TableInfo> selected)
    {
        var facts = selected.Select(t => (Loc.T("kit.name"), t.Name)).Append((Loc.T("ddb.col.items"), K.Num(selected.Sum(t => t.Items)))).ToList();
        var title = Loc.T("ddb.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture));
        var ok = await Destroy(title, Loc.T("ddb.confirm.deleteWarn"), facts, async () => { foreach (var t in selected) await Ops.DeleteAsync(t.Name); });
        if (ok) { Say("good", Loc.T("ddb.deleted", string.Join(", ", selected.Select(t => t.Name)))); await _tables!.ReloadAsync(false); }
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement Details(TableInfo t)
    {
        var name = Ui.Heading(t.Name); name.Tag = "literal";
        var head = Ui.Row(name, new Border { Width = 10 }, K.State(t.Status));
        var tabs = new TabStrip(
        [
            ("overview", Loc.T("ddb.tab.overview"), () => OverviewTab(t)),
            ("indexes", Loc.T("ddb.tab.indexes"), () => IndexesTab(t)),
            ("streams", Loc.T("ddb.tab.streams"), () => StreamsTab(t)),
            ("ttl", Loc.T("ddb.tab.ttl"), () => TtlTab(t)),
            ("tags", Loc.T("ddb.tab.tags"), () => TagsTab(t)),
        ], _tab);
        tabs.Changed += key => _tab = key;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(head); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement OverviewTab(TableInfo t)
    {
        var props = K.Props(
        [
            (Loc.T("ddb.col.pk"), t.Partition + " (" + t.TypeOf(t.Partition) + ")", true),
            (Loc.T("ddb.col.sk"), t.Sort is null ? "-" : t.Sort + " (" + t.TypeOf(t.Sort) + ")", true),
            (Loc.T("ddb.col.billing"), t.Billing == "PROVISIONED" ? Loc.T("ddb.provisioned") + $"  {t.Read} / {t.Write}" : Loc.T("ddb.onDemand"), false),
            (Loc.T("ddb.col.items"), K.Num(t.Items), true), (Loc.T("ddb.col.size"), K.Bytes(t.Size), true),
            (Loc.T("ddb.protection"), t.DeletionProtection ? Loc.T("kit.on") : Loc.T("kit.off"), false),
            (Loc.T("ddb.stream"), t.StreamEnabled ? t.StreamView : Loc.T("kit.off"), t.StreamEnabled),
            (Loc.T("kit.created"), K.Time(t.Created), true),
        ], 4);
        var edit = Ui.Action(Loc.T("ddb.editSettings"), () => EditSettings(t), "Outlined", 0xe9a2);
        var explore = Ui.Action(Loc.T("ddb.act.explore"), () => { _exTable = t.Name; Go("items"); }, "Filled", 0xef7a);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Copyable(Loc.T("kit.arn"), t.Arn, Context), props, K.Buttons(explore, edit) } };
    }

    private void EditSettings(TableInfo t)
    {
        var billing = "PAY_PER_REQUEST"; billing = t.Billing;
        var segments = Ui.Segments([("PAY_PER_REQUEST", Loc.T("ddb.onDemand")), ("PROVISIONED", Loc.T("ddb.provisioned"))], billing, v => billing = v, Loc.T("ddb.col.billing"));
        var read = K.Line(Math.Max(1, t.Read).ToString(CultureInfo.InvariantCulture), Loc.T("ddb.read")); var write = K.Line(Math.Max(1, t.Write).ToString(CultureInfo.InvariantCulture), Loc.T("ddb.write"));
        var protect = K.Check(Loc.T("ddb.protection"), t.DeletionProtection);
        var stream = new Drop(StreamOptions(), t.StreamEnabled ? t.StreamView : "", Loc.T("ddb.stream"));
        var body = new StackPanel { Children = { K.Field(Loc.T("ddb.col.billing"), segments), K.Field(Loc.T("ddb.read"), read), K.Field(Loc.T("ddb.write"), write), protect, new Border { Height = 8 }, K.Field(Loc.T("ddb.stream"), stream) } };
        Form(Loc.T("ddb.editSettings"), body, Loc.T("kit.save"), async () =>
        {
            if (!int.TryParse(read.Text.Trim(), out var r) || r < 1 || !int.TryParse(write.Text.Trim(), out var w) || w < 1) return Loc.T("ddb.capacityBad");
            await Ops.UpdateSettingsAsync(t, billing, r, w, protect.IsChecked == true, stream.Value.Length == 0 ? null : stream.Value);
            Say("good", Loc.T("ddb.saved", t.Name));
            return null;
        }, () => _ = _tables!.ReloadAndReopenAsync());
    }

    private static List<(string, string)> StreamOptions() =>
        [("", Loc.T("kit.off")), ("KEYS_ONLY", "KEYS_ONLY"), ("NEW_IMAGE", "NEW_IMAGE"), ("OLD_IMAGE", "OLD_IMAGE"), ("NEW_AND_OLD_IMAGES", "NEW_AND_OLD_IMAGES")];

    private FrameworkElement IndexesTab(TableInfo t)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        if (t.Indexes.Count == 0) host.Children.Add(Ui.Muted(Loc.T("ddb.noIndexes")));
        foreach (var i in t.Indexes)
        {
            var index = i;
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var n = Ui.Text(i.Name, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); n.Tag = "literal";
            var kind = Ui.Pill(i.Global ? Loc.T("ddb.gsi") : Loc.T("ddb.lsi"), "S3", "Dim");
            var keys = Ui.Text(i.Partition + (i.Sort is null ? "" : " / " + i.Sort) + "  ·  " + i.Projection, Tokens.Type.Label, "Dim", mono: true, wrap: false); keys.Tag = "literal";
            var state = K.State(i.Status);
            Grid.SetColumn(kind, 1); Grid.SetColumn(keys, 2); Grid.SetColumn(state, 3);
            grid.Children.Add(n); grid.Children.Add(kind); grid.Children.Add(keys); grid.Children.Add(state);
            if (i.Global)
            {
                var del = Ui.IconButton(0xe92e, Loc.T("ddb.deleteIndex", i.Name), async () =>
                {
                    var ok = await Destroy(Loc.T("ddb.confirm.deleteIndex", index.Name), Loc.T("ddb.confirm.deleteIndexWarn"), [(Loc.T("ddb.col.name"), t.Name), (Loc.T("ddb.index"), index.Name)], () => Ops.DeleteIndexAsync(t.Name, index.Name));
                    if (ok) { Say("good", Loc.T("ddb.indexDeleted", index.Name)); await _tables!.ReloadAndReopenAsync(); }
                });
                Grid.SetColumn(del, 4); grid.Children.Add(del);
            }
            host.Children.Add(grid);
        }
        var add = Ui.Action(Loc.T("ddb.createIndex"), () => CreateIndex(t), "Outlined", 0xe145);
        host.Children.Add(K.Buttons(add));
        return host;
    }

    private void CreateIndex(TableInfo t)
    {
        var name = K.Line("", Loc.T("ddb.index")); var pk = K.Line("", Loc.T("ddb.col.pk")); var sk = K.Line("", Loc.T("ddb.col.sk"));
        var pkType = new Drop([("S", "S"), ("N", "N"), ("B", "B")], "S", Loc.T("ddb.keyType")); var skType = new Drop([("S", "S"), ("N", "N"), ("B", "B")], "S", Loc.T("ddb.keyType"));
        var projection = new Drop([("ALL", "ALL"), ("KEYS_ONLY", "KEYS_ONLY")], "ALL", Loc.T("ddb.projection"));
        var body = new StackPanel { Children = { K.Field(Loc.T("ddb.index"), name, Loc.T("ddb.indexHint")), K.Field(Loc.T("ddb.col.pk"), Ui.Row(pk, new Border { Width = 8 }, pkType)), K.Field(Loc.T("ddb.col.sk") + " (" + Loc.T("ddb.optional") + ")", Ui.Row(sk, new Border { Width = 8 }, skType)), K.Field(Loc.T("ddb.projection"), projection) } };
        pk.MinWidth = 220; sk.MinWidth = 220;
        Form(Loc.T("ddb.createIndex"), body, Loc.T("kit.create"), async () =>
        {
            if (!DynamoExpr.ValidTableName(name.Text.Trim()) || pk.Text.Trim().Length == 0) return Loc.T("ddb.indexBad");
            await Ops.AddIndexAsync(t, new IndexSpec(name.Text.Trim(), true, pk.Text.Trim(), pkType.Value, sk.Text.Trim().Length == 0 ? null : sk.Text.Trim(), skType.Value, projection.Value));
            Say("good", Loc.T("ddb.indexCreated", name.Text.Trim()));
            return null;
        }, () => _ = _tables!.ReloadAndReopenAsync());
    }

    private FrameworkElement StreamsTab(TableInfo t)
    {
        if (!t.StreamEnabled) return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Notice("info", Loc.T("ddb.streamOff"), Loc.T("ddb.editSettings"), () => EditSettings(t)) } };
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        host.Children.Add(K.Copyable(Loc.T("ddb.streamArn"), t.StreamArn, Context));
        var results = new Border();
        Column<JsonObject>[] columns =
        [
            new("event", Loc.T("ddb.ev.event"), r => r["eventName"]?.ToString() ?? "", 110),
            new("keys", Loc.T("ddb.ev.keys"), r => string.Join(", ", (r["dynamodb"]?["Keys"] as JsonObject ?? []).Select(k => k.Key + "=" + DynamoExpr.Display(k.Value))), 0, Mono: true),
            new("seq", Loc.T("ddb.ev.seq"), r => r["dynamodb"]?["SequenceNumber"]?.ToString() ?? "", 220, Mono: true, Default: false),
            new("when", Loc.T("ddb.ev.when"), r => double.TryParse(r["dynamodb"]?["ApproximateCreationDateTime"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? K.Time(DateTimeOffset.FromUnixTimeSeconds((long)s)) : "", 170, Mono: true),
        ];
        void Load()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var records = await new DynamoDbOps(Client!).StreamRecordsAsync(t.StreamArn, 200);
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        var table = new ResourceTable<JsonObject>(Loc.T("ddb.tab.streams"), columns, r => r["eventID"]?.ToString() ?? Guid.NewGuid().ToString(), Context.Settings, "ddb.stream", Loc.T("ddb.ev.filter")) { EmptyText = Loc.T("ddb.ev.none") };
                        table.SetItems(records.AsEnumerable().Reverse());
                        table.ActiveChanged += r => { if (r is not null) Context.Inspect(Ui.Column(8, Ui.Heading(r["eventName"]?.ToString() ?? ""), K.Code(K.Pretty(r.ToJsonString()), Loc.T("ddb.ev.record"), 300, readOnly: true))); };
                        results.Child = table;
                    });
                }
                catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
            });
        }
        var reload = Ui.Action(Loc.T("kit.refresh"), Load, "Outlined", 0xe5d5);
        host.Children.Add(K.Buttons(reload)); host.Children.Add(results);
        Load();
        return host;
    }

    private FrameworkElement TtlTab(TableInfo t)
    {
        var status = Ui.Text("...", Tokens.Type.Body, "Tx", FontWeights.Medium); status.Tag = "literal";
        var attribute = K.Line("ttl", Loc.T("ddb.ttl.attribute"));
        _ = Task.Run(async () =>
        {
            try
            {
                var (s, a) = await new DynamoDbOps(Client!).TtlAsync(t.Name);
                await Application.Current.Dispatcher.InvokeAsync(() => { status.Text = s + (a is null ? "" : "  ·  " + a); if (a is not null) attribute.Text = a; });
            }
            catch (Exception) { }
        });
        var on = Ui.Action(Loc.T("ddb.ttl.enable"), async () => { if (await Do(() => Ops.SetTtlAsync(t.Name, attribute.Text.Trim(), true), Loc.T("ddb.ttl.saved"))) status.Text = "ENABLED  ·  " + attribute.Text.Trim(); }, "Filled");
        var off = Ui.Action(Loc.T("ddb.ttl.disable"), async () => { if (await Do(() => Ops.SetTtlAsync(t.Name, attribute.Text.Trim(), false), Loc.T("ddb.ttl.saved"))) status.Text = "DISABLED"; }, "Outlined");
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("ddb.ttl.help")), new Border { Height = 8 }, status, new Border { Height = 12 }, K.Field(Loc.T("ddb.ttl.attribute"), attribute), K.Buttons(on, off) } };
    }

    private FrameworkElement TagsTab(TableInfo t)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Show(IEnumerable<(string, string)> tags)
        {
            host.Children.Clear();
            var editor = new TagEditor(tags);
            host.Children.Add(editor); host.Children.Add(new Border { Height = 8 });
            host.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(t.Arn, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161));
        }
        Show([]);
        _ = Task.Run(async () =>
        {
            try { var tags = await new DynamoDbOps(Client!).TagsAsync(t.Arn); await Application.Current.Dispatcher.InvokeAsync(() => Show(tags.Select(x => (x.Key, x.Value)))); }
            catch (Exception) { }
        });
        return host;
    }

    // ---- create wizard --------------------------------------------------------------------------------------

    private void CreateTable()
    {
        var name = K.Line("", Loc.T("ddb.col.name")); var pk = K.Line("", Loc.T("ddb.col.pk")); var sk = K.Line("", Loc.T("ddb.col.sk"));
        var pkType = new Drop([("S", "S"), ("N", "N"), ("B", "B")], "S", Loc.T("ddb.keyType")); var skType = new Drop([("S", "S"), ("N", "N"), ("B", "B")], "S", Loc.T("ddb.keyType"));
        pk.MinWidth = 240; sk.MinWidth = 240;
        var billing = "PAY_PER_REQUEST";
        var capacity = new StackPanel { Visibility = Visibility.Collapsed };
        var read = K.Line("5", Loc.T("ddb.read")); var write = K.Line("5", Loc.T("ddb.write"));
        capacity.Children.Add(K.Field(Loc.T("ddb.read"), read)); capacity.Children.Add(K.Field(Loc.T("ddb.write"), write));
        var segments = Ui.Segments([("PAY_PER_REQUEST", Loc.T("ddb.onDemand")), ("PROVISIONED", Loc.T("ddb.provisioned"))], billing, v => { billing = v; capacity.Visibility = v == "PROVISIONED" ? Visibility.Visible : Visibility.Collapsed; }, Loc.T("ddb.col.billing"));
        var protect = K.Check(Loc.T("ddb.protection"), false);
        var stream = new Drop(StreamOptions(), "", Loc.T("ddb.stream"));
        var indexes = new List<(TextBox Name, TextBox Pk, Drop PkType, TextBox Sk, Drop SkType, Drop Projection, bool Global)>();
        var indexHost = new StackPanel();
        var tags = new TagEditor();
        var review = new StackPanel();

        void AddIndex(bool global)
        {
            var row = (K.Line("", Loc.T("ddb.index")), K.Line("", Loc.T("ddb.col.pk")), new Drop([("S", "S"), ("N", "N"), ("B", "B")], "S", Loc.T("ddb.keyType")), K.Line(global ? "" : "", Loc.T("ddb.col.sk")), new Drop([("S", "S"), ("N", "N"), ("B", "B")], "S", Loc.T("ddb.keyType")), new Drop([("ALL", "ALL"), ("KEYS_ONLY", "KEYS_ONLY")], "ALL", Loc.T("ddb.projection")), global);
            row.Item2.MinWidth = 220; row.Item4.MinWidth = 220;
            indexes.Add(row);
            var box = Ui.Card(new StackPanel
            {
                Children =
                {
                    Ui.Row(Ui.Pill(global ? Loc.T("ddb.gsi") : Loc.T("ddb.lsi"), "S3", "Dim"), new Border { Width = 8 }, Ui.Muted(global ? Loc.T("ddb.gsiHelp") : Loc.T("ddb.lsiHelp"))),
                    K.Field(Loc.T("ddb.index"), row.Item1), global ? K.Field(Loc.T("ddb.col.pk"), Ui.Row(row.Item2, new Border { Width = 8 }, row.Item3)) : new Border(),
                    K.Field(Loc.T("ddb.col.sk"), Ui.Row(row.Item4, new Border { Width = 8 }, row.Item5)), K.Field(Loc.T("ddb.projection"), row.Item6),
                },
            }, "S2", 12);
            box.Margin = new Thickness(0, 0, 0, 8);
            indexHost.Children.Add(box);
        }

        FrameworkElement StepName() => new StackPanel
        {
            Children =
            {
                K.InfoCard(Loc.T("ddb.w.name"), Loc.T("ddb.w.nameInfo")), K.Field(Loc.T("ddb.col.name"), name, Loc.T("ddb.w.nameHint")),
                K.Field(Loc.T("ddb.col.pk"), Ui.Row(pk, new Border { Width = 8 }, pkType)), K.Field(Loc.T("ddb.col.sk") + " (" + Loc.T("ddb.optional") + ")", Ui.Row(sk, new Border { Width = 8 }, skType)),
            },
        };
        string? ValidName()
        {
            if (!DynamoExpr.ValidTableName(name.Text.Trim())) return Loc.T("ddb.w.nameBad");
            if (_known.Any(t => t.Name == name.Text.Trim())) return Loc.T("ddb.w.nameUsed");
            if (pk.Text.Trim().Length == 0) return Loc.T("ddb.w.pkNeeded");
            return sk.Text.Trim().Length > 0 && sk.Text.Trim() == pk.Text.Trim() ? Loc.T("ddb.w.sameKey") : null;
        }
        FrameworkElement StepSettings() => new StackPanel { Children = { K.InfoCard(Loc.T("ddb.w.settings"), Loc.T("ddb.w.settingsInfo")), K.Field(Loc.T("ddb.col.billing"), segments), capacity, protect, new Border { Height = 8 }, K.Field(Loc.T("ddb.stream"), stream) } };
        string? ValidSettings() => billing == "PROVISIONED" && (!int.TryParse(read.Text.Trim(), out var r) || r < 1 || !int.TryParse(write.Text.Trim(), out var w) || w < 1) ? Loc.T("ddb.capacityBad") : null;
        FrameworkElement StepIndexes()
        {
            var add = Ui.Action(Loc.T("ddb.addGsi"), () => AddIndex(true), "Outlined", 0xe145);
            var addLocal = Ui.Action(Loc.T("ddb.addLsi"), () => { if (sk.Text.Trim().Length == 0) { Say("warn", Loc.T("ddb.lsiNeedsSort")); return; } AddIndex(false); }, "Outlined", 0xe145);
            return new StackPanel { Children = { K.InfoCard(Loc.T("ddb.w.indexes"), Loc.T("ddb.w.indexesInfo")), indexHost, K.Buttons(add, addLocal) } };
        }
        List<IndexSpec> Specs() => indexes.Where(i => i.Name.Text.Trim().Length > 0).Select(i => new IndexSpec(i.Name.Text.Trim(), i.Global, i.Global ? i.Pk.Text.Trim() : pk.Text.Trim(), i.Global ? i.PkType.Value : pkType.Value, i.Sk.Text.Trim().Length == 0 ? null : i.Sk.Text.Trim(), i.SkType.Value, i.Projection.Value)).ToList();
        string? ValidIndexes()
        {
            var names = new HashSet<string>();
            foreach (var i in indexes)
            {
                if (i.Name.Text.Trim().Length == 0) continue;
                if (!DynamoExpr.ValidTableName(i.Name.Text.Trim()) || !names.Add(i.Name.Text.Trim())) return Loc.T("ddb.indexBad");
                if (i.Global && i.Pk.Text.Trim().Length == 0) return Loc.T("ddb.indexBad");
                if (!i.Global && i.Sk.Text.Trim().Length == 0) return Loc.T("ddb.lsiNeedsSort");
            }
            return null;
        }
        TableSpec Spec() => new(name.Text.Trim(), pk.Text.Trim(), pkType.Value, sk.Text.Trim().Length == 0 ? null : sk.Text.Trim(), skType.Value, billing, int.TryParse(read.Text, out var r) ? r : 5, int.TryParse(write.Text, out var w) ? w : 5, protect.IsChecked == true, stream.Value.Length == 0 ? null : stream.Value, Specs());
        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                var s = Spec();
                review.Children.Clear();
                review.Children.Add(K.Props(
                [
                    (Loc.T("ddb.col.name"), s.Name, true), (Loc.T("ddb.col.pk"), s.Partition + " (" + s.PartitionType + ")", true), (Loc.T("ddb.col.sk"), s.Sort is null ? "-" : s.Sort + " (" + s.SortType + ")", true),
                    (Loc.T("ddb.col.billing"), s.Billing == "PROVISIONED" ? Loc.T("ddb.provisioned") + $" {s.Read}/{s.Write}" : Loc.T("ddb.onDemand"), false),
                    (Loc.T("ddb.protection"), s.DeletionProtection ? Loc.T("kit.on") : Loc.T("kit.off"), false), (Loc.T("ddb.stream"), s.StreamView ?? Loc.T("kit.off"), s.StreamView is not null),
                    (Loc.T("ddb.col.indexes"), s.Indexes.Count == 0 ? Loc.T("kit.none") : string.Join(", ", s.Indexes.Select(i => i.Name)), s.Indexes.Count > 0),
                ], 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("kit.review"), Loc.T("kit.reviewHelp"))); host.Children.Add(review); host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium)); host.Children.Add(tags);
            return host;
        }

        Wizard(Loc.T("ddb.create"),
        [
            new(Loc.T("ddb.w.name"), StepName, ValidName), new(Loc.T("ddb.w.settings"), StepSettings, ValidSettings),
            new(Loc.T("ddb.w.indexes"), StepIndexes, ValidIndexes), new(Loc.T("ddb.w.review"), StepReview),
        ], Loc.T("ddb.create"), async () =>
        {
            try { await Ops.CreateAsync(Spec(), tags.Tags); Say("good", Loc.T("ddb.created", name.Text.Trim())); _ = ReloadTables(name.Text.Trim()); return null; }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadTables(string select)
    {
        if (_tables is null) { _known = await Ops.ListAsync(); return; }
        await _tables.ReloadAsync(false);
        _tables.Table.Activate(select);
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
}
