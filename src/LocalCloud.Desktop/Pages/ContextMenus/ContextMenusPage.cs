using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.ContextMenus;

[Page("context-menus", 220, "ctx.page", Icon = 0xe5d4, Group = "customise")]
public sealed class ContextMenusPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => ContextMenusStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var box = Ui.Input(Loc.T("ctx.try.box"), Loc.T("ctx.try.box")); box.Tag = "literal";
        var lines = Ui.Column(2, new[] { "ctx.cut", "ctx.copy", "ctx.paste", "ctx.selectAll", "ctx.copyText", "ctx.copyName", "ctx.whatIs", "ctx.palette", "ctx.notifications" }.Select(k => (UIElement)Ui.Text("• " + Loc.T(k), Tokens.Type.Body, "Dim")).ToArray());
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("ctx.page"), SettingKit.SwitchSetting("ctx.on", "ctx.on.help", s.GetBool("ctx.on", true), v => s.Set("ctx.on", v)),
                SettingKit.Reset("ctx.reset", () => { s.Remove("ctx.on"); Context.Notify(Loc.T("ctx.resetDone"), "good"); Context.Rebuild?.Invoke(); })),
            SettingKit.Section(Loc.T("ctx.try"), Ui.Text(Loc.T("ctx.try.text")), box),
            SettingKit.Section(Loc.T("ctx.lines"), lines));
        return Ui.PageFrame(Loc.T("ctx.page"), Loc.T("ctx.help"), body);
    }
}
