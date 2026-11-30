using System.Windows;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Accessibility;

[Page("accessibility", 380, "acc.page", Icon = 0xe8f4, Group = "customise")]
public sealed class AccessibilityPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => AccessibilityStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        return Ui.PageFrame(Loc.T("acc.page"), Loc.T("acc.help"), AccessibilityPanel.Build(Context));
    }
}
