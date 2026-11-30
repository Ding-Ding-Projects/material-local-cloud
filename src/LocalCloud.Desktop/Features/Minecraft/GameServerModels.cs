using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

/// <summary>A server.properties file read line by line. Comments, blank lines and unknown keys survive a save exactly.</summary>
public sealed class PropertiesFile
{
    private readonly List<string> _lines;
    public PropertiesFile(string text) { _lines = text.Replace("\r\n", "\n").Split('\n').ToList(); if (_lines.Count > 0 && _lines[^1].Length == 0) _lines.RemoveAt(_lines.Count - 1); }

    public IEnumerable<(string Key, string Value)> Entries => _lines.Select(Parse).Where(p => p.Key is not null).Select(p => (p.Key!, p.Value));

    private static (string? Key, string Value) Parse(string line)
    {
        var t = line.TrimStart();
        if (t.Length == 0 || t[0] is '#' or '!') return (null, "");
        var i = line.IndexOf('=');
        return i < 0 ? (null, "") : (line[..i].Trim(), line[(i + 1)..]);
    }

    public string? Get(string key) => Entries.Where(e => e.Key == key).Select(e => e.Value).LastOrDefault();

    public void Set(string key, string value)
    {
        var i = _lines.FindLastIndex(l => Parse(l).Key == key);
        if (i >= 0) _lines[i] = key + "=" + value; else _lines.Add(key + "=" + value);
    }

    public override string ToString() => string.Join("\n", _lines) + "\n";
}

/// <summary>What each common property accepts. A value is checked before it is written, so a bad port never stops the server from starting.</summary>
public sealed record PropertyRule(string Key, string Kind, string Default, string[]? Choices = null, int Min = 0, int Max = 0);

public static class PropertyRules
{
    public static readonly IReadOnlyList<PropertyRule> Common =
    [
        new("server-port", "int", "25565", Min: 1024, Max: 65535), new("motd", "text", "A Minecraft Server"), new("max-players", "int", "20", Min: 1, Max: 1000),
        new("difficulty", "choice", "easy", ["peaceful", "easy", "normal", "hard"]), new("gamemode", "choice", "survival", ["survival", "creative", "adventure", "spectator"]),
        new("online-mode", "bool", "true"), new("pvp", "bool", "true"), new("view-distance", "int", "10", Min: 3, Max: 32), new("simulation-distance", "int", "10", Min: 3, Max: 32),
        new("white-list", "bool", "false"), new("level-seed", "text", ""), new("spawn-protection", "int", "16", Min: 0, Max: 1000), new("allow-flight", "bool", "false"),
    ];

    public static string? Check(PropertyRule r, string value) => r.Kind switch
    {
        "int" => int.TryParse(value, out var n) ? (n < r.Min || n > r.Max ? "range" : null) : "number",
        "bool" => value is "true" or "false" ? null : "bool",
        "choice" => r.Choices!.Contains(value) ? null : "choice",
        _ => value.Length > 200 || value.Any(char.IsControl) ? "text" : null
    };
}

public sealed record GameVersion(string Id, string Type, string Url);
public sealed record ServerDownload(string Url, string Sha1, long Size);

/// <summary>The official version list and the server download for a version. Only read when the person allows the download.</summary>
public static class VersionManifest
{
    public const string ManifestUrl = "https://piston-meta.mojang.com/mc/game/version_manifest_v2.json";

    public static IReadOnlyList<GameVersion> ParseList(string json)
    {
        var list = new List<GameVersion>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("versions", out var versions)) return list;
            foreach (var v in versions.EnumerateArray())
            {
                var id = v.TryGetProperty("id", out var i) ? i.GetString() ?? "" : ""; var type = v.TryGetProperty("type", out var t) ? t.GetString() ?? "" : ""; var url = v.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                if (id.Length > 0 && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https" && uri.Host.EndsWith("mojang.com", StringComparison.OrdinalIgnoreCase)) list.Add(new(id, type, url));
                if (list.Count > 3000) break;
            }
        }
        catch (JsonException) { list.Clear(); }
        return list;
    }

    /// <summary>The server jar entry of one version's document, or null when that version has no server download.</summary>
    public static ServerDownload? ParseServer(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("downloads", out var d) || !d.TryGetProperty("server", out var s)) return null;
            var url = s.TryGetProperty("url", out var u) ? u.GetString() ?? "" : ""; var sha = s.TryGetProperty("sha1", out var h) ? h.GetString() ?? "" : ""; var size = s.TryGetProperty("size", out var z) ? z.GetInt64() : 0;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !(uri.Host.EndsWith("mojang.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("minecraft.net", StringComparison.OrdinalIgnoreCase))) return null;
            return Regex.IsMatch(sha, "^[0-9a-f]{40}$") ? new(url, sha, size) : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }
}

