using System.Reflection;
using System.Windows;
using System.Windows.Input;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// Marks a feature. The shell finds every class with this attribute that implements <see cref="IFeature"/> at start, so a
/// feature plugs in by adding files under <c>Features/&lt;Name&gt;</c> and nothing else.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class FeatureAttribute(string id) : Attribute
{
    public string Id { get; } = id;
    /// <summary>Lower values start first and appear first in menus and settings.</summary>
    public int Order { get; init; } = 100;
}

/// <summary>What a feature may use. A feature never reaches into the shell.</summary>
public sealed class FeatureContext
{
    private readonly Action<string, string> _notify;
    private readonly Action<string> _open;
    private readonly Action<FrameworkElement?> _inspect;
    private readonly Action _shellChanged;

    internal FeatureContext(string id, PageContext page, Action<string, string> notify, Action<string> open, Action<FrameworkElement?> inspect, Action shellChanged)
    {
        Id = id; Page = page; _notify = notify; _open = open; _inspect = inspect; _shellChanged = shellChanged;
    }

    public string Id { get; }
    public PageContext Page { get; }
    public Settings Settings => Page.Settings;
    /// <summary>The profile folder in use. It is the folder given by <c>--profile</c> when a check runs; a feature that writes files writes only below it.</summary>
    public string ProfileFolder => Page.Settings.Folder;
    public EngineHost Engine => Page.Engine;
    public void Notify(string message, string kind = "info") => _notify(message, kind);
    public void Open(string pageId) => _open(pageId);
    public void Inspect(FrameworkElement? content) => _inspect(content);
    public void ShowDialog(FrameworkElement card, Action? closed = null, Func<bool>? canClose = null) => Page.ShowDialog(card, closed, canClose);
    public void HideDialog() => Page.HideDialog();
    /// <summary>Raise after the title-bar or status-bar contributions changed, so the shell redraws them.</summary>
    public void ShellChanged() => _shellChanged();
    /// <summary>Settings keys of a feature are namespaced so two features never collide: <c>feature.&lt;id&gt;.&lt;key&gt;</c>.</summary>
    public string Key(string name) => "feature." + Id + "." + name;
}

/// <summary>A feature. Implement the optional interfaces below on the same class to contribute to the shell.</summary>
public interface IFeature
{
    /// <summary>Called once at start, before the first window content is built.</summary>
    void Init(FeatureContext context);
    /// <summary>The feature's own strings, registered once with English and Cantonese together.</summary>
    IReadOnlyDictionary<string, Str> Strings => new Dictionary<string, Str>();
}

/// <summary>Adds a titled card to the Settings page.</summary>
public interface ISettingsSection
{
    string TitleKey { get; }
    int Order => 100;
    /// <summary>Builds the section body. Called again on every language, wording or theme change.</summary>
    FrameworkElement Build(PageContext context);
}

/// <summary>One command in the palette, optionally with a keyboard shortcut such as "Ctrl+Shift+L".</summary>
public sealed record FeatureCommand(string Id, string Title, string? Detail, int Icon, Action Run, string? Shortcut = null);

/// <summary>Adds commands to the command palette and, with a shortcut, to the window's key handling.</summary>
public interface ICommandSource
{
    /// <summary>Called each time the palette opens, so titles follow the current language.</summary>
    IEnumerable<FeatureCommand> Commands();
}

/// <summary>One entry in a context menu.</summary>
public sealed record ContextMenuItem(string Label, int? Icon, Action Run, bool Enabled = true);

/// <summary>Adds entries to the context menu of a surface. Surfaces are named by the page that shows the menu, for example "requests.row".</summary>
public interface IContextMenuSource
{
    IEnumerable<ContextMenuItem> Items(string surface, object? target);
}

/// <summary>A small item in the title bar or the status bar.</summary>
public sealed record ShellItem(string Key, string Text, int? Icon = null, string? Tooltip = null, Action? Click = null, bool Literal = false);

/// <summary>Adds items to the title bar and the status bar.</summary>
public interface IShellContributor
{
    IEnumerable<ShellItem> TitleItems() => [];
    IEnumerable<ShellItem> StatusItems() => [];
}

