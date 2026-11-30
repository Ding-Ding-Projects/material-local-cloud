using System.Windows;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.RegexBuilder;

[Page("regex-builder", 70, "rx.title", Icon = 0xef7a, Group = "system")]
public sealed class RegexBuilderPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => RegexBuilderStrings.All;
    public override FrameworkElement Build()
    {
        var panel = new RegexBuilderPanel("page.regex-builder", _ => { }, Context.Notify);
        return Ui.PageFrame(Loc.T("rx.title"), Loc.T("rx.help"), panel.Build());
    }
}
