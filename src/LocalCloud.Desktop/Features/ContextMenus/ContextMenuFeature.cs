using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>One line in a context menu. The shortcut is only shown; the owner binds it.</summary>
public sealed record ContextItem(string Label, Action Run, int? Icon = null, string? Shortcut = null, bool Enabled = true, bool SeparatorBefore = false);

/// <summary>Other features add menu lines for the element under the pointer. A source that throws is skipped.</summary>
public static class ContextMenuRegistry
{
    private static readonly List<Func<DependencyObject, IEnumerable<ContextItem>>> Sources = [];
    public static void Add(Func<DependencyObject, IEnumerable<ContextItem>> source) => Sources.Add(source);

    public static IReadOnlyList<ContextItem> Collect(DependencyObject target)
    {
        var list = new List<ContextItem>();
        foreach (var s in Sources)
        {
            try { list.AddRange(s(target)); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
        }
        return list;
    }

    /// <summary>The nearest ancestor of an element (or itself) that has an accessible name.</summary>
    public static FrameworkElement? NamedAncestor(DependencyObject? start)
    {
        for (var d = start; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is FrameworkElement f && AutomationProperties.GetName(f) is { Length: > 0 }) return f;
        return null;
    }

    public static T? Ancestor<T>(DependencyObject? start) where T : DependencyObject
    {
        for (var d = start; d is not null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is T t) return t;
        return null;
    }
}

/// <summary>Every element gets a context menu: text editing for inputs, copy for labels, help for named controls, plus whatever features add.</summary>
[FeatureAttach(30)]
public static class ContextMenuFeature
{
    public static bool Enabled(Settings s) => s.GetBool("ctx.on", true);

    public static void Attach(PageContext context)
    {
        var s = context.Settings;
        ContextMenuRegistry.Add(target =>
        {
            var items = new List<ContextItem>();
            if (ContextMenuRegistry.Ancestor<TextBox>(target) is { } tb)
            {
                items.Add(new(Loc.T("ctx.cut"), tb.Cut, 0xe14d, "Ctrl+X", !tb.IsReadOnly && tb.SelectionLength > 0));
                items.Add(new(Loc.T("ctx.copy"), tb.Copy, 0xe14d, "Ctrl+C", tb.SelectionLength > 0));
                items.Add(new(Loc.T("ctx.paste"), tb.Paste, null, "Ctrl+V", !tb.IsReadOnly && Clipboard.ContainsText()));
                items.Add(new(Loc.T("ctx.selectAll"), tb.SelectAll, null, "Ctrl+A"));
            }
            else if (ContextMenuRegistry.Ancestor<TextBlock>(target) is { Text.Length: > 0 } text)
                items.Add(new(Loc.T("ctx.copyText"), () => Ui.CopyToClipboard(text.Text), 0xe14d, null));
            if (ContextMenuRegistry.NamedAncestor(target) is { } named)
            {
                var name = AutomationProperties.GetName(named);
                items.Add(new(Loc.T("ctx.copyName"), () => Ui.CopyToClipboard(name), null, null, true, items.Count > 0));
                var help = AutomationProperties.GetHelpText(named) is { Length: > 0 } h ? h : named.ToolTip as string;
                if (!string.IsNullOrEmpty(help))
                    items.Add(new(Loc.T("ctx.whatIs"), () => context.Notify(name + ": " + help, "info"), 0xe88e));
            }
            return items;
        });
        ContextMenuRegistry.Add(_ => [
            new(Loc.T("ctx.palette"), () => PaletteFeature.Open(), 0xef7a, PaletteFeature.OpenShortcut, true, true),
            new(Loc.T("ctx.notifications"), () => context.Open("notifications"), 0xe7f5),
        ]);
        if (FeatureRuntime.Window is not { } window) return;
        window.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (!Enabled(s) || e.OriginalSource is not DependencyObject target) return;
            if (Show(window, target)) e.Handled = true;
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (!Enabled(s) || !(e.Key == Key.Apps || e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) return;
            if (Keyboard.FocusedElement is DependencyObject target && Show(window, target)) e.Handled = true;
        };
    }

    public static bool Show(FrameworkElement anchor, DependencyObject target)
    {
        var items = ContextMenuRegistry.Collect(target);
        if (items.Count == 0) return false;
        var menu = new MenuPanel();
        foreach (var item in items)
        {
            if (item.SeparatorBefore) menu.Separator();
            menu.Item(item.Label, item.Icon, item.Run, item.Enabled, item.Shortcut);
        }
        Popups.Show(anchor, menu, 280, PlacementMode.MousePoint);
        return true;
    }
}
