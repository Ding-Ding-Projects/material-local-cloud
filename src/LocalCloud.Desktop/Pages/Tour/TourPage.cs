using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Tour;

[Page("tour", 370, "tour.page", Icon = 0xe887, Group = "system")]
public sealed class TourPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => TourStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var saved = s.GetInt("tour.step", 0);
        var status = TourFeature.State.Status == TourStatus.Running ? Loc.T("tour.status.running")
            : s.GetBool("tour.done", false) ? Loc.T("tour.status.done")
            : saved > 0 ? Loc.T("tour.status.skipped", saved + 1) : Loc.T("tour.status.never");
        var steps = new StackPanel();
        for (var i = 0; i < TourSteps.All.Count; i++)
        {
            var step = TourSteps.All[i]; var idx = i;
            var go = Ui.Action(Loc.T("tour.go", i + 1) + ": " + Loc.T("tour.title." + step.Id), () => { TourFeature.State.Resume(idx); TourFeature.Show(); }, "Quiet");
            steps.Children.Add(go);
        }
        var start = Ui.Action(saved > 0 ? Loc.T("tour.resume", saved + 1) : Loc.T("tour.start"), () => TourFeature.Start(false), "Filled", 0xe887);
        var replay = Ui.Action(Loc.T("tour.replay"), () => TourFeature.Start(true), "Tonal", 0xf053);
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("tour.page"), Ui.Text(status, Tokens.Type.Body, "Tx", FontWeights.Medium), Ui.Row(start, new Border { Width = 8 }, replay),
                SettingKit.Reset("tour.reset", () => { s.Remove("tour.step"); s.Remove("tour.done"); Context.Notify(Loc.T("tour.resetDone"), "good"); Context.Rebuild?.Invoke(); })),
            SettingKit.Section(Loc.T("tour.steps"), steps));
        return Ui.PageFrame(Loc.T("tour.page"), Loc.T("tour.help"), body);
    }
}
