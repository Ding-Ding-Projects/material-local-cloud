using System.Diagnostics;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

/// <summary>Builds a changelog from git history: commits newest first, grouped under the tag that first contains them.</summary>
public static class ChangelogGit
{
    public const string LogFormat = "%H%x09%as%x09%D%x09%s";
    private static readonly Regex TagRef = new(@"tag: ([^,]+)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Parses the output of <c>git log --format=%H%x09%as%x09%D%x09%s</c>. Malformed lines are skipped and counted.</summary>
    public static (ChangelogData Data, int Skipped) FromLog(string log, string repository, int maxEntries = 5000)
    {
        var groups = new List<(string Version, string Date, bool Unreleased, List<ChangelogEntry> Entries)>();
        var skipped = 0; var count = 0;
        foreach (var raw in log.Split('\n'))
        {
            var line = raw.TrimEnd('\r'); if (line.Length == 0) continue;
            var p = line.Split('\t', 4);
            if (p.Length < 4 || !Regex.IsMatch(p[0], "^[0-9a-f]{40}$") || !Regex.IsMatch(p[1], @"^\d{4}-\d{2}-\d{2}$")) { skipped++; continue; }
            if (++count > maxEntries) break;
            var tag = TagRef.Match(p[2]);
            if (tag.Success) groups.Add((tag.Groups[1].Value.Trim(), p[1], false, []));
            else if (groups.Count == 0) groups.Add(("Unreleased", "", true, []));
            groups[^1].Entries.Add(new ChangelogEntry(p[0], p[1], p[3], ChangelogModel.Categorize(p[3])));
        }
        var result = groups.Select(g => new ChangelogGroup(g.Version, g.Date, g.Unreleased, g.Entries)).ToList();
        return (new ChangelogData(repository, "Generated from the git history of this checkout. Entries are original commit subjects.", result), skipped);
    }

    public static string? RepositoryFromRemote(string? url)
    {
        if (url is null) return null;
        var m = Regex.Match(url.Trim(), @"github\.com[:/](?<o>[A-Za-z0-9_.-]+)/(?<r>[A-Za-z0-9_.-]+?)(?:\.git)?$", RegexOptions.CultureInvariant);
        return m.Success ? m.Groups["o"].Value + "/" + m.Groups["r"].Value : null;
    }

    private static string? Git(string folder, string arguments, int timeoutMs = 15000)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("git", arguments) { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = System.Text.Encoding.UTF8 });
            if (p is null) return null;
            var outTask = p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
            return p.ExitCode == 0 ? outTask.Result : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    /// <summary>Reads the history of the checkout that contains <paramref name="folder"/>; null when git or the checkout is unavailable.</summary>
    public static ChangelogData? FromCheckout(string folder)
    {
        var log = Git(folder, "log --format=" + LogFormat + " -n 5000");
        if (log is null) return null;
        var repo = RepositoryFromRemote(Git(folder, "remote get-url origin")) ?? "local/checkout";
        return FromLog(log, repo).Data;
    }

    /// <summary>The first folder from the app location upward that is a git checkout.</summary>
    public static string? FindCheckout(string start)
    {
        for (var dir = new System.IO.DirectoryInfo(start); dir is not null; dir = dir.Parent)
            if (System.IO.Directory.Exists(System.IO.Path.Combine(dir.FullName, ".git")) || System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, ".git"))) return dir.FullName;
        return null;
    }

    /// <summary>Serialises to the schema <see cref="ChangelogModel.Parse"/> reads, so a build step can bundle it.</summary>
    public static string ToJson(ChangelogData d) => System.Text.Json.JsonSerializer.Serialize(new
    {
        schema = ChangelogModel.SchemaName, version = ChangelogModel.SchemaVersion, repository = d.Repository, note = d.Note,
        groups = d.Groups.Select(g => new { version = g.Version, date = g.Date, unreleased = g.Unreleased, entries = g.Entries.Select(e => new { sha = e.Sha, date = e.Date, subject = e.Subject }) }),
    }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
}
