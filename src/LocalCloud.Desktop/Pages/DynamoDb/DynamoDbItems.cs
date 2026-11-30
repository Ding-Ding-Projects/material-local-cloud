using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.DynamoDb;

public sealed partial class DynamoDbPage
{
    private sealed class FilterRow
    {
        public string Attribute = "", Type = "S", Operator = "=", Value = "", Value2 = "";
    }

    private string? _exTable;
    private QueryMode _exMode = QueryMode.Query;
    private string _exIndex = "";
    private string _exPk = "", _exSkOp = "=", _exSk = "", _exSk2 = "";
    private int _exLimit = 25;
    private readonly List<FilterRow> _exFilters = [];
    private readonly List<JsonObject?> _exKeys = [null];
    private int _exPage;
    private string _exSummary = "";
    private List<JsonObject> _exItems = [];
    private JsonObject? _exNext;
    private QuerySpec? _exLast;

    private TableInfo? ExTable => _known.FirstOrDefault(t => t.Name == _exTable);

    private FrameworkElement ItemsSection()
    {
        if (_known.Count == 0 && Client is not null) _ = LoadKnownThenRebuild("items");
        if (_known.Count == 0) return Frame(Loc.T("ddb.nav.items"), Loc.T("ddb.items.help"), K.Notice("info", Client is null ? Loc.T("kit.stopped") : Loc.T("ddb.items.noTables"), Loc.T("ddb.create"), CreateTable));
        if (ExTable is null) { _exTable = _known[0].Name; _exIndex = ""; }
        var table = ExTable!;

        var tableDrop = new Drop(_known.Select(t => (t.Name, t.Name)).ToList(), table.Name, Loc.T("ddb.items.table"), literal: true, minWidth: 200);
        tableDrop.Changed += v => { _exTable = v; _exIndex = ""; _exPk = ""; _exSk = ""; _exSk2 = ""; _exKeys.Clear(); _exKeys.Add(null); _exPage = 0; _exItems = []; _exNext = null; Go("items"); };
        var mode = Ui.Segments([("Query", Loc.T("ddb.items.query")), ("Scan", Loc.T("ddb.items.scan"))], _exMode.ToString(), v => { _exMode = v == "Scan" ? QueryMode.Scan : QueryMode.Query; Go("items"); }, Loc.T("ddb.items.mode"));
        var indexDrop = new Drop(table.Indexes.Select(i => (i.Name, i.Name)).Prepend(("", Loc.T("ddb.items.tableIndex"))).ToList(), _exIndex, Loc.T("ddb.index"), literal: true);
        indexDrop.Changed += v => { _exIndex = v; _exPk = ""; _exSk = ""; _exSk2 = ""; Go("items"); };

        var (pkName, skName) = KeysFor(table);
        var pk = K.Line(_exPk, Loc.T("ddb.items.pkValue", pkName)); pk.TextChanged += (_, _) => _exPk = pk.Text; pk.MinWidth = 220;
        var skOp = new Drop(DynamoExpr.SortOperators.Select(o => (o, o)).ToList(), _exSkOp, Loc.T("ddb.items.skOp"), literal: true, minWidth: 130); skOp.Changed += v => { _exSkOp = v; };
        var sk = K.Line(_exSk, Loc.T("ddb.items.skValue", skName ?? "")); sk.TextChanged += (_, _) => _exSk = sk.Text; sk.MinWidth = 160;
        var sk2 = K.Line(_exSk2, Loc.T("ddb.items.skValue2", skName ?? "")); sk2.TextChanged += (_, _) => _exSk2 = sk2.Text; sk2.MinWidth = 160;

        var keyPanel = new StackPanel { Visibility = _exMode == QueryMode.Query ? Visibility.Visible : Visibility.Collapsed };
        keyPanel.Children.Add(K.Field(Loc.T("ddb.items.pk", pkName, table.TypeOf(pkName)), pk));
        if (skName is not null) keyPanel.Children.Add(K.Field(Loc.T("ddb.items.sk", skName, table.TypeOf(skName)), Ui.Row(skOp, new Border { Width = 8 }, sk, new Border { Width = 8 }, sk2)));

        var filterHost = new StackPanel();
        void RenderFilters()
        {
            filterHost.Children.Clear();
            foreach (var f in _exFilters)
            {
                var row = f;
                var attr = K.Line(row.Attribute, Loc.T("ddb.items.fAttr")); attr.MinWidth = 140; attr.TextChanged += (_, _) => row.Attribute = attr.Text;
                var type = new Drop(DynamoExpr.ScalarTypes.Where(x => x != "NULL").Select(x => (x, x)).ToList(), row.Type, Loc.T("ddb.keyType"), minWidth: 70); type.Changed += v => row.Type = v;
                var op = new Drop(DynamoExpr.FilterOperators.Select(x => (x, x)).ToList(), row.Operator, Loc.T("ddb.items.fOp"), literal: true, minWidth: 150); op.Changed += v => row.Operator = v;
                var val = K.Line(row.Value, Loc.T("ddb.items.fValue")); val.MinWidth = 140; val.TextChanged += (_, _) => row.Value = val.Text;
                var val2 = K.Line(row.Value2, Loc.T("ddb.items.fValue2")); val2.MinWidth = 120; val2.TextChanged += (_, _) => row.Value2 = val2.Text;
                var remove = Ui.IconButton(0xe5cd, Loc.T("kit.remove"), () => { _exFilters.Remove(row); RenderFilters(); });
                var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
                foreach (FrameworkElement e in new FrameworkElement[] { attr, type, op, val, val2, remove }) { e.Margin = new Thickness(0, 0, 8, 0); line.Children.Add(e); }
                filterHost.Children.Add(line);
            }
        }
        RenderFilters();
        var addFilter = Ui.Action(Loc.T("ddb.items.addFilter"), () => { _exFilters.Add(new FilterRow()); RenderFilters(); }, "Outlined", 0xe145);

        var limit = new Drop([("10", "10"), ("25", "25"), ("50", "50"), ("100", "100")], _exLimit.ToString(CultureInfo.InvariantCulture), Loc.T("ddb.items.pageSize"), minWidth: 90);
        limit.Changed += v => _exLimit = int.Parse(v, CultureInfo.InvariantCulture);
        var run = Ui.Action(Loc.T("ddb.items.run"), () => { _exKeys.Clear(); _exKeys.Add(null); _exPage = 0; _ = RunQuery(table); }, "Filled", 0xe037);
        var expression = Ui.Action(Loc.T("ddb.items.showExpression"), () => ShowExpression(table), "Outlined", 0xe86f);
        var form = Ui.Card(new StackPanel
        {
            Children =
            {
                new WrapPanel { Children = { K.Field(Loc.T("ddb.items.table"), tableDrop), Wide(K.Field(Loc.T("ddb.items.mode"), mode)), Wide(K.Field(Loc.T("ddb.index"), indexDrop)) } },
                keyPanel, Ui.Text(Loc.T("ddb.items.filters"), Tokens.Type.Body, "Tx", FontWeights.Medium), new Border { Height = 6 }, filterHost, K.Buttons(addFilter),
                K.Divider(), new WrapPanel { Children = { Wide(K.Buttons(run, expression)), Wide(Ui.Row(Ui.Muted(Loc.T("ddb.items.pageSize")), new Border { Width = 8 }, limit)) } },
            },
        });

        var results = new Border { Child = ResultsView(table) };
        _results = results;
        var create = Ui.Action(Loc.T("ddb.items.create"), () => EditItem(table, null), "Filled", 0xe145);
        var root = new StackPanel { Children = { form, new Border { Height = 12 }, results } };
        if (_exLast is not null && _exItems.Count > 0) { }
        return Frame(Loc.T("ddb.nav.items"), Loc.T("ddb.items.help"), root, null, null, create);
    }

