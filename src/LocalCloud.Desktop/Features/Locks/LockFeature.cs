using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// Toy locks. A lock is a self-imposed speed bump, never security. A locked element is really disabled, and a click on it opens its
/// own anchored unlock prompt instead. Pages and tabs are locked by their page id, anything else by its accessible name.
/// </summary>
[FeatureAttach(80)]
public static class LockFeature
{
    private static readonly ConditionalWeakTable<FrameworkElement, object> Disabled = new();
    private static readonly IReadOnlyList<PageInfo> Pages = PageRegistry.Discover();
    private static int _applied;
    private static PageContext? _ctx;
    public static LockStore Store { get; private set; } = new(null, null);
    public static UnlockPromptGate Gate { get; } = new();
    public static event Action? Changed;

    public static void Attach(PageContext context)
    {
        _ctx = context;
        var test = Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots");
        FeaturePaths.Override ??= test ? context.Settings.Folder : null;
        Store = new LockStore(test ? Path.Combine(context.Settings.Folder, "locks.json") : LockStore.DefaultPath, DpapiProtector.IsAvailable ? new DpapiProtector() : null);
        // Locked on launch: grants that last "until the app closes" or "this action only" do not survive a restart.
        foreach (var r in Store.Records.ToList()) if (r.Duration is UnlockDuration.UntilRestart or UnlockDuration.Once) Store.EndGrant(r.Id);
        Store.Changed += () => { Application.Current?.Dispatcher.BeginInvoke(Enforce); Changed?.Invoke(); };
        PaletteRegistry.Add("cmd.lock.unlock", "lock.cmd.unlock", "palette.group.command", 0xe898, () => LockDialogs.ShowPicker(context), "Ctrl+Shift+U");
        PaletteRegistry.AddSetting(context, "locks", "lock.page", "locks");
        ContextMenuRegistry.Add(target =>
        {
            if (ContextMenuRegistry.NamedAncestor(target) is not { } el) return [];
            var (id, label) = Describe(el);
            if (id is null) return [];
            var items = new List<ContextItem>();
            if (Store.HasPolicy(id))
            {
                if (IsLocked(id)) items.Add(new(Loc.T("lock.unlock", label), () => LockDialogs.ShowUnlock(context, id, label, el), 0xe898, null, true, true));
                else items.Add(new(Loc.T("lock.lockAgain"), () => LockAgain(id), 0xe899, null, true, true));
            }
            else items.Add(new(Loc.T("lock.thisElement"), () => LockDialogs.ShowWizard(context, id, label, el), 0xe899, "Ctrl+Shift+L", true, true));
            return items;
        });
        FeatureRuntime.OnKey(e =>
        {
            if (e.Key != Key.L || Keyboard.Modifiers != (ModifierKeys.Control | ModifierKeys.Shift)) return false;
            if (Keyboard.FocusedElement is not DependencyObject focus || ContextMenuRegistry.NamedAncestor(focus) is not { } el) return false;
            var (id, label) = Describe(el);
            if (id is null) return false;
            if (Store.HasPolicy(id)) LockDialogs.ShowUnlock(context, id, label, el); else LockDialogs.ShowWizard(context, id, label, el);
            return true;
        });
        if (FeatureRuntime.Window is { } window)
        {
            window.PreviewMouseLeftButtonDown += (_, e) =>
            {
                if (e.OriginalSource is not DependencyObject d) return;
                // A grant for "this action only" ends right after the action it was given for.
                var named = ContextMenuRegistry.NamedAncestor(d);
                if (named is not null && Describe(named).Id is { } once && Store.GrantIsActive(once) && Store.DurationOf(once) == UnlockDuration.Once)
                    Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => LockAgain(once));
                if (Blocked(d) is not { } hit) return;
                e.Handled = true;
                LockDialogs.ShowUnlock(context, hit.Id, hit.Label, hit.Element, () => { if (hit.Page is { } p) context.Open(p); });
            };
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            timer.Tick += (_, _) => Tick();
            timer.Start();
            window.LayoutUpdated += (_, _) => { if (Store.Records.Count > 0) Enforce(); };
        }
    }

    // ---- identity ---------------------------------------------------------------------------------------------------------

    /// <summary>The lock id and readable label for an element: a page title means that page's tab, anything else is its accessible name.</summary>
    public static (string? Id, string Label) Describe(FrameworkElement el)
    {
        var name = AutomationProperties.GetName(el);
        if (string.IsNullOrWhiteSpace(name)) return (null, "");
        var page = Pages.FirstOrDefault(p => Loc.T(p.Meta.TitleKey) == name);
        return page is not null ? (ElementLocks.IdFor("tab:" + page.Meta.Id), name) : (ElementLocks.IdFor("element:" + name), name);
    }

    public static string TabId(string pageId) => ElementLocks.IdFor("tab:" + pageId);

    public static bool IsLocked(string id) => Store.PolicyOf(id) != LockPolicy.None && !Store.GrantIsActive(id);

    private sealed record Hit(string Id, string Label, FrameworkElement Element, string? Page);

    private static Hit? Blocked(DependencyObject d)
    {
        if (Store.Records.Count == 0) return null;
        for (var cur = d; cur is not null; cur = cur is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
        {
            if (cur is not FrameworkElement f) continue;
            var (id, label) = Describe(f);
            if (id is null || !IsLocked(id)) continue;
            var page = Pages.FirstOrDefault(p => TabId(p.Meta.Id) == id)?.Meta.Id;
            if (Gate.Click(id, true) == DisabledClickDecision.OpenPrompt) return new Hit(id, label, f, page);
            return new Hit(id, label, f, page) { };
        }
        return null;
    }

    // ---- enforcement ------------------------------------------------------------------------------------------------------

    /// <summary>Disables every element whose lock is closed and restores the ones that are open. Safe to run often.</summary>
    public static void Enforce()
    {
        if (Store.Records.Count == 0 && _applied <= 0) return;
        if (FeatureRuntime.Window?.Content is not DependencyObject root) return;
        void Walk(DependencyObject node)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
            {
                var child = VisualTreeHelper.GetChild(node, i);
                if (child is FrameworkElement f && f != FeatureRuntime.Layer)
                {
                    var name = AutomationProperties.GetName(f);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        var (id, _) = Describe(f);
                        var locked = id is not null && IsLocked(id);
                        var has = Disabled.TryGetValue(f, out _);
                        if (locked && !has && f is Control or Panel or Border && f.IsEnabled) { Disabled.Add(f, new object()); _applied++; f.IsEnabled = false; f.Opacity = 0.55; f.ToolTip = Loc.T("lock.locked") + ": " + name; }
                        else if (!locked && has) { Disabled.Remove(f); _applied--; f.IsEnabled = true; f.Opacity = 1; f.ToolTip = null; }
                    }
                }
                Walk(child);
            }
        }
        Walk(root);
    }

    public static void Tick()
    {
        var now = Store.Now.ToUnixTimeSeconds();
        foreach (var r in Store.Records.ToList()) if (r.GrantActive && r.GrantUntilUnix > 0 && r.GrantUntilUnix <= now) Store.EndGrant(r.Id);
    }

    public static void ShowUnlockAgain(PageContext ctx, string id, string label, FrameworkElement anchor) => LockDialogs.ShowUnlock(ctx, id, label, anchor);

    public static void LockAgain(string id) { Store.EndGrant(id); Enforce(); Changed?.Invoke(); }

    /// <summary>Runs an action once the lock for this id is open, asking for it first when it is closed.</summary>
    public static void Guard(PageContext ctx, string id, string label, FrameworkElement anchor, Action action)
    {
        if (!IsLocked(id)) { action(); return; }
        LockDialogs.ShowUnlock(ctx, id, label, anchor, action);
    }
}