/// <summary>A keyboard shortcut parsed from text.</summary>
public readonly record struct Shortcut(Key Key, ModifierKeys Modifiers)
{
    public static bool TryParse(string? text, out Shortcut shortcut)
    {
        shortcut = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var mods = ModifierKeys.None; Key? key = null;
        foreach (var part in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= ModifierKeys.Control; break;
                case "shift": mods |= ModifierKeys.Shift; break;
                case "alt": mods |= ModifierKeys.Alt; break;
                default:
                    if (Enum.TryParse<Key>(part, true, out var k)) key = k; else return false;
                    break;
            }
        }
        if (key is null) return false;
        shortcut = new Shortcut(key.Value, mods);
        return true;
    }
}

/// <summary>Finds, starts and holds every feature. One instance serves the window.</summary>
public sealed class FeatureHost
{
    private readonly List<(FeatureAttribute Meta, IFeature Feature)> _features = new();

    /// <summary>The host of the running window, for helpers such as <see cref="ContextMenus"/>. Null until the shell starts it.</summary>
    public static FeatureHost? Current { get; private set; }

    public Action? ShellChanged { get; set; }
    public IReadOnlyList<string> Ids => _features.Select(f => f.Meta.Id).ToList();
    public IReadOnlyList<string> Failures => _failures;
    private readonly List<string> _failures = new();

    public static IReadOnlyList<Type> Discover() =>
        typeof(FeatureHost).Assembly.GetTypes()
            .Where(t => t is { IsAbstract: false, IsInterface: false } && typeof(IFeature).IsAssignableFrom(t) && t.GetCustomAttribute<FeatureAttribute>() is not null)
            .OrderBy(t => t.GetCustomAttribute<FeatureAttribute>()!.Order).ThenBy(t => t.GetCustomAttribute<FeatureAttribute>()!.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>Creates and initialises every discovered feature. One feature that throws never stops the others.</summary>
    public void Start(PageContext page, Action<string, string> notify, Action<string> open, Action<FrameworkElement?> inspect)
    {
        Current = this;
        foreach (var type in Discover())
        {
            var meta = type.GetCustomAttribute<FeatureAttribute>()!;
            try
            {
                var feature = (IFeature)Activator.CreateInstance(type)!;
                Loc.Register(feature.Strings);
                feature.Init(new FeatureContext(meta.Id, page, notify, open, inspect, () => ShellChanged?.Invoke()));
                _features.Add((meta, feature));
            }
            catch (Exception e) { _failures.Add(meta.Id + ": " + e.Message); }
        }
    }

    private IEnumerable<T> Each<T>() => _features.Select(f => f.Feature).OfType<T>();

    public IEnumerable<ISettingsSection> SettingsSections => Each<ISettingsSection>().OrderBy(s => s.Order);

    public IReadOnlyList<FeatureCommand> Commands()
    {
        var list = new List<FeatureCommand>();
        foreach (var source in Each<ICommandSource>())
        {
            try { list.AddRange(source.Commands()); } catch (Exception e) when (e is not OutOfMemoryException) { _failures.Add(source.GetType().Name + ": " + e.Message); }
        }
        return list;
    }

    public IReadOnlyList<ContextMenuItem> ContextItems(string surface, object? target)
    {
        var list = new List<ContextMenuItem>();
        foreach (var source in Each<IContextMenuSource>())
        {
            try { list.AddRange(source.Items(surface, target)); } catch (Exception e) when (e is not OutOfMemoryException) { _failures.Add(source.GetType().Name + ": " + e.Message); }
        }
        return list;
    }

    public IReadOnlyList<ShellItem> TitleItems() => Collect(c => c.TitleItems());
    public IReadOnlyList<ShellItem> StatusItems() => Collect(c => c.StatusItems());

    private List<ShellItem> Collect(Func<IShellContributor, IEnumerable<ShellItem>> pick)
    {
        var list = new List<ShellItem>();
        foreach (var c in Each<IShellContributor>())
        {
            try { list.AddRange(pick(c)); } catch (Exception e) when (e is not OutOfMemoryException) { _failures.Add(c.GetType().Name + ": " + e.Message); }
        }
        return list;
    }

    /// <summary>Runs the command whose shortcut matches the key press. Returns true when one ran.</summary>
    public bool TryRunShortcut(Key key, ModifierKeys modifiers)
    {
        foreach (var cmd in Commands())
            if (Shortcut.TryParse(cmd.Shortcut, out var s) && s.Key == key && s.Modifiers == modifiers) { cmd.Run(); return true; }
        return false;
    }
}
