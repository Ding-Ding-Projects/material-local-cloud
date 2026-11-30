using System.Windows;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.UnlockLadder;

[Page("unlock-ladder", 300, "ladder.page", Icon = 0xe8d5, Group = "customise")]
public sealed class UnlockLadderPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => UnlockLadderStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var left = LadderDialogs.Ladder.Ledger.SkipsLeft();
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("ladder.rules"), Ui.Text(Loc.T("ladder.rules.list")), Ui.Muted(Loc.T("ladder.honest")),
                SchoolModeFeature.Active ? Ui.Text(Loc.T("ladder.school"), Tokens.Type.Label, "Warn") : new System.Windows.Controls.Border(),
                Ui.Text(Loc.T("ladder.status", left, LadderRules.SkipsPerHour), Tokens.Type.Body, "Tx", FontWeights.Medium)),
            SettingKit.Section(Loc.T("lock.page"), Ui.Muted(Loc.T("lock.help")), Ui.Row(Ui.Action(Loc.T("lock.page"), () => Context.Open("locks"), "Tonal", 0xe899), new System.Windows.Controls.Border { Width = 8 }, Ui.Action(Loc.T("support.page"), () => Context.Open("support-desk"), "Tonal", 0xe8fd))));
        return Ui.PageFrame(Loc.T("ladder.page"), Loc.T("ladder.help"), body);
    }
}
