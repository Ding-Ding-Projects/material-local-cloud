using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Sounds;

[Page("sounds", 240, "snd.page", Icon = 0xe050, Group = "customise")]
public sealed class SoundsPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => SoundsStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var volume = Ui.Input(Math.Clamp(s.GetInt("sounds.volume", 100), 0, 100).ToString(), Loc.T("snd.volume")); volume.Width = 80; volume.HorizontalAlignment = HorizontalAlignment.Left; volume.Tag = "literal";
        volume.TextChanged += (_, _) => { if (int.TryParse(volume.Text, out var n) && n is >= 0 and <= 100) s.Set("sounds.volume", n); };
        var played = Ui.Muted(Loc.T("snd.last", ActionSounds.PlayedCount));
        var cues = new List<UIElement>();
        foreach (var cue in ActionSounds.Cues)
        {
            var c = cue;
            var sw = Ui.Switch(Loc.T("snd.cue." + c), s.GetBool("sounds.cue." + c, true), v => s.Set("sounds.cue." + c, v));
            var test = Ui.Action(Loc.T("snd.test"), () => { ActionSounds.Play(s, c, force: true); played.Text = Loc.T("snd.last", ActionSounds.PlayedCount); }, "Tonal", 0xe037, Loc.T("snd.test") + ": " + Loc.T("snd.cue." + c));
            var row = new DockPanel(); DockPanel.SetDock(test, Dock.Right); row.Children.Add(test); row.Children.Add(sw);
            cues.Add(row);
        }
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("snd.page"),
                SettingKit.SwitchSetting("snd.master", "snd.master.help", s.GetBool("sounds", true), v => s.Set("sounds", v)),
                SettingKit.Setting("snd.volume", "snd.volume.help", volume),
                SettingKit.SwitchSetting("snd.quiet", "snd.quiet.help", s.GetBool("sounds.quiet", true), v => s.Set("sounds.quiet", v)),
                SettingKit.SwitchSetting("snd.low", "snd.low.help", s.GetBool("sounds.lowStimulation", false), v => s.Set("sounds.lowStimulation", v))),
            SettingKit.Section(Loc.T("snd.cues"), [.. cues, played,
                SettingKit.Reset("snd.reset", () => { foreach (var k in new[] { "sounds", "sounds.volume", "sounds.quiet", "sounds.lowStimulation" }.Concat(ActionSounds.Cues.Select(x => "sounds.cue." + x))) s.Remove(k); Context.Notify(Loc.T("snd.resetDone"), "good"); Context.Rebuild?.Invoke(); })]));
        return Ui.PageFrame(Loc.T("snd.page"), Loc.T("snd.help"), body);
    }
}
