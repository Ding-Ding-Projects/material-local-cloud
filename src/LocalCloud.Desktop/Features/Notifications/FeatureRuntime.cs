using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>Marks a static class that has <c>static void Attach(PageContext)</c>. The runtime calls it once, the first time any feature page is built.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class FeatureAttachAttribute(int order = 100) : Attribute
{
    public int Order { get; } = order;
}

/// <summary>
/// Joins the account-level features to the window without touching the shell: it finds the window root, adds one transparent
/// layer for toasts, routes window key presses to registered handlers and calls every <see cref="FeatureAttachAttribute"/> class once.
/// </summary>
public static class FeatureRuntime
{
    private static bool _attached;
    private static readonly List<Func<KeyEventArgs, bool>> KeyHandlers = [];
    public static PageContext? Context { get; private set; }
    public static Window? Window { get; private set; }
    public static Grid? Layer { get; private set; }
    public static Settings? Settings => Context?.Settings;

    /// <summary>Test seam: attach to a bare settings store with no window.</summary>
    public static void AttachHeadless(Settings settings)
    {
        Context = new PageContext(settings, null!, _ => { }, (_, _) => { }, _ => { });
        RunAttach();
    }

    public static void Attach(PageContext context)
    {
        if (_attached) return;
        _attached = true;
        Context = context;
        Window = Application.Current?.MainWindow;
        if (Window?.Content is Grid root)
        {
            Layer = new Grid { IsHitTestVisible = true };
            Panel.SetZIndex(Layer, 55);
            Grid.SetRowSpan(Layer, 8); Grid.SetColumnSpan(Layer, 8);
            root.Children.Add(Layer);
        }
        if (Window is not null) Window.PreviewKeyDown += (_, e) => { foreach (var h in KeyHandlers.ToArray()) if (h(e)) { e.Handled = true; return; } };
        RunAttach();
    }

    private static void RunAttach()
    {
        var types = typeof(FeatureRuntime).Assembly.GetTypes()
            .Select(t => (Type: t, Meta: t.GetCustomAttribute<FeatureAttachAttribute>()))
            .Where(x => x.Meta is not null).OrderBy(x => x.Meta!.Order);
        foreach (var (type, _) in types)
        {
            try { type.GetMethod("Attach", BindingFlags.Public | BindingFlags.Static, [typeof(PageContext)])?.Invoke(null, [Context]); }
            catch (TargetInvocationException) { /* one feature failing to attach never stops the others */ }
        }
    }

    public static void OnKey(Func<KeyEventArgs, bool> handler) => KeyHandlers.Add(handler);

    /// <summary>Adds a child to the overlay layer (toasts); a no-op without a window.</summary>
    public static void AddToLayer(FrameworkElement element) { Layer?.Children.Add(element); }

    public static void Notify(string message, string kind = "info") => Context?.Notify(message, kind);
}
