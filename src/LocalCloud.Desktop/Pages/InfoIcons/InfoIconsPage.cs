using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.InfoIcons;

[Page("info-icons", 230, "info.page", Icon = 0xe88e, Group = "customise")]
public sealed class InfoIconsPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => InfoIconsStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var search = new SearchBox(Loc.T("info.search"), Loc.T("info.search"));
        var list = new StackPanel(); var count = Ui.Muted("");
        var keys = Loc.Keys.Where(k => k.EndsWith(".help", StringComparison.Ordinal) || k.EndsWith(".more", StringComparison.Ordinal)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        void Render()
        {
            list.Children.Clear();
            var shown = keys.Where(k => search.Matches(Loc.T(k) + " " + k)).ToList();
            count.Text = Loc.T("info.count", shown.Count);
            foreach (var k in shown.Take(300))
            {
                var key = Ui.Text(k, Tokens.Type.Caption, "Mut", mono: true); key.Tag = "literal";
                list.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 0, 10), Children = { key, Ui.Text(Loc.T(k)) } });
            }
        }
        search.Changed += Render; Render();
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("info.page"), SettingKit.SwitchSetting("info.icons", "info.icons.help", s.GetBool("info.icons", true), v => s.Set("info.icons", v)),
                SettingKit.Reset("info.reset", () => { s.Remove("info.icons"); Context.Notify(Loc.T("info.resetDone"), "good"); Context.Rebuild?.Invoke(); })),
            SettingKit.Section(Loc.T("info.page"), search, count, list));
        return Ui.PageFrame(Loc.T("info.page"), Loc.T("info.help"), body);
    }
}
