using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Exports;

[Page("exports", 73, "exp.title", Icon = 0xe2c4, Group = "system")]
public sealed class ExportsPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => ExportsStrings.All;

    public override FrameworkElement Build()
    {
        var name = Ui.Input("table", Loc.T("exp.name")); name.Width = 240; name.HorizontalAlignment = HorizontalAlignment.Left; name.Tag = "literal";
        var input = FeatureUi.Area(Loc.T("exp.input"), "id,name,notes\r\n1,\"Ada, Countess\",first\r\n2,Grace,\"line one\nline two\"", 140);
        var delimiter = FeatureUi.Combo(Loc.T("exp.delimiter"), ["Comma", "Tab"], "Comma");
        var format = FeatureUi.Combo(Loc.T("exp.format"), TableExporter.Formats, "CSV");
        var preview = FeatureUi.Area(Loc.T("exp.preview"), "", 160, true); var status = FeatureUi.Status();
        (IReadOnlyList<string>, IReadOnlyList<string[]>) Data() => TableExporter.ParseDelimited(input.Text, (string)delimiter.SelectedItem == "Tab" ? '\t' : ',');
        void Refresh()
        {
            var (h, r) = Data(); var f = (string)format.SelectedItem;
            var bytes = TableExporter.Render(f, name.Text, h, r, DateTimeOffset.Now);
            preview.Text = TableExporter.IsBinary(f) ? Loc.T("exp.binary", f, bytes.Length) : Encoding.UTF8.GetString(bytes);
            status.Text = Loc.T("exp.summary", h.Count, r.Count);
        }
        input.TextChanged += (_, _) => Refresh(); name.TextChanged += (_, _) => Refresh(); format.SelectionChanged += (_, _) => Refresh(); delimiter.SelectionChanged += (_, _) => Refresh();
        var open = Ui.Action(Loc.T("exp.open"), () => { var f = FeatureUi.PickOpen("Delimited text|*.csv;*.tsv;*.txt|All files|*.*"); if (f is null) return; input.Text = File.ReadAllText(f); delimiter.SelectedItem = f.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) ? "Tab" : "Comma"; }, "Outlined");
        var save = Ui.Action(Loc.T("exp.save"), () => ExportAttach.Save(name.Text, (string)format.SelectedItem, Data(), Context), "Filled");
        var copy = Ui.Action(Loc.T("exp.copy"), () => Ui.CopyToClipboard(preview.Text), "Outlined");
        Refresh();
        var body = new StackPanel { Children = { FeatureUi.Field(Loc.T("exp.name"), name), FeatureUi.Buttons(open, delimiter, format), FeatureUi.Field(Loc.T("exp.input"), input), status, FeatureUi.Buttons(save, copy), FeatureUi.Field(Loc.T("exp.preview"), preview), Ui.Muted(Loc.T("exp.note")) } };
        return Ui.PageFrame(Loc.T("exp.title"), Loc.T("exp.help"), body);
    }
}
