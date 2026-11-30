using System.Windows.Input;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>One thing the palette can run: a page, a setting, a command or a resource to jump to.</summary>
public sealed record PaletteEntry(string Id, string Title, string Group, int Icon, string? Detail, Action Run, string? DefaultShortcut = null);

/// <summary>Keyboard shortcut text such as "Ctrl+Shift+P". Parsed and compared as data, so conflicts can be found.</summary>
public static class Gesture
{
    public static bool TryParse(string text, out ModifierKeys modifiers, out Key key)
    {
        modifiers = ModifierKeys.None; key = Key.None;
        var parts = text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                default: return false;
            }
        }
        if (!Enum.TryParse(parts[^1], true, out key) || key == Key.None || key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt) return false;
        // A bare letter would steal typing, so a modifier is required unless it is a function key.
        return modifiers != ModifierKeys.None || key is >= Key.F1 and <= Key.F12;
    }

    public static string Normalize(string text) => TryParse(text, out var m, out var k) ? Format(m, k) : text;

    public static string Format(ModifierKeys m, Key k) =>
        string.Join('+', new[] { m.HasFlag(ModifierKeys.Control) ? "Ctrl" : null, m.HasFlag(ModifierKeys.Shift) ? "Shift" : null, m.HasFlag(ModifierKeys.Alt) ? "Alt" : null, k.ToString() }.Where(x => x is not null));
}

/// <summary>Fuzzy scoring: every query letter must appear in order. Higher is better; -1 means no match.</summary>
public static class Fuzzy
{
    public static int Score(string query, string text)
    {
        if (query.Length == 0) return 0;
        var q = query.ToLowerInvariant(); var t = text.ToLowerInvariant();
        var score = 0; var ti = 0; var prev = -2;
        foreach (var ch in q)
        {
            if (char.IsWhiteSpace(ch)) { prev = -2; continue; }
            var found = t.IndexOf(ch, ti);
            if (found < 0) return -1;
            score += 10;
            if (found == prev + 1) score += 15;
            if (found == 0 || !char.IsLetterOrDigit(t[found - 1])) score += 12;
            score -= Math.Min(found - ti, 6);
            prev = found; ti = found + 1;
        }
        if (t.Contains(q)) score += 40;
        if (t.StartsWith(q)) score += 30;
        return score;
    }
}

/// <summary>
/// What the palette lists. Other features register commands and settings; pages and services are read from the shell's own
/// registries, so nothing has to be listed twice.
/// </summary>
public static class PaletteRegistry
{
    private static readonly List<(string Id, Func<PaletteEntry> Make)> Commands = [];
    private static readonly List<Func<IEnumerable<PaletteEntry>>> Providers = [];

    /// <summary>Registers a command whose texts are resolved from keys each time the palette opens, so a language change applies.</summary>
    public static void Add(string id, string titleKey, string groupKey, int icon, Action run, string? shortcut = null, string? detailKey = null)
    {
        Commands.RemoveAll(c => c.Id == id);
        Commands.Add((id, () => new PaletteEntry(id, Loc.T(titleKey), Loc.T(groupKey), icon, detailKey is null ? null : Loc.T(detailKey), run, shortcut)));
    }

    /// <summary>A setting listed in the palette; choosing it opens the page that holds it.</summary>
    public static void AddSetting(PageContext ctx, string key, string titleKey, string pageId) =>
        Add("setting." + key, titleKey, "palette.group.setting", 0xe8b8, () => ctx.Open(pageId));
    /// <summary>A provider returns entries at open time, for example the resources of a running service.</summary>
    public static void AddProvider(Func<IEnumerable<PaletteEntry>> provider) => Providers.Add(provider);

    public static string ShortcutOf(PaletteEntry e, Settings s) => s.GetString("palette.key." + e.Id, e.DefaultShortcut ?? "");

    public static IReadOnlyList<PaletteEntry> All(PageContext ctx)
    {
        var list = new List<PaletteEntry>();
        foreach (var info in PageRegistry.Discover())
        {
            var id = info.Meta.Id; var title = Loc.T(info.Meta.TitleKey); var lockId = LockFeature.TabId(id);
            var locked = LockFeature.IsLocked(lockId);
            list.Add(new("page." + id, Loc.T("palette.go", title) + (locked ? " (" + Loc.T("lock.locked") + ")" : ""), Loc.T("palette.group.page"), info.Meta.Icon, null,
                () => LockFeature.Guard(ctx, lockId, title, FeatureRuntime.Window!, () => ctx.Open(id))));
        }
        foreach (var svc in Shell.ServiceCatalogue.All)
        {
            var id = svc.Id; var lockId = LockFeature.TabId(id);
            list.Add(new("svc." + id, svc.Name + (LockFeature.IsLocked(lockId) ? " (" + Loc.T("lock.locked") + ")" : ""), Loc.T("palette.group.resource"), svc.Icon, Loc.T("palette.teleport"),
                () => LockFeature.Guard(ctx, lockId, svc.Name, FeatureRuntime.Window!, () => ctx.Open(id))));
        }
        list.AddRange(Commands.Select(c => c.Make()));
        foreach (var p in Providers) { try { list.AddRange(p()); } catch (Exception e) when (e is InvalidOperationException or IOException) { } }
        if (SchoolModeFeature.Active) list.RemoveAll(e => e.Id is "cmd.language" or "setting.language" or "setting.dimsum");
        return list;
    }

    /// <summary>Ranks entries for a query: fuzzy score, with recently used ones first when the query is empty.</summary>
    public static IReadOnlyList<PaletteEntry> Rank(IEnumerable<PaletteEntry> all, string query, IReadOnlyList<string> recents, int limit = 14)
    {
        if (query.Trim().Length == 0)
            return all.OrderBy(e => { var i = recents.ToList().IndexOf(e.Id); return i < 0 ? 999 : i; }).ThenBy(e => e.Group).ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase).Take(limit).ToList();
        return all.Select(e => (E: e, S: Math.Max(Fuzzy.Score(query, e.Title), Fuzzy.Score(query, e.Title + " " + e.Group + " " + e.Detail) - 20)))
            .Where(x => x.S >= 0).OrderByDescending(x => x.S + (recents.ToList().IndexOf(x.E.Id) is var r and >= 0 ? Math.Max(0, 10 - r) : 0)).ThenBy(x => x.E.Title).Take(limit).Select(x => x.E).ToList();
    }

    /// <summary>Two entries bound to the same shortcut, for the conflict message.</summary>
    public static string? Conflict(IEnumerable<PaletteEntry> all, Settings s, string id, string shortcut)
    {
        if (shortcut.Length == 0) return null;
        foreach (var e in all)
            if (e.Id != id && Gesture.Normalize(ShortcutOf(e, s)) == Gesture.Normalize(shortcut)) return e.Title;
        return null;
    }
}
