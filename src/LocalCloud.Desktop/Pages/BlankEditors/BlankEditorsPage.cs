using System.Windows;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.BlankEditors;

[Page("blank-editors", 390, "be.page", Icon = 0xe3c9, Group = "system")]
public sealed class BlankEditorsPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => BlankEditorsStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var body = Ui.Column(0, [Ui.Muted(Loc.T("be.empty")), .. PresetEngine.Editors.Select(e => (UIElement)SettingKit.Section(Loc.T(e.NameKey), PresetBar.Build(Context, e)))]);
        return Ui.PageFrame(Loc.T("be.page"), Loc.T("be.help"), body);
    }
}
