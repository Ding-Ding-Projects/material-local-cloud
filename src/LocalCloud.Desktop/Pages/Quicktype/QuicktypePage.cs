using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Quicktype;

[Page("quicktype", 74, "qt.title", Icon = 0xe86f, Group = "system")]
public sealed class QuicktypePage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => QuicktypeStrings.All;
    private const string Sample = "{\n  \"id\": 1,\n  \"name\": \"Ada\",\n  \"tags\": [\"a\", \"b\"],\n  \"address\": { \"city\": \"London\", \"zip\": null },\n  \"orders\": [ { \"sku\": \"x\", \"qty\": 2 }, { \"sku\": \"y\", \"qty\": 2.5, \"note\": \"gift\" } ]\n}";
    private TextBox _json = null!;

    public override FrameworkElement Build()
    {
        _json = FeatureUi.Area(Loc.T("qt.json"), Sample, 200);
        var tabs = FeatureUi.Tabs(Loc.T("qt.tabs"), (Loc.T("qt.types"), TypesTab), (Loc.T("qt.tree"), TreeTab));
        var load = Ui.Action(Loc.T("qt.open"), () => { var f = FeatureUi.PickOpen("JSON|*.json;*.txt|All files|*.*"); if (f is not null) _json.Text = File.ReadAllText(f); }, "Outlined");
        var format = Ui.Action(Loc.T("qt.format"), () => { try { _json.Text = JsonTreeEdit.Format(JsonTreeEdit.Parse(_json.Text)); } catch (Exception e) when (e is System.Text.Json.JsonException or FormatException) { Context.Notify(e.Message, "warn"); } }, "Outlined");
        return Ui.PageFrame(Loc.T("qt.title"), Loc.T("qt.help"), new StackPanel { Children = { FeatureUi.Field(Loc.T("qt.json"), _json), FeatureUi.Buttons(load, format), tabs } });
    }

    private FrameworkElement TypesTab()
    {
        var target = FeatureUi.Combo(Loc.T("qt.target"), QuicktypeEngine.Targets, "C#");
        var root = Ui.Input("Root", Loc.T("qt.root")); root.Width = 180; root.Tag = "literal";
        var output = FeatureUi.Area(Loc.T("qt.output"), "", 260, true); var status = FeatureUi.Status();
        void Run()
        {
            try { output.Text = QuicktypeEngine.FromJson((string)target.SelectedItem, _json.Text, root.Text.Trim().Length == 0 ? "Root" : root.Text.Trim()); status.Text = ""; }
            catch (Exception e) when (e is System.Text.Json.JsonException or FormatException) { status.Text = Loc.T("qt.invalid", e.Message); }
        }
        target.SelectionChanged += (_, _) => Run(); root.TextChanged += (_, _) => Run(); _json.TextChanged += (_, _) => Run();
        var copy = Ui.Action(Loc.T("qt.copy"), () => Ui.CopyToClipboard(output.Text), "Outlined");
        var save = Ui.Action(Loc.T("qt.save"), () => { var f = FeatureUi.PickSave("types." + QuicktypeEngine.Extension((string)target.SelectedItem)); if (f is not null) File.WriteAllText(f, output.Text); }, "Filled");
        Run();
        return new StackPanel { Children = { FeatureUi.Buttons(target, root, copy, save), status, output } };
    }

    private FrameworkElement TreeTab()
    {
        var tree = new TreeView { MinHeight = 220, MaxHeight = 360 }; System.Windows.Automation.AutomationProperties.SetName(tree, Loc.T("qt.tree"));
        var value = FeatureUi.Area(Loc.T("qt.value"), "", 70); var name = Ui.Input("", Loc.T("qt.newName")); name.Width = 160; name.Tag = "literal";
        var status = FeatureUi.Status(); IReadOnlyList<string>? selected = null;
        void Fill()
        {
            tree.Items.Clear(); status.Text = "";
            try { var node = JsonTreeEdit.Parse(_json.Text); tree.Items.Add(Item("$", node, [])); ((TreeViewItem)tree.Items[0]).IsExpanded = true; }
            catch (System.Text.Json.JsonException e) { status.Text = Loc.T("qt.invalid", e.Message); }
        }
        TreeViewItem Item(string label, JsonNode? node, List<string> path)
        {
            var item = new TreeViewItem { Header = label + ": " + JsonTreeEdit.Describe(node), Tag = path };
            if (node is JsonObject o) foreach (var (k, v) in o) item.Items.Add(Item(k, v, [.. path, k]));
            else if (node is JsonArray a) for (var i = 0; i < a.Count; i++) item.Items.Add(Item("[" + i + "]", a[i], [.. path, i.ToString()]));
            return item;
        }
        tree.SelectedItemChanged += (_, _) =>
        {
            if (tree.SelectedItem is not TreeViewItem t) return; selected = (List<string>)t.Tag;
            var node = JsonTreeEdit.Get(JsonTreeEdit.Parse(_json.Text), selected); value.Text = node is JsonValue ? node.ToJsonString() : "";
        };
        void Edit(Func<string, string> change) { try { _json.Text = change(_json.Text); Fill(); } catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException) { status.Text = e.Message; } }
        var set = Ui.Action(Loc.T("qt.set"), () => { if (selected is not null) Edit(d => JsonTreeEdit.Set(d, selected, value.Text)); }, "Filled");
        var add = Ui.Action(Loc.T("qt.add"), () => { if (selected is not null) Edit(d => JsonTreeEdit.Add(d, selected, name.Text.Trim(), value.Text.Length == 0 ? "null" : value.Text)); }, "Tonal");
        var remove = Ui.Action(Loc.T("qt.remove"), () => { if (selected is not null) Edit(d => JsonTreeEdit.Remove(d, selected)); }, "Outlined");
        _json.TextChanged += (_, _) => { if (tree.IsVisible) Fill(); };
        Fill();
        return new StackPanel { Children = { Ui.Muted(Loc.T("qt.treeHelp")), tree, FeatureUi.Field(Loc.T("qt.value"), value), FeatureUi.Buttons(name, set, add, remove), status } };
    }
}
