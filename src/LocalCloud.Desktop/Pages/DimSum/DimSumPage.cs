using System.Windows;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.DimSum;

[Page("dim-sum", 420, "dim.page", Icon = 0xe56c, Group = "system")]
public sealed class DimSumPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => DimSumStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        if (SchoolModeFeature.Active) return Ui.PageFrame(Loc.T("dim.page"), "", Ui.Muted(Loc.T("dim.school")));
        // The switch is a joke with a fixed answer: turning it off springs it back on and says why.
        System.Windows.Controls.Primitives.ToggleButton? sw = null;
        sw = Ui.Switch(Loc.T("dim.troll"), true, on => { if (!on) { Context.Notify(Loc.T("dim.troll.back"), "info"); sw!.IsChecked = true; s.Set("dimsum.trolled", s.GetInt("dimsum.trolled", 0) + 1); } });
        var state = Ui.Muted(Loc.T("dim.last", DimSumFeature.LastState ?? Loc.T("dim.none")));
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("dim.page"), Ui.Column(2, sw, Ui.Muted(Loc.T("dim.troll.help"))), Ui.Row(Ui.Action(Loc.T("dim.show"), () => { DimSumFeature.Show(s, true); }, "Filled", 0xe56c), new System.Windows.Controls.Border { Width = 8 }, Ui.Link(Loc.T("dim.catalogue"), DimSumFeature.OpenCatalogue)), state),
            SettingKit.Section(Loc.T("dim.fetch"), SettingKit.SwitchSetting("dim.fetch", "dim.fetch.help", s.GetBool("dimsum.fetch", false), v => s.Set("dimsum.fetch", v)), Ui.Muted(Loc.T("dim.source"))),
            SettingKit.Section(Loc.T("dim.rules"), Ui.Text(Loc.T("dim.rules.list"))));
        return Ui.PageFrame(Loc.T("dim.page"), Loc.T("dim.help"), body);
    }
}
