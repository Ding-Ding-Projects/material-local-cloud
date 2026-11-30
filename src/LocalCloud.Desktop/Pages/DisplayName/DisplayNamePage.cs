using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.DisplayName;

[Page("display-name", 350, "name.page", Icon = 0xe3c9, Group = "customise")]
public sealed class DisplayNamePage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => DisplayNameStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var box = Ui.Input(DisplayNameFeature.Current(s), Loc.T("name.input")); box.MaxLength = AppIdentity.MaxNameLength; box.Tag = "literal";
        var message = Ui.Text("", Tokens.Type.Body, "Bad");
        void Say(string text, string brush) { message.Text = text; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }
        void Apply()
        {
            var summary = DisplayNameFeature.Rename(s, box.Text, out var err);
            if (summary is null) { Say(err.Length > 0 ? Loc.T("name.err." + err) : Loc.T("name.nochange"), err.Length > 0 ? "Bad" : "Warn"); return; }
            Say(Loc.T("name.done", DisplayNameFeature.Current(s)), "Good");
        }
        box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); };
        var current = Ui.Text(Loc.T("name.current", DisplayNameFeature.Current(s)), Tokens.Type.Body, "Tx", FontWeights.Medium); current.Tag = "literal";
        var shipped = Ui.Muted(Loc.T("name.shipped", AppIdentity.ShippedName)); shipped.Tag = "literal";
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("name.page"), current, shipped, SettingKit.Setting("name.input", "name.input.help", box),
                Ui.Row(Ui.Action(Loc.T("name.apply"), Apply, "Filled", 0xe3c9), new Border { Width = 8 }, Ui.Action(Loc.T("name.reset"), () => { DisplayNameFeature.Reset(s); box.Text = AppIdentity.ShippedName; Say(Loc.T("name.resetDone"), "Good"); }, "Tonal", 0xf053)), message),
            SettingKit.Section(Loc.T("name.unchanged"), Ui.Text(Loc.T("name.unchanged.list")),
                Ui.Text(Loc.T("name.data", FeaturePaths.DataDirectory), Tokens.Type.Label, "Mut", mono: true).Literal(), Ui.Text(Loc.T("name.diag", AppIdentity.DiagnosticsName), Tokens.Type.Label, "Mut", mono: true).Literal()));
        return Ui.PageFrame(Loc.T("name.page"), Loc.T("name.help"), body);
    }
}

internal static class TextExtensions
{
    public static TextBlock Literal(this TextBlock t) { t.Tag = "literal"; return t; }
}
