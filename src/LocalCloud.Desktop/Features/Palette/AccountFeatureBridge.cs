using System.Windows;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// Joins the account-level features to the shell's feature seam: their commands appear in the shell palette, a Settings card links to
/// each of their pages and the status bar shows unread notices. Shortcuts stay with this feature's own key handler so a key never runs twice.
/// </summary>
[Feature("account-features", Order = 50)]
public sealed class AccountFeatureBridge : IFeature, ICommandSource, ISettingsSection, IShellContributor
{
    private FeatureContext? _ctx;

    public IReadOnlyDictionary<string, Str> Strings { get; } = new Dictionary<string, Str>
    {
        ["bridge.title"] = new("Comfort, safety and tools", "舒適、安全與工具"),
        ["bridge.help"] = new("Notifications, accessibility, locks, schedules, extensions and more each have their own page.", "通知、無障礙、鎖、時間表、擴充功能等各有自己的頁面。"),
        ["bridge.unread"] = new("{0} unread", "{0} 則未讀"),
    };

    public void Init(FeatureContext context)
    {
        _ctx = context;
        NotificationHub.Changed += () => Application.Current?.Dispatcher.BeginInvoke(context.ShellChanged);
    }

    public string TitleKey => "bridge.title";
    public int Order => 60;

    private static readonly string[] Pages = ["notifications", "accessibility", "adhd", "school-mode", "locks", "authenticator", "schedules", "history", "data-folders", "extensions", "forge", "minecraft", "operations", "tour"];

    public FrameworkElement Build(PageContext context)
    {
        var wrap = new System.Windows.Controls.WrapPanel();
        foreach (var id in Pages)
        {
            var page = id;
            var info = PageRegistry.Discover().FirstOrDefault(p => p.Meta.Id == page);
            if (info is null) continue;
            var b = Ui.Action(Loc.T(info.Meta.TitleKey), () => context.Open(page), "Tonal"); b.Margin = new Thickness(0, 0, 8, 8);
            wrap.Children.Add(b);
        }
        return Ui.Column(8, Ui.Muted(Loc.T("bridge.help")), wrap);
    }

    public IEnumerable<FeatureCommand> Commands()
    {
        if (_ctx is null) yield break;
        // Pages and services are listed by the shell itself; this adds the commands and settings the features registered.
        foreach (var e in PaletteRegistry.All(_ctx.Page).Where(e => !e.Id.StartsWith("page.") && !e.Id.StartsWith("svc.")))
            yield return new FeatureCommand(e.Id, e.Title, e.Group, e.Icon, e.Run);
    }

    public IEnumerable<ShellItem> StatusItems()
    {
        var unread = NotificationHub.Unread;
        if (unread > 0 && _ctx is { } c) yield return new ShellItem("notices", Loc.T("bridge.unread", unread), 0xe7f5, Loc.T("notif.page"), () => c.Open("notifications"));
    }
}
