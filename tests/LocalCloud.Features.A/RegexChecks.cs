using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class RegexChecks
{
    public static Task Run(Action<string, bool> check)
    {
        var f = new RegexBuilderFlags();
        var ev = RegexBuilderEngine.Evaluate(@"(?<n>\d+)-(\d+)", f, "10-20 and 3-4");
        check("regex: two matches with groups", ev.Valid && ev.Matches.Count == 2 && ev.Matches[0].Groups.Any(g => g.Name == "n" && g.Value == "10"));
        check("regex: invalid pattern reported, not thrown", !RegexBuilderEngine.Evaluate("(", f, "x").Valid);
        var rep = RegexBuilderEngine.Replace(@"(\w+)@(\w+)", f, "a@b c@d", "$2:$1");
        check("regex: replace uses groups", rep.Valid && rep.Output == "b:a d:c" && rep.Replacements == 2);
        var q = new RegexSearchQuery("^ab", true, f);
        check("regex: search query regex mode", q.Matches("abc") && !q.Matches("cab") && new RegexSearchQuery("zz[", true, f) is { IsValid: false } bad && !bad.Matches("anything"));
        check("regex: plain text mode is literal", new RegexSearchQuery("a.b", false, f).Matches("xa.by") && !new RegexSearchQuery("a.b", false, f).Matches("axb"));
        // independent owners
        RegexOwners.SetPattern("search-a", "alpha"); RegexOwners.SetPattern("search-b", "beta");
        RegexOwners.State("search-a").Flags = new RegexBuilderFlags { Multiline = true };
        check("regex: owners keep separate patterns", RegexOwners.Pattern("search-a") == "alpha" && RegexOwners.Pattern("search-b") == "beta");
        check("regex: owners keep separate flags", RegexOwners.State("search-a").Flags.Multiline && !RegexOwners.State("search-b").Flags.Multiline);
        // bounded execution: catastrophic pattern must stop quickly
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var evil = RegexBuilderEngine.Evaluate(@"(a+)+$", new RegexBuilderFlags { }, new string('a', 40) + "!");
        check("regex: catastrophic pattern is bounded", sw.ElapsedMilliseconds < 6000 && evil.Valid);
        check("regex: convert to JavaScript", RegexConverter.Convert("JavaScript", @"\d+", f).Text.Contains(@"\d+"));
        check("regex: explain produces nodes", RegexExplainer.Explain(@"^\d{2,3}$", f).Count > 0);
        check("regex: flavour comparison text", RegexFlavors.ToText(@"(?<n>a)", f).Length > 0);
        var suite = RegexBuilderOperations.RunSuite(@"^\d+$", f, "+ 123\n- abc");
        check("regex: test suite passes", suite.Valid && suite.Passed == 2);
        var dir = Path.Combine(Path.GetTempPath(), "mlc-rx-" + Guid.NewGuid().ToString("N"));
        UserSettings.Redirect(dir);
        var saved = RegexPatternStore.Add([], new RegexSavedPattern("p", "a+", f, DateTimeOffset.Now));
        RegexPatternStore.Save(RegexPatternStore.DefaultPath, saved);
        check("regex: saved pattern persists", RegexPatternStore.Load(RegexPatternStore.DefaultPath).Any(p => p.Name == "p" && p.Pattern == "a+"));
        UserSettings.Redirect(null); try { Directory.Delete(dir, true); } catch { }
        return Task.CompletedTask;
    }
}
