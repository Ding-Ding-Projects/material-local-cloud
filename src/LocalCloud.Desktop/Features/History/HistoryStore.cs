using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LibGit2Sharp;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

public sealed record HistoryEntry(string Sha, DateTimeOffset When, string Action, string Summary, IReadOnlyList<string> Paths)
{
    public string ShortSha => Sha[..Math.Min(10, Sha.Length)];
}

/// <summary>
/// Append-only local version history: the profile folder itself is a repository. Every settled change is a new revision, a restore is
/// a new revision too, and nothing ever rewrites or removes an earlier one. Secret and rebuildable files are never recorded.
/// A failure here never fails the action that asked for it.
/// </summary>
public sealed class HistoryStore
{
    /// <summary>What the ignore file keeps out: caches, locks, logs, temporary files, and sealed secret stores.</summary>
    public static readonly string[] IgnoreLines =
    [
        "# Written and kept current by the app. Rebuildable and secret files are never recorded.",
        "webview/", "cache/", "Cache/", "Code Cache/", "GPUCache/", "logs/", "*.log", "*.lock", "*.tmp", "*.dmp", "crashes/", "temp/",
        "# Sealed secret stores stay out of history.",
        "wording.bin", "secrets/", "*.secret", "authenticator.bin", "locks.bin", "notifications.json",
    ];

    private readonly object _gate = new();
    public string Root { get; }
    public string? LastError { get; private set; }
    public event Action? Changed;

    public HistoryStore(string root) { Root = root; }

    private static Signature Who() => new("Material Local Cloud", "history@local.invalid", DateTimeOffset.Now);

    private Repository Open()
    {
        Directory.CreateDirectory(Root);
        if (!Repository.IsValid(Root))
        {
            Repository.Init(Root);
            File.WriteAllText(Path.Combine(Root, ".gitignore"), string.Join('\n', IgnoreLines) + "\n");
            using var fresh = new Repository(Root);
            Commands.Stage(fresh, ".gitignore");
            fresh.Commit("init: history created\n\nAction: init", Who(), Who());
        }
        var repo = new Repository(Root);
        EnsureIgnore();
        return repo;
    }

    /// <summary>Keeps the ignore file current without touching lines the person added.</summary>
    private void EnsureIgnore()
    {
        var path = Path.Combine(Root, ".gitignore");
        var have = File.Exists(path) ? File.ReadAllLines(path).ToHashSet() : [];
        var missing = IgnoreLines.Where(l => !have.Contains(l)).ToList();
        if (missing.Count > 0) File.AppendAllText(path, (File.Exists(path) && !File.ReadAllText(path).EndsWith('\n') ? "\n" : "") + string.Join('\n', missing) + "\n");
    }

    public static string OneLine(string text) { var t = text.Replace('\r', ' ').Replace('\n', ' ').Trim(); return t.Length > 120 ? t[..120] : t; }

    /// <summary>Records everything that changed in the profile as one revision. Returns false when nothing changed or it failed.</summary>
    public bool RecordSettled(string action, string summary)
    {
        try
        {
            lock (_gate)
            {
                using var repo = Open();
                Commands.Stage(repo, "*");
                if (!repo.RetrieveStatus().IsDirty) return false;
                repo.Commit($"{action}: {OneLine(summary)}\n\nAction: {action}", Who(), Who());
                LastError = null;
            }
            Changed?.Invoke();
            return true;
        }
        catch (Exception e) when (e is LibGit2SharpException or IOException or UnauthorizedAccessException) { LastError = e.Message; return false; }
    }

