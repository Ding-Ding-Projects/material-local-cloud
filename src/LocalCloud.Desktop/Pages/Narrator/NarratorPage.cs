using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Narrator;

[Page("narrator", 250, "narr.page", Icon = 0xe0b6, Group = "customise")]
public sealed class NarratorPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => NarratorStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var voices = Features.Narrator.Voices();
        var info = Ui.Muted(Features.Narrator.Unavailable is { } u ? Loc.T("narr.unavailable", u) : Loc.T("narr.voices", voices.Count));

        FrameworkElement Picker(string lang, Func<VoiceInfo, bool> filter)
        {
            var box = new ComboBox { MinWidth = 280, HorizontalAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(box, Loc.T(lang == "en" ? "narr.voiceEn" : "narr.voiceYue"));
            box.Items.Add(Loc.T("narr.default"));
            foreach (var v in voices.Where(filter)) box.Items.Add(v.Name);
            var current = s.GetString("narr.voice." + lang, "");
            box.SelectedItem = current.Length > 0 && box.Items.Contains(current) ? current : Loc.T("narr.default");
            box.SelectionChanged += (_, _) => s.Set("narr.voice." + lang, box.SelectedIndex <= 0 ? "" : (string)box.SelectedItem);
            return box;
        }
        FrameworkElement Number(string key, int min, int max, int fallback, string labelKey)
        {
            var box = Ui.Input(Math.Clamp(s.GetInt(key, fallback), min, max).ToString(), Loc.T(labelKey)); box.Width = 80; box.HorizontalAlignment = HorizontalAlignment.Left; box.Tag = "literal";
            box.TextChanged += (_, _) => { if (int.TryParse(box.Text, out var n) && n >= min && n <= max) s.Set(key, n); };
            return box;
        }
        var kinds = new WrapPanel();
        foreach (var k in NotificationHub.Kinds)
        {
            var kind = k;
            var chip = new System.Windows.Controls.Primitives.ToggleButton { Content = Loc.T("notif.kind." + k), IsChecked = Features.Narrator.KindEnabled(s, k), Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 6, 6) };
            AutomationProperties.SetName(chip, Loc.T("narr.kinds") + ": " + Loc.T("notif.kind." + k));
            chip.Click += (_, _) =>
            {
                var now = NotificationHub.Kinds.Where(x => x == kind ? chip.IsChecked == true : Features.Narrator.KindEnabled(s, x)).ToList();
                s.Set("narr.kinds", now.Count == 0 ? ["none"] : now);
            };
            kinds.Children.Add(chip);
        }
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("narr.page"), info,
                SettingKit.SwitchSetting("narr.on", "narr.on.help", s.GetBool("narr.on", false), v => s.Set("narr.on", v)),
                SettingKit.Setting("narr.kinds", "narr.kinds.help", kinds),
                Ui.Row(Ui.Action(Loc.T("narr.test"), () => Features.Narrator.Speak(s, Loc.T("narr.sample"), force: true), "Filled", 0xe037), new Border { Width = 8 },
                    Ui.Action(Loc.T("narr.test") + " 廣東話", () => Features.Narrator.Speak(s, Loc.T("narr.sampleYue"), force: true), "Tonal", 0xe037), new Border { Width = 8 },
                    Ui.Action(Loc.T("narr.stopNow"), Features.Narrator.Stop, "Quiet", 0xe047))),
            SettingKit.Section(Loc.T("narr.voiceEn"),
                SettingKit.Setting("narr.voiceEn", "narr.voiceEn.help", Picker("en", v => !Features.Narrator.IsChinese(v.Language))),
                SettingKit.Setting("narr.voiceYue", "narr.voiceYue.help", Picker("yue", v => Features.Narrator.IsChinese(v.Language))),
                SettingKit.Setting("narr.rate", "narr.rate.help", Number("narr.rate", -10, 10, 0, "narr.rate")),
                SettingKit.Setting("narr.pitch", "narr.pitch.help", Number("narr.pitch", -10, 10, 0, "narr.pitch")),
                SettingKit.Setting("narr.volume", "narr.volume.help", Number("narr.volume", 0, 100, 100, "narr.volume")),
                SettingKit.Reset("narr.reset", () => { foreach (var k in new[] { "narr.on", "narr.kinds", "narr.voice.en", "narr.voice.yue", "narr.rate", "narr.pitch", "narr.volume" }) s.Remove(k); Context.Notify(Loc.T("narr.resetDone"), "good"); Context.Rebuild?.Invoke(); })));
        return Ui.PageFrame(Loc.T("narr.page"), Loc.T("narr.help"), body);
    }
}
