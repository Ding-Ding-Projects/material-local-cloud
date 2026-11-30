using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Tools;

internal static class ToolsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["tools.title"] = new("Tools", "工具"),
        ["tools.help"] = new("Every tool, setting and help page that sits beside the services, grouped by what it is for. Pick one to open it in a tab.", "服務以外嘅所有工具、設定同說明頁面,按用途分組。揀一個就會喺分頁開啟。"),
        ["tools.filter"] = new("Filter tools", "篩選工具"),
        ["tools.none"] = new("No tool matches.", "冇符合嘅工具。"),
        ["tools.all"] = new("All tools", "全部工具"),
        ["tools.count"] = new("{0} pages", "{0} 個頁面"),
    };
}

/// <summary>
/// Every page that is not a service, grouped. The left navigation of a service stays short because the tools live here
/// and in the Services menu.
/// </summary>
[Page("tools", 60, "tools.title", Icon = 0xea3c, Group = "main")]
public sealed class ToolsPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => ToolsStrings.All;
    private static readonly string[] Groups = ["tools", "customise", "help", "build"];

    public override FrameworkElement Build()
    {
        var search = new SearchBox(Loc.T("tools.filter"), Loc.T("tools.filter"));
        var host = new StackPanel();
        var pages = PageRegistry.Discover().Where(p => Groups.Contains(p.Meta.Group)).OrderBy(p => Array.IndexOf(Groups, p.Meta.Group)).ThenBy(p => p.Meta.Order).ToList();

        void Render()
        {
            host.Children.Clear();
            var any = false;
            foreach (var group in pages.GroupBy(p => p.Meta.Group))
            {
                var shown = group.Where(p => search.Matches(Loc.T(p.Meta.TitleKey))).ToList();
                if (shown.Count == 0) continue;
                any = true;
                var head = Ui.Row(Ui.Heading(Loc.T("group." + group.Key)));
                var count = Ui.Muted(Loc.T("tools.count", shown.Count)); count.Margin = new Thickness(10, 12, 0, 0); head.Children.Add(count);
                host.Children.Add(head);
                var wrap = new WrapPanel();
                foreach (var info in shown)
                {
                    var id = info.Meta.Id;
                    var label = Loc.T(info.Meta.TitleKey);
                    var tile = new Button { Style = (Style)Application.Current.FindResource("Outlined"), Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(14, 10, 16, 10), MinWidth = 190, HorizontalContentAlignment = HorizontalAlignment.Left };
                    var icon = Ui.Icon(info.Meta.Icon, 22, "Tx"); icon.Margin = new Thickness(0, 0, 10, 0);
                    tile.Content = Ui.Row(icon, Ui.Text(label, Tokens.Type.Body, "Tx", wrap: false));
                    System.Windows.Automation.AutomationProperties.SetName(tile, label);
                    tile.Click += (_, _) => Context.Open(id);
                    wrap.Children.Add(tile);
                }
                host.Children.Add(wrap);
            }
            if (!any) host.Children.Add(Ui.Card(Ui.Muted(Loc.T("tools.none"))));
        }
        search.Changed += Render; Render();
        var body = Ui.Column(12, search.WithBuilder("tools"), host);
        return Ui.PageFrame(Loc.T("tools.title"), Loc.T("tools.help"), body);
    }
}
