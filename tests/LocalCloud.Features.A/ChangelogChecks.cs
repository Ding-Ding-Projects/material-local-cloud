using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class ChangelogChecks
{
    private static string Sha(char c) => new(c, 40);

    public static Task Run(Action<string, bool> check)
    {
        var log = string.Join("\n",
            Sha('a') + "\t2026-11-30\t\tAdd the thing",
            Sha('b') + "\t2026-11-29\ttag: v0.2.0, origin/main\tFix the other thing",
            "garbage line",
            Sha('c') + "\t2026-11-20\t\tDocument it",
            Sha('d') + "\t2026-11-01\ttag: v0.1.0\tInitial commit");
        var (data, skipped) = ChangelogGit.FromLog(log, "o/r");
        check("changelog: groups by the tag that first contains a commit", data.Groups.Select(g => g.Version).SequenceEqual(["Unreleased", "v0.2.0", "v0.1.0"]) && data.Groups[1].Entries.Count == 2);
        check("changelog: malformed lines skipped and counted", skipped == 1 && data.EntryCount == 4);
        check("changelog: first group is marked unreleased", data.Groups[0].Unreleased && !data.Groups[1].Unreleased);
        check("changelog: category from the verb", data.Groups[0].Entries[0].Category == "Added" && data.Groups[1].Entries[0].Category == "Fixed");
        var parsed = ChangelogModel.Parse(ChangelogGit.ToJson(data));
        check("changelog: JSON written by the builder is read by the model", parsed.EntryCount == 4 && parsed.Repository == "o/r");
        check("changelog: filter by search and date compose", ChangelogModel.Filter(parsed, s => s.Contains("thing"), DateOnly.Parse("2026-11-29"), null).Sum(g => g.Entries.Count) == 2);
        var md = ChangelogModel.ToMarkdown(parsed, parsed.Groups, "", "");
        check("changelog: markdown keeps full SHAs and groups", md.Contains(Sha('a')) && md.Contains("## v0.2.0") && md.Contains("### Added"));
        check("changelog: repository from remote url", ChangelogGit.RepositoryFromRemote("git@github.com:Ding-Ding-Projects/material-local-cloud.git") == "Ding-Ding-Projects/material-local-cloud" && ChangelogGit.RepositoryFromRemote("https://github.com/a/b") == "a/b" && ChangelogGit.RepositoryFromRemote("https://example.com/x") is null);
        check("changelog: invalid range refused", ChangelogModel.ValidateRange("2026-12-01", "2026-11-01", out _, out _).Length > 0);
        check("changelog: tag-less history is one unreleased group", ChangelogGit.FromLog(Sha('e') + "\t2026-01-01\t\tAdd x", "o/r").Data.Groups is [{ Unreleased: true }]);
        check("changelog: entry cap bounds a huge history", ChangelogGit.FromLog(string.Join("\n", Enumerable.Range(0, 50).Select(_ => Sha('f') + "\t2026-01-01\t\tAdd x")), "o/r", 10).Data.EntryCount == 10);
        var here = ChangelogGit.FindCheckout(AppContext.BaseDirectory);
        var real = here is null ? null : ChangelogGit.FromCheckout(here);
        check("changelog: reads this checkout's real history", real is not null && real.EntryCount > 0 && real.Repository.Contains('/'));
        return Task.CompletedTask;
    }
}
