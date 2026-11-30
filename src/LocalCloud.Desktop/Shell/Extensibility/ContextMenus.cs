using System.Windows;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>Lets a page offer feature entries in a right-click menu with one line.</summary>
public static class ContextMenus
{
    /// <summary>Shows the entries features contribute for the surface. Returns false when no feature contributed any.</summary>
    public static bool Show(FrameworkElement anchor, string surface, object? target)
    {
        var items = FeatureHost.Current?.ContextItems(surface, target);
        if (items is null || items.Count == 0) return false;
        var menu = new MenuPanel();
        foreach (var item in items) menu.Item(item.Label, item.Icon, item.Run, item.Enabled);
        Popups.Show(anchor, menu, 260, PlacementMode.MousePoint);
        return true;
    }

    /// <summary>Opens the menu on right-click of the element. <paramref name="target"/> is read when the menu opens.</summary>
    public static void Attach(FrameworkElement element, string surface, Func<object?>? target = null) =>
        element.MouseRightButtonUp += (_, e) => { if (Show(element, surface, target?.Invoke())) e.Handled = true; };
}
