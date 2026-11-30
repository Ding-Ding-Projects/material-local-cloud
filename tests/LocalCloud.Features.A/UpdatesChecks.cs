using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class UpdatesChecks
{
    private static string Sha(char c) => new string(c, 40);

    public static Task Run(Action<string, bool> check)
    {
        var feed = $"{Sha('A')} App-1.2.0-full.nupkg 1000\n{Sha('B')} App-1.3.0-full.nupkg 2000 # 50%\n{Sha('C')} App-1.3.0-delta.nupkg 100\n";
        var releases = UpdateFeed.ParseReleases(feed);
        check("updates: feed parsed with rollout and delta", releases.Count == 3 && releases[1].RolloutPercent == 50 && releases[2].IsDelta);
        check("updates: newer full package offers an update", UpdateFeed.Decide("1.2.0", "App", releases) is { UpdateAvailable: true, NewestVersion: "1.3.0" } && !UpdateFeed.Decide("1.3.0", "App", releases).UpdateAvailable && !UpdateFeed.Decide("1.2.0", "Other", releases).UpdateAvailable);
        check("updates: bad feed line is an error", Throws(() => UpdateFeed.ParseReleases("garbage")));
        check("updates: oversized feed refused", Throws(() => UpdateFeed.ParseReleases(new string('x', UpdateFeed.MaxFeedChars + 1))));
        check("updates: version cleaning", UpdateFeed.CleanRunningVersion("0.51.1+abc123") == "0.51.1");

        var json = "{\"workflow_runs\":[" +
            Run(5, "in_progress", null, "2026-11-30T10:00:00Z", "2026-11-30T10:05:00Z") + "," +
            Run(4, "completed", "success", "2026-11-29T10:00:00Z", "2026-11-29T10:10:00Z") + "," + Run(3, "completed", "success", "2026-11-28T10:00:00Z", "2026-11-28T10:12:00Z") + "," +
            Run(2, "completed", "success", "2026-11-27T10:00:00Z", "2026-11-27T10:20:00Z") + "," + Run(1, "completed", "failure", "2026-11-26T10:00:00Z", "2026-11-26T10:01:00Z") + "]}";
        var runs = UpdateComingSoon.ParseRuns(json);
        var d = UpdateComingSoon.Describe(runs, DateTimeOffset.Parse("2026-11-30T10:07:30Z"));
        check("coming soon: finds the run in progress with measured elapsed time", d is not null && d.Run.Number == 5 && d.Elapsed == TimeSpan.FromMinutes(7.5) && d.ElapsedText == "7:30" && d.Building);
        check("coming soon: estimate is the median of successful runs and is labelled by the caller", d!.EstimatedTotal == TimeSpan.FromMinutes(12) && d.EstimateText == "12:00");
        check("coming soon: failed runs are not in the estimate", d.EstimatedTotal != TimeSpan.FromMinutes(1));
        check("coming soon: nothing building returns null", UpdateComingSoon.Describe(runs.Where(r => r.Status == "completed").ToList(), DateTimeOffset.UtcNow) is null);
        check("coming soon: fewer than three successes gives no estimate", UpdateComingSoon.Describe(runs.Take(3).ToList(), DateTimeOffset.UtcNow)!.EstimateText is null);
        check("coming soon: malformed feed is an error", Throws(() => UpdateComingSoon.ParseRuns("{\"nope\":1}")) && Throws(() => UpdateComingSoon.ParseRuns("not json")));
        check("coming soon: elapsed formatting uses hours when long", UpdateComingSoon.Format(TimeSpan.FromSeconds(3725)) == "1:02:05");
        check("coming soon: feed address is built only for valid names", UpdateComingSoon.FeedUri("o/r", "release.yml")!.Host == "api.github.com" && UpdateComingSoon.FeedUri("o/r/../x", "release.yml") is null && UpdateComingSoon.FeedUri("o/r", "../x.yml") is null);
        check("coming soon: only the public API host is allowed, and only over https", UpdateComingSoon.IsAllowed(new Uri("https://api.github.com/x")) && !UpdateComingSoon.IsAllowed(new Uri("http://api.github.com/x")) && !UpdateComingSoon.IsAllowed(new Uri("https://evil.test/x")) && !UpdateComingSoon.IsAllowed(new Uri("https://api.github.com.evil.test/x")));

        var cmd = "Update.exe --token ghp_abcdefghijklmnopqrstuvwxyz0123456789 --password hunter2 https://user:pa55word@host/x password=hunter3 Authorization: Bearer abcdefgh12345678 AKIAABCDEFGHIJKLMNOP";
        var masked = UpdateComingSoon.Mask(cmd);
        check("takeover: secrets are masked in the command", !masked.Contains("ghp_abc") && !masked.Contains("hunter2") && !masked.Contains("pa55word") && !masked.Contains("hunter3") && !masked.Contains("abcdefgh12345678") && !masked.Contains("AKIAABCDEF") && masked.StartsWith("Update.exe"));
        check("takeover: nothing secret-free is changed", UpdateComingSoon.Mask("Update.exe --update C:\\Apps\\x") == "Update.exe --update C:\\Apps\\x");
        var output = string.Join("\n", Enumerable.Range(1, 40).Select(i => "line " + i)) + "\npassword=hunter4";
        var tail = UpdateComingSoon.TailForDisplay(output, 5);
        check("takeover: output tail keeps the last real lines and masks secrets", tail.Split('\n').Length == 5 && tail.Contains("line 39") && !tail.Contains("hunter4") && !tail.Contains("line 1\n"));
        var o = new InstallOutcome(false, "x", "y", 1603, TimeSpan.FromSeconds(7), cmd, output);
        check("takeover: failure outcome carries the real exit code and masked details", o.ExitCode == 1603 && !o.CommandMasked.Contains("hunter2") && o.TookText == "0:07");
        check("takeover: masking is bounded on hostile input", Time(() => UpdateComingSoon.Mask(new string('a', 200000) + "password=" + new string(' ', 100000))) < 3000);
        return Task.CompletedTask;
    }

    private static string Run(int n, string status, string? conclusion, string start, string updated) =>
        $"{{\"id\":{n},\"name\":\"release\",\"status\":\"{status}\",\"conclusion\":{(conclusion is null ? "null" : "\"" + conclusion + "\"")},\"run_started_at\":\"{start}\",\"updated_at\":\"{updated}\",\"head_sha\":\"{Sha('d')}\",\"run_number\":{n}}}";
    private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
    private static long Time(Action a) { var sw = System.Diagnostics.Stopwatch.StartNew(); a(); return sw.ElapsedMilliseconds; }
}