public static class FileHash
{
    public static string Sha1(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA1.HashData(s)).ToLowerInvariant(); }
    public static string Sha256(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant(); }
    public static bool Matches(string path, string sha1) => string.Equals(Sha1(path), sha1, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Java memory and the command that starts a server. A program and an argument list, never a shell.</summary>
public static class LaunchRules
{
    public static string? MemoryProblem(int megabytes) => megabytes is < 512 or > 65536 ? "memory" : null;

    public static (string Program, IReadOnlyList<string> Args) Command(string javaPath, int megabytes, string jar) =>
        (javaPath, [$"-Xms{Math.Min(megabytes, 1024)}M", $"-Xmx{megabytes}M", "-jar", jar, "nogui"]);

    public static bool ValidName(string name) => Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._-]{0,39}$");

    public static CommandOrNull ParseJavaVersion(string output)
    {
        var m = Regex.Match(output, "version \"([^\"]+)\"");
        return new(m.Success ? m.Groups[1].Value : null);
    }
    public sealed record CommandOrNull(string? Version);
}

/// <summary>Backups of the world folder as zip files with a recorded hash. A restore never deletes the current world: it is moved aside first.</summary>
public static class WorldBackups
{
    public sealed record Backup(string File, DateTime At, long Bytes, string Sha256);

    public static string Make(string serverFolder, string world = "world", DateTime? now = null)
    {
        var source = Path.Combine(serverFolder, world);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException("The world folder does not exist yet.");
        var dir = Path.Combine(serverFolder, "backups"); Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, (now ?? DateTime.Now).ToString("yyyyMMdd-HHmmss") + ".zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create))
            foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(f) == "session.lock") continue; // held by the running server
                try { zip.CreateEntryFromFile(f, Path.Combine(world, Path.GetRelativePath(source, f)).Replace('\\', '/')); }
                catch (IOException) { /* a file the server is writing right now is skipped and the backup says so through its smaller size */ }
            }
        File.WriteAllText(file + ".sha256", FileHash.Sha256(file));
        return file;
    }

    public static IReadOnlyList<Backup> List(string serverFolder)
    {
        var dir = Path.Combine(serverFolder, "backups");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.zip").OrderByDescending(f => f).Select(f => new Backup(f, File.GetLastWriteTime(f), new FileInfo(f).Length, File.Exists(f + ".sha256") ? File.ReadAllText(f + ".sha256").Trim() : "")).ToList();
    }

    public static bool Verify(Backup b) => b.Sha256.Length > 0 && FileHash.Sha256(b.File) == b.Sha256;

    /// <summary>Restores a backup. The current world is renamed (never deleted) and the old backup stays. Returns the folder the old world was moved to.</summary>
    public static string? Restore(string serverFolder, Backup b, string world = "world", DateTime? now = null)
    {
        if (!Verify(b)) throw new InvalidDataException("The backup does not match its recorded hash.");
        var target = Path.Combine(serverFolder, world); string? moved = null;
        if (Directory.Exists(target)) { moved = target + ".before-restore." + (now ?? DateTime.Now).ToString("yyyyMMdd-HHmmss"); Directory.Move(target, moved); }
        ZipFile.ExtractToDirectory(b.File, serverFolder);
        return moved;
    }

    public static bool Delete(Backup b) { try { File.Delete(b.File); File.Delete(b.File + ".sha256"); return true; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; } }
}
