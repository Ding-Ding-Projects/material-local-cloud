using System.Reflection;
using System.Windows;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages;

/// <summary>
/// Marks a page. The shell finds every class with this attribute at start, so adding a page means adding files
/// under <c>Pages/&lt;Area&gt;</c> and nothing else.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class PageAttribute(string id, int order, string titleKey) : Attribute
{
    public string Id { get; } = id;
    public int Order { get; } = order;
    public string TitleKey { get; } = titleKey;
    /// <summary>A Material Symbols code point for the rail.</summary>
    public int Icon { get; init; } = 0xe871;
    /// <summary>The rail group: "main", "build" or "system".</summary>
    public string Group { get; init; } = "main";
    /// <summary>False keeps the page out of the first-run set of open tabs; it stays in the New tab catalogue.</summary>
    public bool OpenByDefault { get; init; } = true;
}

/// <summary>What a page may use. Pages never reach into the shell.</summary>
public sealed class PageContext(Settings settings, EngineHost engine, Action<string> open, Action<string, string> notify, Action<FrameworkElement?> inspect)
{
    public Settings Settings { get; } = settings;
    public EngineHost Engine { get; } = engine;
    public Action<byte[]?>? ApplyWording { get; set; }
    public Action? ClearWording { get; set; }
    /// <summary>Rebuilds the window and every open page, for example after a language or theme change.</summary>
    public Action? Rebuild { get; set; }
    /// <summary>Shows a dialog card over the window. Set by the shell.</summary>
    public Action<FrameworkElement, Action?, Func<bool>?>? ShowDialogAction { get; set; }
    public Action? HideDialogAction { get; set; }
    public void ShowDialog(FrameworkElement card, Action? closed = null, Func<bool>? canClose = null) => ShowDialogAction?.Invoke(card, closed, canClose);
    public void HideDialog() => HideDialogAction?.Invoke();
    public void Open(string pageId) => open(pageId);
    public void Notify(string message, string kind = "info") => notify(message, kind);
    /// <summary>Shows details in the shell's collapsible inspector. Pass null to clear it.</summary>
    public void Inspect(FrameworkElement? content) => inspect(content);
}

/// <summary>One entry in a page's own left navigation.</summary>
public sealed record NavItem(string Key, string Label, int? Count = null);
/// <summary>A titled group of navigation entries.</summary>
public sealed record NavGroup(string Title, IReadOnlyList<NavItem> Items);

/// <summary>One page. Build the whole view in <see cref="Build"/>; the shell calls it again when the language changes.</summary>
public abstract class PageBase
{
    public PageContext Context { get; internal set; } = null!;
    /// <summary>The page's own strings, registered once. Keep them in a file named after the page.</summary>
    public virtual IReadOnlyDictionary<string, Str> Strings => new Dictionary<string, Str>();
    public abstract FrameworkElement Build();
    /// <summary>The page's own left navigation. Null shows the list of every page instead.</summary>
    public virtual IReadOnlyList<NavGroup>? Nav => null;
    /// <summary>The key of the selected entry in <see cref="Nav"/>.</summary>
    public virtual string? NavSelected => null;
    /// <summary>Called when an entry in <see cref="Nav"/> is chosen.</summary>
    public virtual void NavGo(string key) { }
    /// <summary>Raise this when the navigation entries or the selection changed, so the shell redraws the left navigation.</summary>
    public Action? NavChanged { get; internal set; }
    /// <summary>Called when the tab becomes visible, and about every two seconds while the engine runs.</summary>
    public virtual void Refresh() { }
    /// <summary>True while the page holds edits that closing would lose; the shell then asks first.</summary>
    public virtual bool HasUnsavedWork => false;
    /// <summary>Clears unsaved work after the person agreed to discard it.</summary>
    public virtual void Discard() { }
}

public sealed record PageInfo(PageAttribute Meta, Type Type);

public static class PageRegistry
{
    public static IReadOnlyList<PageInfo> Discover() =>
        typeof(PageRegistry).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false } && t.IsSubclassOf(typeof(PageBase)))
            .Select(t => (Meta: t.GetCustomAttribute<PageAttribute>(), Type: t))
            .Where(x => x.Meta is not null)
            .Select(x => new PageInfo(x.Meta!, x.Type))
            .OrderBy(x => x.Meta.Order).ThenBy(x => x.Meta.Id, StringComparer.Ordinal)
            .ToList();

    public static PageBase Create(PageInfo info, PageContext context)
    {
        var page = (PageBase)Activator.CreateInstance(info.Type)!;
        page.Context = context;
        Loc.Register(page.Strings);
        return page;
    }
}
