using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Desktop.Features;

public enum MoveMode { Move, Copy, StartFresh }

public sealed record FolderProblem(string Key, string Detail = "");

/// <summary>Where the profile folder and the save folder live. Read before the settings store opens, so it is a small file of its own.</summary>
public static class ProfileLocation
{
    public static string PointerFile(string? root = null) => Path.Combine(root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaterialLocalCloud"), "profile-location.json");

    public static string DefaultProfile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaterialLocalCloud", "desktop");
    public static string DefaultSave => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "MaterialLocalCloud");

    public static (string Profile, string Save, bool ProfileMoved, bool ProfileMissing) Resolve(string? pointerRoot = null, string? defaultProfile = null, string? defaultSave = null)
    {
        var dp = defaultProfile ?? DefaultProfile; var ds = defaultSave ?? DefaultSave;
        try
        {
            var file = PointerFile(pointerRoot);
            if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonObject o)
            {
                var profile = o["profile"]?.GetValue<string>(); var save = o["save"]?.GetValue<string>();
                var p = string.IsNullOrWhiteSpace(profile) ? dp : profile;
                return (p, string.IsNullOrWhiteSpace(save) ? ds : save, !string.Equals(p, dp, StringComparison.OrdinalIgnoreCase), !Directory.Exists(p));
            }
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException) { }
        return (dp, ds, false, false);
    }

    public static void Write(string? profile, string? save, string? pointerRoot = null)
    {
        var file = PointerFile(pointerRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var o = new JsonObject();
        if (!string.IsNullOrWhiteSpace(profile)) o["profile"] = profile;
        if (!string.IsNullOrWhiteSpace(save)) o["save"] = save;
        var temp = file + ".tmp";
        File.WriteAllText(temp, o.ToJsonString());
        File.Move(temp, file, true);
    }
}

public static class FolderRules
{
    private static string Full(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));

    public static bool Same(string a, string b) => string.Equals(Full(a), Full(b), StringComparison.OrdinalIgnoreCase);

    public static bool Inside(string child, string parent)
    {
        var c = Full(child) + Path.DirectorySeparatorChar; var p = Full(parent) + Path.DirectorySeparatorChar;
        return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    public static long SizeOf(string folder)
    {
        try { return Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The first reason the folder cannot be used, or null. Nothing is created or changed by this check except a probe file that is removed.</summary>
    public static FolderProblem? Validate(string? candidate, string? current, string? other, string installFolder, long neededBytes)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return new("folder.err.empty");
        if (candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(candidate)) return new("folder.err.path");
        var path = Full(candidate);
        if (Path.GetPathRoot(path) is { } root && Same(path, root)) return new("folder.err.root");
        foreach (var sys in SystemFolders()) if (Same(path, sys) || Inside(path, sys)) return new("folder.err.system", sys);
        if (Same(path, installFolder) || Inside(path, installFolder) || Inside(installFolder, path)) return new("folder.err.install");
        if (current is not null && (Same(path, current))) return new("folder.err.same");
        if (current is not null && Inside(path, current)) return new("folder.err.nestedCurrent");
        if (other is not null && (Same(path, other) || Inside(path, other) || Inside(other, path))) return new("folder.err.other");
        try
        {
            Directory.CreateDirectory(path);
            var probe = Path.Combine(path, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "x"); File.Delete(probe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { return new("folder.err.write", e.Message); }
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(path)!);
            if (neededBytes > 0 && drive.AvailableFreeSpace < neededBytes + neededBytes / 5 + 1_048_576) return new("folder.err.space");
        }
        catch (Exception e) when (e is IOException or ArgumentException) { }
        return null;
    }

    private static IEnumerable<string> SystemFolders()
    {
        foreach (var f in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
        {
            var p = Environment.GetFolderPath(f);
            if (!string.IsNullOrEmpty(p)) yield return p;
        }
    }
}

public sealed record MoveResult(bool Ok, string Key, int Files, long Bytes, string Detail = "");

/// <summary>Copies a folder, verifies every file by hash, and leaves the old folder in place. Removing the old folder is a separate step.</summary>
public static class FolderMover
{
    public static string Hash(string file) { using var s = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(s)); }

    public static MoveResult CopyAndVerify(string from, string to, IProgress<(int Done, int Total)>? progress = null, Func<bool>? cancelled = null)
    {
        try
        {
            var files = Directory.Exists(from) ? Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).ToList() : [];
            Directory.CreateDirectory(to);
            long bytes = 0; var done = 0;
            foreach (var f in files)
            {
                if (cancelled?.Invoke() == true) return new(false, "folder.move.cancelled", done, bytes);
                var rel = Path.GetRelativePath(from, f);
                var dest = Path.Combine(to, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest, true);
                bytes += new FileInfo(f).Length; progress?.Report((++done, files.Count));
            }
            foreach (var f in files)
            {
                var dest = Path.Combine(to, Path.GetRelativePath(from, f));
                if (!File.Exists(dest) || new FileInfo(dest).Length != new FileInfo(f).Length || Hash(dest) != Hash(f)) return new(false, "folder.move.verifyFailed", done, bytes, Path.GetRelativePath(from, f));
            }
            return new(true, "folder.move.ok", files.Count, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new(false, "folder.move.failed", 0, 0, e.Message);
        }
    }

    /// <summary>Removes the old folder. Only called after a verified copy, as its own explicit step.</summary>
    public static bool RemoveOld(string folder)
    {
        try { if (Directory.Exists(folder)) { foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal); Directory.Delete(folder, true); } return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
