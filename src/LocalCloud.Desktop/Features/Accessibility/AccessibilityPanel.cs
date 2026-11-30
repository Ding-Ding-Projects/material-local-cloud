using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>The accessibility controls, shared by the page and the menu dialog.</summary>
public static class AccessibilityPanel
{
    public static FrameworkElement Build(PageContext ctx)
    {
        var s = ctx.Settings;
        var sample = Ui.Text(Loc.T("acc.sample"), Tokens.Type.Body, "Tx"); sample.TextWrapping = TextWrapping.Wrap;
        var size = Ui.Segments(AccessibilitySettings.Sizes.Select(v => (v.ToString(), v == 13 ? Loc.T("acc.size.default", v) : v.ToString())).ToList(), AccessibilitySettings.FontSize(s).ToString(), v => s.Set("acc.fontSize", int.Parse(v)), Loc.T("acc.size"));
        var line = Ui.Segments(AccessibilitySettings.LineHeights.Select(v => (v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×")).ToList(), s.GetDouble("acc.lineHeight", 1.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture), v => s.Set("acc.lineHeight", double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)), Loc.T("acc.line"));
        var filter = Ui.Segments(ColorFilter.Names.Select(n => (n, Loc.T("acc.filter." + n))).ToList(), AccessibilitySettings.Filter(s), v => s.Set("acc.filter", v), Loc.T("acc.filterLabel"));
        var width = Ui.Segments([("2", "2"), ("3", "3"), ("4", "4"), ("6", "6")], AccessibilitySettings.FocusWidth(s).ToString(), v => s.Set("acc.focusWidth", int.Parse(v)), Loc.T("acc.focusWidth"));
        var reset = SettingKit.Reset("acc.reset", () => { foreach (var k in AccessibilitySettings.Keys) s.Remove(k); ctx.Notify(Loc.T("acc.resetDone"), "good"); ctx.Rebuild?.Invoke(); });
        return Ui.Column(12,
            SettingKit.Section(Loc.T("acc.text"), sample, SettingKit.Setting("acc.size", "acc.size.help", size), SettingKit.Setting("acc.line", "acc.line.help", line),
                SettingKit.SwitchSetting("acc.dyslexia", "acc.dyslexia.help", s.GetBool("acc.dyslexia", false), v => s.Set("acc.dyslexia", v))),
            SettingKit.Section(Loc.T("acc.colour"), SettingKit.SwitchSetting("acc.contrast", "acc.contrast.help", s.GetBool("contrast", false), v => s.Set("contrast", v)),
                SettingKit.Setting("acc.filterLabel", "acc.filter.help", filter)),
            SettingKit.Section(Loc.T("acc.focusTitle"), SettingKit.SwitchSetting("acc.focus", "acc.focus.help", s.GetBool("acc.focus", false), v => s.Set("acc.focus", v)),
                SettingKit.Setting("acc.focusWidth", "acc.focusWidth.help", width)),
            SettingKit.Section(Loc.T("acc.more"), SettingKit.SwitchSetting("acc.motion", "acc.motion.help", s.GetBool("motion.reduced", false), v => s.Set("motion.reduced", v)),
                SettingKit.SwitchSetting("acc.button", "acc.button.help", s.GetBool("acc.button", true), v => s.Set("acc.button", v)), reset));
    }
}
