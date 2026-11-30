using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// Checks of the personal wording file beyond the seam scan: a synthetic file that rewrites every English word the app has,
/// the drop route, the celebration and sound that follow it, the refusal of a bad file, school mode, and persistence.
/// </summary>
internal static class WordingProbe
{
    /// <summary>
    /// A synthetic wording file that maps every English word of every registered string (three letters or more) to its own
    /// made-up word. Any visible, non-literal English that still holds one of them skipped the seam.
    /// </summary>
    public static byte[] Auto(string folder)
    {
        var language = Loc.Language; var funny = Loc.FunnyLevel; var emoji = Loc.Emoji;
        Wording.Clear(null);
        Loc.Configure(Language.English, 0, true);
        var words = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Loc.Keys)
            foreach (Match m in Regex.Matches(Loc.T(key), @"\p{L}{3,}")) words.Add(m.Value);
        Loc.Configure(language, funny, emoji);
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        foreach (var w in words.Take(Wording.MaxEntries)) entries[w] = "Zq" + (i++).ToString("x");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 1, entries });
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "wording-synthetic.json"), bytes);
        return bytes;
    }

    public static void Behaviours(MainWindow window, Settings settings, string folder, List<Finding> findings, List<object> checks)
    {
        var good = Path.Combine(folder, "wording-good.json");
        File.WriteAllText(good, "{\"schemaVersion\":1,\"entries\":{\"bucket\":\"crate\",\"queue\":\"line\",\"Home\":\"Base\"}}");
        var bad = Path.Combine(folder, "wording-bad.json");
        File.WriteAllText(bad, "{\"schemaVersion\":9,\"entries\":{\"a\":\"b\"}}");
        Wording.Clear(settings.Folder); settings.Remove("wording.loaded"); settings.Set("school", false); settings.Set("sounds", true);
        window.ApplySettings(); LayoutProbe.Settle();

        // A valid file dropped on the window: applied everywhere, one success sound, one celebration.
        var celebrations = MainWindow.Celebrations; var sounds = Sounds.Log.Count;
        window.ProbeDropFile(good); LayoutProbe.Settle();
        if (!Wording.Loaded || Wording.Count != 3) findings.Add(new("wording-drop-not-applied", "drop", $"loaded {Wording.Loaded}, entries {Wording.Count}"));
        if (Sounds.Log.Count != sounds + 1 || Sounds.Log[^1] != "success") findings.Add(new("wording-drop-sound", "drop", "expected exactly one success sound, got " + string.Join(",", Sounds.Log.Skip(sounds))));
        if (MainWindow.Celebrations != celebrations + 1) findings.Add(new("wording-drop-celebration", "drop", $"{MainWindow.Celebrations - celebrations} celebrations for one valid drop"));
        if (Loc.T("home.title") != "Base") findings.Add(new("wording-not-in-chrome", "drop", "the Home title reads '" + Loc.T("home.title") + "'"));
        var tabs = window.Workspace.OpenIds.Count > 0 && window.Pages.Any(p => Loc.T(p.Meta.TitleKey) == "Base");
        if (!tabs) findings.Add(new("wording-not-in-titles", "drop", "no page title carries the new word"));

        // Three pages with the new wording applied, drawn and measured like any other state.
        var shots = Path.Combine(folder, "shots"); Directory.CreateDirectory(shots);
        foreach (var id in new[] { "home", "s3", "settings" })
        {
            if (window.Pages.All(p => p.Meta.Id != id)) continue;
            window.Width = 1440; window.Height = 960; window.OpenPage(id); LayoutProbe.Settle();
            LayoutProbe.Analyse(window, $"wording-applied/{id}", findings);
            LayoutProbe.Save(window, Path.Combine(shots, $"wording-applied-{id}.png"));
        }

        // Persistence across a restart: forget everything in memory, then restore from the profile as a new run does.
        var count = Wording.Count;
        Wording.ForgetInMemory();
        var forgot = !Wording.Loaded;
        var restored = Wording.Restore(settings.Folder) && Wording.Loaded && Wording.Count == count && Loc.T("home.title") == "Base";
        if (!forgot || !restored) findings.Add(new("wording-not-persisted", "restart", $"forgot {forgot}, restored {restored}"));

        // A refused file changes nothing, plays the invalid sound once and starts no celebration.
        celebrations = MainWindow.Celebrations; sounds = Sounds.Log.Count;
        window.ProbeDropFile(bad); LayoutProbe.Settle();
        if (Wording.Count != 3 || Loc.T("home.title") != "Base") findings.Add(new("wording-refused-changed", "refusal", "the previous wording was lost"));
        if (Sounds.Log.Count != sounds + 1 || Sounds.Log[^1] != "invalid") findings.Add(new("wording-refused-sound", "refusal", "expected exactly one invalid sound, got " + string.Join(",", Sounds.Log.Skip(sounds))));
        if (MainWindow.Celebrations != celebrations) findings.Add(new("wording-refused-celebration", "refusal", "a refused file started a celebration"));

        // School mode pauses the wording and the celebration.
        settings.Set("school", true); window.ApplySettings(); LayoutProbe.Settle();
        if (Loc.T("home.title") == "Base") findings.Add(new("wording-school-ignored", "school", "school mode did not pause the wording"));
        celebrations = MainWindow.Celebrations;
        window.ProbeDropFile(good); LayoutProbe.Settle();
        if (MainWindow.Celebrations != celebrations) findings.Add(new("wording-school-celebration", "school", "school mode still celebrated"));
        settings.Set("school", false); window.ApplySettings();

        // Clearing restores the original wording and removes the saved copy.
        window.ProbeClearWording(); LayoutProbe.Settle();
        var sealedGone = !File.Exists(Path.Combine(settings.Folder, "wording.bin"));
        if (Wording.Loaded || Loc.T("home.title") != "Home" || !sealedGone) findings.Add(new("wording-clear-incomplete", "clear", $"loaded {Wording.Loaded}, title '{Loc.T("home.title")}', saved copy gone {sealedGone}"));
        checks.Add(new { name = "wording-behaviour", entries = count, persisted = restored, sealedGone });
    }
}
