using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Adhd;

[Page("adhd", 260, "adhd.page", Icon = 0xe8f4, Group = "customise")]
public sealed class AdhdPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => AdhdStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var minutes = Ui.Input(Math.Clamp(s.GetInt("adhd.momentum.minutes", 20), 5, 240).ToString(), Loc.T("adhd.momentum.minutes")); minutes.Width = 80; minutes.HorizontalAlignment = HorizontalAlignment.Left; minutes.Tag = "literal";
        minutes.TextChanged += (_, _) => { if (int.TryParse(minutes.Text, out var n) && n is >= 5 and <= 240) s.Set("adhd.momentum.minutes", n); };
        var one = Ui.Input(s.GetString("adhd.one.text", ""), Loc.T("adhd.one.ask")); one.MaxLength = 140; one.Tag = "literal";
        one.LostFocus += (_, _) => s.Set("adhd.one.text", AdhdModes.CleanAction(one.Text));

        UIElement Mode(string id, params UIElement[] extra) => SettingKit.Section(Loc.T("adhd." + id), [SettingKit.SwitchSetting("adhd." + id, "adhd." + id + ".help", AdhdModes.On(s, id), v => s.Set(AdhdModes.Key(id), v)), .. extra]);
        var body = Ui.Column(0,
            Mode("focus"), Mode("low"), Mode("time"),
            Mode("one", one),
            Mode("momentum", SettingKit.Setting("adhd.momentum.minutes", "adhd.momentum.minutes.help", minutes)),
            SettingKit.Section(Loc.T("adhd.page"), Ui.Muted(Loc.T("adhd.school")),
                SettingKit.Reset("adhd.reset", () => { foreach (var id in AdhdModes.Ids) s.Remove(AdhdModes.Key(id)); Context.Notify(Loc.T("adhd.resetDone"), "good"); Context.Rebuild?.Invoke(); })));
        return Ui.PageFrame(Loc.T("adhd.page"), Loc.T("adhd.help"), body);
    }
}
