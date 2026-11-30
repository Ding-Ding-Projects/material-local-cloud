using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Services;

public sealed record WordingResult(bool Ok, int Count, string? Error);

/// <summary>
/// Personal wording: a local file maps ordinary phrases to the person's own words. It is validated in full, applied at
/// the single localization seam (<see cref="Loc.T"/>) inside every displayed string, kept only in this profile sealed for
/// the current user, and never written to logs, exports or history. Literal text (data, commands, ids) never passes through it.
/// </summary>
public static class Wording
{
    public const int MaxBytes = 2 * 1024 * 1024, MaxEntries = 5000, MaxKey = 200, MaxValue = 400;
    private static readonly byte[] Entropy = "MaterialLocalCloud.Wording.v1"u8.ToArray();
    private static Regex? _pattern;
    private static Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public static event Action? Changed;
    public static bool Loaded => _pattern is not null;
    public static bool Suspended { get; set; }
    /// <summary>Test-only: makes the seam skip replacement so the probe can be watched failing.</summary>
    private static readonly bool Mutation = Environment.GetEnvironmentVariable("MLC_MUTATE_WORDING") == "1";
    public static int Count => _map.Count;

    /// <summary>Whether the text still holds a phrase the seam should have replaced. Independent of <see cref="Apply"/>, so the probe can detect a broken seam.</summary>
    public static bool HasReplaceablePhrase(string text) => Active && _pattern!.IsMatch(text);
    public static bool Active => Loaded && !Suspended;

    /// <summary>Replaces phrases inside the text: longest key first, one pass over the original, whole words only.</summary>
    public static string Apply(string text)
    {
        if (!Active || text.Length == 0) return text;
        if (Mutation) return text;
        if (Cache.TryGetValue(text, out var hit)) return hit;
        var result = _pattern!.Replace(text, m =>
        {
            var value = _map[m.Value];
            if (m.Value.Length > 0 && char.IsUpper(m.Value[0]) && value.Length > 0 && char.IsLower(value[0])) value = char.ToUpperInvariant(value[0]) + value[1..];
            return value;
        });
        if (Cache.Count > 20000) Cache.Clear();
        Cache[text] = result;
        return result;
    }

    /// <summary>Checks the whole file before anything changes. Returns the parsed map or the reason it was refused.</summary>
    public static (Dictionary<string, string>? Map, string? Error) Validate(byte[] bytes)
    {
        if (bytes.Length > MaxBytes) return (null, "too-large");
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return (null, "not-utf8"); }
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, "not-object");
            if (!root.TryGetProperty("schemaVersion", out var v) || v.ValueKind != JsonValueKind.Number || v.GetInt32() != 1) return (null, "schema");
            if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Object) return (null, "entries");
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in entries.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String) return (null, "value-type");
                var key = p.Name.Trim(); var value = p.Value.GetString()!;
                if (key.Length == 0 || key.Length > MaxKey || value.Length > MaxValue) return (null, "length");
                if (!map.TryAdd(key, value)) return (null, "duplicate");
                if (map.Count > MaxEntries) return (null, "count");
            }
            return map.Count == 0 ? (null, "empty") : (map, null);
        }
        catch (JsonException) { return (null, "json"); }
    }

    /// <summary>Validates, then applies atomically. A refused file leaves the previous wording untouched.</summary>
    public static WordingResult Load(byte[] bytes, string? profileFolder)
    {
        var (map, error) = Validate(bytes);
        if (map is null) return new(false, 0, error);
        Install(map);
        if (profileFolder is not null) Seal(bytes, profileFolder);
        return new(true, map.Count, null);
    }

    public static void Clear(string? profileFolder)
    {
        _pattern = null; _map = new(StringComparer.OrdinalIgnoreCase); Cache.Clear();
        if (profileFolder is not null) try { File.Delete(Path.Combine(profileFolder, "wording.bin")); } catch (IOException) { }
        Changed?.Invoke();
    }

    public static bool Restore(string profileFolder)
    {
        try
        {
            var file = Path.Combine(profileFolder, "wording.bin");
            if (!File.Exists(file)) return false;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser);
            var (map, _) = Validate(bytes);
            if (map is null) return false;
            Install(map);
            return true;
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { return false; }
    }

    private static void Install(Dictionary<string, string> map)
    {
        // Longest key first, so a plural or a longer phrase always wins over what it contains.
        var keys = map.Keys.OrderByDescending(k => k.Length).ThenBy(k => k, StringComparer.Ordinal).Select(Regex.Escape);
        var pattern = new Regex(@"(?<![\p{L}\p{N}_])(?:" + string.Join('|', keys) + @")(?![\p{L}\p{N}_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));
        _map = map; _pattern = pattern; Cache.Clear();
        Changed?.Invoke();
    }

    private static void Seal(byte[] bytes, string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "wording.bin"), ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is IOException or CryptographicException or UnauthorizedAccessException) { }
    }
}
