using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class PaletteChecks
{
    public static void Run(Checker c)
    {
        c.Check("fuzzy: subsequence matches in order", Fuzzy.Score("ntf", "Notification centre") > 0);
        c.Check("fuzzy: wrong order does not match", Fuzzy.Score("cnf", "Notification") < 0);
        c.Check("fuzzy: prefix beats scattered", Fuzzy.Score("not", "Notification centre") > Fuzzy.Score("not", "Open the console tab"));
        c.Check("fuzzy: empty query matches", Fuzzy.Score("", "anything") == 0);

        c.Check("gesture: Ctrl+Shift+P parses", Gesture.TryParse("Ctrl+Shift+P", out var m, out var k) && m == (ModifierKeys.Control | ModifierKeys.Shift) && k == Key.P);
        c.Check("gesture: bare letter refused", !Gesture.TryParse("P", out _, out _));
        c.Check("gesture: function key alone allowed", Gesture.TryParse("F5", out _, out _));
        c.Check("gesture: unknown modifier refused", !Gesture.TryParse("Hyper+P", out _, out _));
        c.Check("gesture: normalised spelling", Gesture.Normalize("control+shift+p") == "Ctrl+Shift+P");

        var s = new Settings(Path.Combine(c.Scratch, "p"));
        var ran = 0;
        var a = new PaletteEntry("a", "Open notifications", "Page", 0, null, () => ran++, "Ctrl+Alt+N");
        var b = new PaletteEntry("b", "Toggle theme", "Command", 0, null, () => ran++);
        var all = new[] { a, b };
        c.Check("rank: query picks the right entry", PaletteRegistry.Rank(all, "theme", []).First().Id == "b");
        c.Check("rank: no match returns nothing", PaletteRegistry.Rank(all, "zzzz", []).Count == 0);
        c.Check("rank: empty query puts recents first", PaletteRegistry.Rank(all, "", ["b"]).First().Id == "b");
        c.Check("shortcut: default is used until overridden", PaletteRegistry.ShortcutOf(a, s) == "Ctrl+Alt+N");
        s.Set("palette.key.a", "Ctrl+Shift+K");
        c.Check("shortcut: override wins", PaletteRegistry.ShortcutOf(a, s) == "Ctrl+Shift+K");
        c.Check("conflict found", PaletteRegistry.Conflict(all, s, "b", "ctrl+shift+k") == "Open notifications");
        c.Check("no conflict with itself", PaletteRegistry.Conflict(all, s, "a", "Ctrl+Shift+K") is null);
        c.Check("empty shortcut never conflicts", PaletteRegistry.Conflict(all, s, "b", "") is null);

        PaletteRegistry.Add("check.cmd", "palette.open", "palette.group.command", 0, () => ran++, "Ctrl+Alt+Q");
        Loc.Register(new Dictionary<string, Str> { ["palette.open"] = new("Open", "開"), ["palette.group.command"] = new("Command", "指令") });
        c.Check("registered command is listed by key text", PaletteRegistry.All(new Pages.PageContext(s, null!, _ => { }, (_, _) => { }, _ => { })).Any(e => e.Id == "check.cmd" && e.Title == "Open"));

        ContextMenuRegistry.Add(_ => [new ContextItem("one", () => { })]);
        ContextMenuRegistry.Add(_ => throw new InvalidOperationException("broken source"));
        ContextMenuRegistry.Add(_ => [new ContextItem("two", () => { })]);
        var items = ContextMenuRegistry.Collect(new TextBlock());
        c.Check("context menu: a throwing source is skipped, others kept in order", items.Count == 2 && items[0].Label == "one" && items[1].Label == "two");
        var tb = new TextBlock(); var outer = new Border { Child = tb };
        System.Windows.Automation.AutomationProperties.SetName(outer, "Named");
        c.Check("context menu: nearest named ancestor", ContextMenuRegistry.NamedAncestor(tb) == outer);
    }
}