    private Border? _results;

    private static FrameworkElement Wide(FrameworkElement e) { e.Margin = new Thickness(0, 0, 24, 0); return e; }

    private static (string Pk, string? Sk) KeysFor(TableInfo t, string? index = null)
    {
        if (!string.IsNullOrEmpty(index) && t.Indexes.FirstOrDefault(i => i.Name == index) is { } i) return (i.Partition, i.Sort);
        return (t.Partition, t.Sort);
    }

    private QuerySpec SpecFor(TableInfo table, JsonObject? start)
    {
        var (pkName, skName) = KeysFor(table, _exIndex);
        var sort = skName is not null && _exSk.Length > 0 ? new SortCondition(skName, table.TypeOf(skName), _exSkOp, _exSk, _exSk2) : null;
        var filters = _exFilters.Select(f => new FilterCondition(f.Attribute, f.Type, f.Operator, f.Value, f.Value2)).ToList();
        return new QuerySpec(_exMode, _exIndex.Length == 0 ? null : _exIndex, pkName, table.TypeOf(pkName), _exPk, sort, filters, _exLimit, false, start);
    }

    private void ShowExpression(TableInfo table)
    {
        try
        {
            var built = DynamoExpr.Build(SpecFor(table, null));
            var text = $"KeyConditionExpression: {built.KeyCondition ?? "-"}\nFilterExpression: {built.Filter ?? "-"}\nExpressionAttributeNames: {K.Pretty(built.Names.ToJsonString())}\nExpressionAttributeValues: {K.Pretty(built.Values.ToJsonString())}";
            Show(Loc.T("ddb.items.expression"), K.Code(text, Loc.T("ddb.items.expression"), 220, readOnly: true), 640);
        }
        catch (FormatException e) { Say("warn", Loc.T("ddb.items.badValue", e.Message)); }
    }

