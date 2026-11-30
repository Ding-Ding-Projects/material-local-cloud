using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

/// <summary>One build run as the public workflow runs feed reports it.</summary>
public sealed record BuildRun(long Id, string Name, string Status, string? Conclusion, DateTimeOffset Started, DateTimeOffset? Updated, string Sha, int Number);

/// <summary>What the "update coming soon" panel shows. Every number is measured or labelled as an estimate.</summary>
public sealed record ComingSoon(BuildRun Run, TimeSpan Elapsed, TimeSpan? EstimatedTotal, bool Building, string StartedText, string ElapsedText, string? EstimateText);

/// <summary>Reads the public GitHub Actions runs feed and the install result text. Pure logic; the network call is made elsewhere and is off by default.</summary>
public static class UpdateComingSoon
{
    public const int MaxChars = 512 * 1024;
    public static readonly string[] AllowedHosts = ["api.github.com"];

    /// <summary>The address of the runs feed for a repository, or null when the repository name is not valid.</summary>
    public static Uri? FeedUri(string repository, string workflowFile)
    {
        if (!Regex.IsMatch(repository, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$") || !Regex.IsMatch(workflowFile, @"^[A-Za-z0-9_.-]+\.ya?ml$")) return null;
        return new Uri("https://api.github.com/repos/" + repository + "/actions/workflows/" + workflowFile + "/runs?per_page=20");
    }

    public static bool IsAllowed(Uri uri) => uri.Scheme == Uri.UriSchemeHttps && AllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<BuildRun> ParseRuns(string json)
    {
        if (json.Length > MaxChars) throw new InvalidDataException("The runs feed is larger than the limit.");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var runs = new List<BuildRun>();
            foreach (var r in doc.RootElement.GetProperty("workflow_runs").EnumerateArray())
            {
                if (!DateTimeOffset.TryParse(r.GetProperty("run_started_at").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var started)) continue;
                DateTimeOffset? updated = DateTimeOffset.TryParse(r.TryGetProperty("updated_at", out var u) ? u.GetString() : null, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var up) ? up : null;
                runs.Add(new BuildRun(r.GetProperty("id").GetInt64(), r.GetProperty("name").GetString() ?? "", r.GetProperty("status").GetString() ?? "", r.TryGetProperty("conclusion", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null, started, updated, r.GetProperty("head_sha").GetString() ?? "", r.TryGetProperty("run_number", out var n) ? n.GetInt32() : 0));
            }
            return runs;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { throw new InvalidDataException("The runs feed could not be read: " + e.Message); }
    }

    /// <summary>The run in progress with its measured elapsed time, and an estimate taken from the median of recent successful runs (labelled as an estimate). Null when nothing is building.</summary>
    public static ComingSoon? Describe(IReadOnlyList<BuildRun> runs, DateTimeOffset now)
    {
        var current = runs.Where(r => r.Status is "in_progress" or "queued" or "waiting" or "pending").OrderByDescending(r => r.Started).FirstOrDefault();
        if (current is null) return null;
        var elapsed = now - current.Started; if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        var durations = runs.Where(r => r.Conclusion == "success" && r.Updated is not null).Select(r => r.Updated!.Value - r.Started).Where(d => d > TimeSpan.Zero).OrderBy(d => d).ToList();
        TimeSpan? estimate = durations.Count >= 3 ? durations[durations.Count / 2] : null;
        return new ComingSoon(current, elapsed, estimate, current.Status == "in_progress", current.Started.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), Format(elapsed), estimate is { } e ? Format(e) : null);
    }

    public static string Format(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";

    private static readonly Regex[] Secrets =
    [
        new(@"gh[pousr]_[A-Za-z0-9]{20,}", RegexOptions.CultureInvariant), new(@"github_pat_[A-Za-z0-9_]{20,}", RegexOptions.CultureInvariant), new(@"(?i)\b(bearer|basic)\s+[A-Za-z0-9._~+/=-]{8,}"),
        new(@"(?i)\b(password|passwd|pwd|secret|token|api[_-]?key|authorization)\s*[=:]\s*\S+"), new(@"(?i)(--(?:password|token|secret|api-key))[ =]\S+"), new(@"AKIA[0-9A-Z]{16}", RegexOptions.CultureInvariant),
        new(@"(?i)://[^/\s:@]+:[^/\s@]+@"),
    ];

    /// <summary>Masks secrets in text that is about to be shown or copied. It cannot find every secret, so output is also truncated.</summary>
    public static string Mask(string text)
    {
        foreach (var rx in Secrets)
        {
            try { text = rx.Replace(text, m => m.Value.Contains("://") ? "://***@" : m.Groups.Count > 1 && m.Groups[1].Success && m.Value.Length > m.Groups[1].Length ? m.Groups[1].Value + " ***" : "***"); }
            catch (RegexMatchTimeoutException) { return "[output hidden: it could not be checked safely]"; }
        }
        return text;
    }

    /// <summary>The last lines of real output, masked, for the failure takeover.</summary>
    public static string TailForDisplay(string output, int lines = 12, int maxChars = 4000)
    {
        var tail = string.Join("\n", output.Replace("\r\n", "\n").Split('\n').Where(l => l.Length > 0).TakeLast(lines));
        if (tail.Length > maxChars) tail = tail[^maxChars..];
        return Mask(tail);
    }
}

/// <summary>What an install attempt reported, as shown by the success and failure takeovers.</summary>
public sealed record InstallOutcome(bool Success, string What, string Where, int ExitCode, TimeSpan Took, string Command, string Output)
{
    public string TookText => UpdateComingSoon.Format(Took);
    public string CommandMasked => UpdateComingSoon.Mask(Command);
    public string OutputTail => UpdateComingSoon.TailForDisplay(Output);
}