    public IReadOnlyList<HistoryEntry> List(string text = "", string action = "", int limit = 300)
    {
        var list = new List<HistoryEntry>();
        try
        {
            lock (_gate)
            {
                if (!Repository.IsValid(Root)) return list;
                using var repo = new Repository(Root);
                foreach (var c in repo.Commits.QueryBy(new CommitFilter { SortBy = CommitSortStrategies.Time }).Take(limit * 3))
                {
                    var (a, summary) = Split(c.MessageShort);
                    if (action.Length > 0 && a != action) continue;
                    if (text.Length > 0 && !(summary.Contains(text, StringComparison.OrdinalIgnoreCase) || a.Contains(text, StringComparison.OrdinalIgnoreCase))) continue;
                    var parent = c.Parents.FirstOrDefault();
                    var paths = repo.Diff.Compare<TreeChanges>(parent?.Tree, c.Tree).Select(x => x.Path).ToList();
                    list.Add(new HistoryEntry(c.Sha, c.Author.When, a, summary, paths));
                    if (list.Count >= limit) break;
                }
            }
        }
        catch (Exception e) when (e is LibGit2SharpException or IOException) { LastError = e.Message; }
        return list;
    }

    private static (string Action, string Summary) Split(string message)
    {
        var i = message.IndexOf(": ", StringComparison.Ordinal);
        return i > 0 ? (message[..i], message[(i + 2)..]) : ("change", message);
    }

    /// <summary>Text of a file at a revision, or null.</summary>
    public string? ReadAt(string sha, string path)
    {
        try
        {
            lock (_gate)
            {
                using var repo = new Repository(Root);
                return repo.Lookup<Commit>(sha)?[path]?.Target is Blob b ? b.GetContentText(Encoding.UTF8) : null;
            }
        }
        catch (Exception e) when (e is LibGit2SharpException or IOException) { LastError = e.Message; return null; }
    }

    /// <summary>Restores one file from a revision as a new revision. Earlier revisions stay exactly as they were.</summary>
    public bool RestoreFile(string sha, string path)
    {
        if (path.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(path)) return false;
        var text = ReadAt(sha, path);
        if (text is null) return false;
        try { var full = Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar)); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllText(full, text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LastError = e.Message; return false; }
        return RecordSettled("restore", $"{path} from {sha[..Math.Min(10, sha.Length)]}") || true;
    }

    /// <summary>Settings as stored at a revision, key by key, for a restore that applies through the normal settings store.</summary>
    public IReadOnlyDictionary<string, JsonNode?>? SettingsAt(string sha)
    {
        var text = ReadAt(sha, "settings.json");
        if (text is null) return null;
        try { return (JsonNode.Parse(text) as JsonObject)?.ToDictionary(p => p.Key, p => p.Value?.DeepClone()); }
        catch (JsonException) { return null; }
    }

    /// <summary>True when the history is intact: the repository opens and its newest revision's tree is readable.</summary>
    public bool Verify(out string? headSha)
    {
        headSha = null;
        try
        {
            lock (_gate)
            {
                if (!Repository.IsValid(Root)) return false;
                using var repo = new Repository(Root);
                var head = repo.Head.Tip;
                if (head is null) return false;
                headSha = head.Sha;
                return head.Tree.Count >= 0 && repo.Commits.Count() > 0;
            }
        }
        catch (Exception e) when (e is LibGit2SharpException or IOException) { return false; }
    }

    public IReadOnlyList<string> Tracked()
    {
        try { lock (_gate) { using var repo = Open(); return repo.Index.Select(e => e.Path).ToList(); } }
        catch (Exception e) when (e is LibGit2SharpException or IOException) { return []; }
    }
}

/// <summary>Records a revision a few seconds after the last settings change, on a worker, so no action waits on it.</summary>
[FeatureAttach(70)]
public static class HistoryFeature
{
    public static HistoryStore? Store { get; private set; }
    private static Timer? _timer;
    private static string _lastKey = "";

    public static void Attach(PageContext context)
    {
        var s = context.Settings;
        Store = new HistoryStore(s.Folder);
        s.Changed += key =>
        {
            if (!s.GetBool("history.on", true)) return;
            _lastKey = key;
            _timer?.Dispose();
            _timer = new Timer(_ => Store?.RecordSettled("settings", _lastKey == "*" ? "all settings reset" : "changed " + _lastKey), null, 3000, Timeout.Infinite);
        };
        PaletteRegistry.AddSetting(context, "history", "hist.page", "history");
    }

    /// <summary>Test seam: records now, with no timer.</summary>
    public static void FlushNow(string action, string summary) => Store?.RecordSettled(action, summary);
}