    private async Task RunQuery(TableInfo table)
    {
        QuerySpec spec;
        try { spec = SpecFor(table, _exKeys[_exPage]); DynamoExpr.Build(spec); }
        catch (FormatException e) { Say("warn", Loc.T("ddb.items.badValue", e.Message)); return; }
        if (_exMode == QueryMode.Query && _exPk.Trim().Length == 0) { Say("warn", Loc.T("ddb.items.needPk")); return; }
        ItemPage page = new([], null, 0, 0, 0);
        if (!await Do(async () => page = await Ops.RunAsync(table.Name, spec))) return;
        _exLast = spec; _exItems = page.Items; _exNext = page.LastKey;
        if (_exKeys.Count <= _exPage + 1) _exKeys.Add(page.LastKey);
        _exSummary = Loc.T("ddb.items.summary", page.Count, page.Scanned, page.Units.ToString("0.0", CultureInfo.InvariantCulture));
        if (_results is not null) _results.Child = ResultsView(table);
    }

    private FrameworkElement ResultsView(TableInfo table)
    {
        var host = new StackPanel();
        if (_exLast is null) { host.Children.Add(Ui.Card(Ui.Muted(Loc.T("ddb.items.runHint")), "S1", 16)); return host; }
        var (pk, sk) = KeysFor(table, _exIndex);
        var names = new List<string> { pk }; if (sk is not null) names.Add(sk);
        foreach (var n in _exItems.SelectMany(i => i.Select(p => p.Key)).Where(n => !names.Contains(n)).Distinct().Take(6)) names.Add(n);
        var columns = names.Select((n, idx) => new Column<JsonObject>(n, n, i => DynamoExpr.Display(i[n]), idx < 2 ? 190 : 0, Mono: true, IsLink: idx == 0)).ToList();
        var results = new ResourceTable<JsonObject>(Loc.T("ddb.nav.items"), columns, i => DynamoDbOps.KeyOf(table, i).ToJsonString(), Context.Settings, "ddb.items." + table.Name, Loc.T("ddb.items.filter")) { EmptyText = Loc.T("ddb.items.none") };
        results.SetItems(_exItems);
        results.ActiveChanged += i => { if (i is not null) InspectItem(table, i); };
        results.OnRefresh = () => _ = RunQuery(table);
        results.BulkActions.Add(new(Loc.T("kit.edit"), s => EditItem(table, s[0]), Single: true));
        results.BulkActions.Add(new(Loc.T("ddb.items.duplicate"), s => EditItem(table, s[0], duplicate: true), Single: true));
        results.BulkActions.Add(new(Loc.T("ddb.items.copyJson"), s => { Ui.CopyToClipboard(K.Pretty(s[0].ToJsonString())); Context.Notify(Loc.T("kit.copied", "JSON"), "good"); }, Single: true));
        results.BulkActions.Add(new(Loc.T("ddb.items.copyPlain"), s => { Ui.CopyToClipboard(K.Pretty(DynamoExpr.ItemToPlain(s[0]).ToJsonString())); Context.Notify(Loc.T("kit.copied", "JSON"), "good"); }, Single: true));
        results.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteItemsAsync(table, s)));

        var prev = Ui.Action(Loc.T("ddb.items.prev"), () => { _exPage--; _ = RunQuery(table); }, "Outlined", 0xe5cb); prev.IsEnabled = _exPage > 0;
        var next = Ui.Action(Loc.T("ddb.items.next"), () => { _exPage++; _ = RunQuery(table); }, "Outlined", 0xe5cc); next.IsEnabled = _exNext is not null;
        var summary = Ui.Text(_exSummary, Tokens.Type.Label, "Mut"); summary.Tag = "literal";
        var bar = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (FrameworkElement e in new FrameworkElement[] { prev, next, summary }) { e.Margin = new Thickness(0, 0, 12, 0); bar.Children.Add(e); }
        var actions = results.ActionsButton();
        host.Children.Add(Container.Create(Loc.T("ddb.items.results"), results, null, actions));
        host.Children.Add(bar);
        return host;
    }

    private void InspectItem(TableInfo table, JsonObject item)
    {
        var edit = Ui.Action(Loc.T("kit.edit"), () => EditItem(table, item), "Filled", 0xe3c9);
        var typed = K.Code(K.Pretty(item.ToJsonString()), Loc.T("ddb.items.typedJson"), 220, readOnly: true);
        var plain = K.Code(K.Pretty(DynamoExpr.ItemToPlain(item).ToJsonString()), Loc.T("ddb.items.plainJson"), 220, readOnly: true);
        var types = K.Props(item.Select(p => (p.Key, DynamoExpr.TypeOf(p.Value), true)), 1);
        Context.Inspect(Ui.Column(8, Ui.Heading(Loc.T("ddb.items.item")), K.Buttons(edit), Ui.Muted(Loc.T("ddb.items.plainJson")), plain, Ui.Muted(Loc.T("ddb.items.typedJson")), typed, Ui.Muted(Loc.T("ddb.items.types")), types));
    }

    private async Task DeleteItemsAsync(TableInfo table, IReadOnlyList<JsonObject> selected)
    {
        var facts = new List<(string, string)> { (Loc.T("ddb.col.name"), table.Name), (Loc.T("ddb.items.count"), K.Num(selected.Count)) };
        facts.AddRange(selected.Take(3).Select(i => (Loc.T("ddb.items.item"), DynamoExpr.Display(i[table.Partition]) + (table.Sort is null ? "" : " / " + DynamoExpr.Display(i[table.Sort])))));
        var ok = await Destroy(Loc.T("ddb.confirm.deleteItems", selected.Count), Loc.T("ddb.confirm.deleteItemsWarn"), facts, async () => { await Ops.DeleteItemsAsync(table.Name, selected.Select(i => DynamoDbOps.KeyOf(table, i)).ToList()); });
        if (ok) { Say("good", Loc.T("ddb.items.deleted", selected.Count)); await RunQuery(table); }
    }

    // ---- item editor ----------------------------------------------------------------------------------------

    private sealed class Row(TextBox name, Drop type, TextBox value) { public TextBox Name = name; public Drop Type = type; public TextBox Value = value; }

    private void EditItem(TableInfo table, JsonObject? existing, bool duplicate = false)
    {
        var current = existing is null ? NewItem(table) : (JsonObject)existing.DeepClone();
        var isNew = existing is null || duplicate;
        var view = "form";
        var rows = new List<Row>();
        var formHost = new StackPanel();
        var typedBox = K.Code("", Loc.T("ddb.items.typedJson"), 280);
        var plainBox = K.Code("", Loc.T("ddb.items.plainJson"), 280);
        var error = Ui.Text("", Tokens.Type.Body, "Bad"); error.Visibility = Visibility.Collapsed; error.Tag = "literal";

        void Fill()
        {
            rows.Clear();
            foreach (var (n, v) in current)
            {
                var type = DynamoExpr.TypeOf(v); if (type.Length == 0) type = "S";
                rows.Add(new Row(K.Line(n, Loc.T("ddb.items.attrName")), new Drop(DynamoExpr.AllTypes.Select(t => (t, t)).ToList(), type, Loc.T("ddb.keyType"), minWidth: 80), K.Line(DynamoExpr.ToRowText(v), Loc.T("ddb.items.attrValue"))));
            }
            RenderRows();
        }
        void RenderRows()
        {
            formHost.Children.Clear();
            foreach (var r in rows)
            {
                var row = r;
                var remove = Ui.IconButton(0xe5cd, Loc.T("kit.remove"), () => { rows.Remove(row); RenderRows(); });
                row.Name.Width = 170; row.Value.MinWidth = 260;
                var line = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
                foreach (FrameworkElement e in new FrameworkElement[] { row.Name, row.Type, row.Value, remove }) { e.Margin = new Thickness(0, 0, 8, 0); line.Children.Add(e); }
                formHost.Children.Add(line);
            }
            formHost.Children.Add(Ui.Action(Loc.T("ddb.items.addAttr"), () => { rows.Add(new Row(K.Line("", Loc.T("ddb.items.attrName")), new Drop(DynamoExpr.AllTypes.Select(t => (t, t)).ToList(), "S", Loc.T("ddb.keyType"), minWidth: 80), K.Line("", Loc.T("ddb.items.attrValue")))); RenderRows(); }, "Outlined", 0xe145));
        }
        // Reads the visible view into the canonical item; throws FormatException with a readable reason.
        void Read()
        {
            if (view == "form")
            {
                var item = new JsonObject();
                foreach (var r in rows)
                {
                    var name = r.Name.Text.Trim();
                    if (name.Length == 0) continue;
                    if (item.ContainsKey(name)) throw new FormatException(Loc.T("ddb.items.dupAttr", name));
                    try { item[name] = DynamoExpr.FromRow(r.Type.Value, r.Value.Text); }
                    catch (FormatException) { throw new FormatException(Loc.T("ddb.items.badAttr", name, r.Type.Value)); }
                }
                current = item;
            }
            else if (view == "typed")
            {
                try { current = JsonNode.Parse(typedBox.Text) as JsonObject ?? throw new FormatException(Loc.T("ddb.items.notObject")); }
                catch (JsonException e) { throw new FormatException(e.Message); }
            }
            else
            {
                try { current = DynamoExpr.ItemFromPlain(JsonNode.Parse(plainBox.Text) as JsonObject ?? throw new FormatException(Loc.T("ddb.items.notObject"))); }
                catch (JsonException e) { throw new FormatException(e.Message); }
            }
        }
        var views = new Dictionary<string, FrameworkElement> { ["form"] = Ui.Scroll(formHost), ["typed"] = typedBox, ["plain"] = plainBox };
        var viewHost = new Border { MaxHeight = 360 };
        void ShowView(string v)
        {
            view = v;
            if (v == "form") Fill(); else if (v == "typed") typedBox.Text = K.Pretty(current.ToJsonString()); else plainBox.Text = K.Pretty(DynamoExpr.ItemToPlain(current).ToJsonString());
            viewHost.Child = views[v];
        }
        var segments = Ui.Segments([("form", Loc.T("ddb.items.form")), ("typed", Loc.T("ddb.items.typedJson")), ("plain", Loc.T("ddb.items.plainJson"))], view, v =>
        {
            try { Read(); error.Visibility = Visibility.Collapsed; ShowView(v); }
            catch (FormatException e) { error.Text = e.Message; error.Visibility = Visibility.Visible; }
        }, Loc.T("ddb.items.view"));
        ShowView("form");

        var body = new StackPanel { Children = { Ui.Muted(Loc.T("ddb.items.editorHelp", table.Partition + (table.Sort is null ? "" : ", " + table.Sort))), new Border { Height = 8 }, segments, new Border { Height = 6 }, viewHost, new Border { Height = 4 }, error } };
        Form(Loc.T(isNew ? "ddb.items.create" : "ddb.items.edit"), body, Loc.T("kit.save"), async () =>
        {
            try { Read(); } catch (FormatException e) { return e.Message; }
            foreach (var key in new[] { table.Partition, table.Sort }.OfType<string>())
            {
                var expected = table.TypeOf(key);
                if (current[key] is not JsonObject v || v.First().Key != expected) return Loc.T("ddb.items.keyMissing", key, expected);
            }
            await Ops.PutAsync(table.Name, current);
            Say("good", Loc.T("ddb.items.saved"));
            return null;
        }, () => _ = RunQuery(table), 780);
    }

    private static JsonObject NewItem(TableInfo table)
    {
        var item = new JsonObject { [table.Partition] = new JsonObject { [table.TypeOf(table.Partition)] = "" } };
        if (table.Sort is { } s) item[s] = new JsonObject { [table.TypeOf(s)] = "" };
        return item;
    }
}
