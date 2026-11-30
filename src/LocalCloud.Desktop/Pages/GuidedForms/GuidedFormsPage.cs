using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.GuidedForms;

[Page("guided-forms", 400, "gf.page", Icon = 0xe887, Group = "customise")]
public sealed class GuidedFormsPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => GuidedFormsStrings.All;

    public static GuidedFormSpec Spec(Settings s, Action refresh) => new("quick-folder", "gf.example",
    [
        new("name", "gf.name", "gf.name.help", FieldKind.Text, "Documents", FieldRules.Name()),
        new("folder", "gf.folder", "gf.folder.help", FieldKind.Path, Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), FieldRules.ExistingFolder()),
        new("minutes", "gf.minutes", "gf.minutes.help", FieldKind.Number, "15", FieldRules.Range(1, 1440)),
        new("kind", "gf.kind", "gf.kind.help", FieldKind.Choice, "Explorer", FieldRules.OneOf(["Explorer", "Terminal"]), ["Explorer", "Terminal"]),
    ],
    values =>
    {
        var list = s.GetList("guided.folders").ToList();
        var name = values["name"].Trim();
        if (list.Any(x => x.StartsWith(name + "|", StringComparison.Ordinal))) return "gf.duplicate";
        list.Add(name + "|" + values["folder"] + "|" + values["minutes"] + "|" + values["kind"]);
        s.Set("guided.folders", list); refresh();
        return null;
    });

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var list = new StackPanel();
        void Render()
        {
            list.Children.Clear();
            var items = s.GetList("guided.folders");
            if (items.Count == 0) list.Children.Add(Ui.Muted(Loc.T("gf.none")));
            foreach (var item in items)
            {
                var it = item;
                var t = Ui.Text(it.Replace('|', ' '), Tokens.Type.Body, "Tx"); t.Tag = "literal";
                var row = new DockPanel(); var rm = Ui.IconButton(0xe92e, Loc.T("gf.remove") + ": " + it.Split('|')[0], () => { s.Set("guided.folders", s.GetList("guided.folders").Where(x => x != it)); Render(); });
                DockPanel.SetDock(rm, Dock.Right); row.Children.Add(rm); row.Children.Add(t);
                list.Children.Add(row);
            }
        }
        Render();
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("gf.example"), Ui.Muted(Loc.T("gf.example.note")), GuidedFormView.Build(Context, Spec(s, Render))),
            SettingKit.Section(Loc.T("gf.saved"), list));
        return Ui.PageFrame(Loc.T("gf.page"), Loc.T("gf.help"), body);
    }
}
