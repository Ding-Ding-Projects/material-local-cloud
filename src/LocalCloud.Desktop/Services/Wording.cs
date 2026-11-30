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
    // Keys grouped by their first word, longest first. A scan looks one word up instead of running a pattern of thousands of
    // alternatives, so a large file can never make a string slow to show or time out.
    private static Dictionary<string, string[]>? _index;
    private static Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> Cache = new();

    public static event Action? Changed;
    public static bool Loaded => _index is not null;
    public static bool Suspended { get; set; }
    /// <summary>Test-only: makes the seam skip replacement so the probe can be watched failing.</summary>
    private static readonly bool Mutation = Environment.GetEnvironmentVariable("MLC_MUTATE_WORDING") == "1";
    public static int Count => _map.Count;

    /// <summary>Whether the text still holds a phrase the seam should have replaced. Independent of <see cref="Apply"/>, so the probe can detect a broken seam.</summary>
    public static bool HasReplaceablePhrase(string text) => Active && Scan(text, null) != text.Length + 1;
    public static bool Active => Loaded && !Suspended;

    /// <summary>Replaces phrases inside the text: longest key first, one pass over the original, whole words only.</summary>
    public static string Apply(string text)
    {
        if (!Active || text.Length == 0) return text;
        if (Mutation) return text;
        if (Cache.TryGetValue(text, out var hit)) return hit;
        var result = Replace(text);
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
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in entries.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.String) return (null, "value-type");
                var key = p.Name.Trim(); var value = p.Value.GetString()!;
                if (key.Length == 0 || key.Length > MaxKey || value.Length > MaxValue) return (null, "length");
                // Keys that differ only in capitals match the same text. They are fine while they agree and ambiguous when they do not.
                if (!seen.Add(key)) return (null, "duplicate");
                if (!map.TryAdd(key, value) && !string.Equals(map[key], value, StringComparison.OrdinalIgnoreCase)) return (null, "duplicate");
                if (seen.Count > MaxEntries) return (null, "count");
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
        _index = null; _map = new(StringComparer.OrdinalIgnoreCase); Cache.Clear();
        if (profileFolder is not null) try { File.Delete(Path.Combine(profileFolder, "wording.bin")); } catch (IOException) { }
        Changed?.Invoke();
    }

    /// <summary>Drops the loaded wording from memory only, leaving the saved copy, as a restart does.</summary>
    public static void ForgetInMemory() { _index = null; _map = new(StringComparer.OrdinalIgnoreCase); Cache.Clear(); }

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

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c == '_';
    private static string FirstWord(string key)
    {
        var end = 0;
        while (end < key.Length && IsWord(key[end])) end++;
        return key[..end].ToLowerInvariant();
    }

    /// <summary>
    /// Finds the first phrase at or after <paramref name="from"/>: whole words only, longest key first. Returns its start and
    /// reports its length and the key, or returns text.Length + 1 when there is none.
    /// </summary>
    private static int Scan(string text, string? unused, int from = 0) => Find(text, from, out _, out _);

    private static int Find(string text, int from, out int length, out string key)
    {
        length = 0; key = "";
        var index = _index!;
        for (var i = from; i < text.Length; i++)
        {
            if (i > 0 && IsWord(text[i - 1])) continue;
            var end = i;
            while (end < text.Length && IsWord(text[end])) end++;
            // Keys starting with a word are looked up by that word; keys starting with a symbol are tried at every boundary.
            foreach (var group in end > i ? new[] { text[i..end].ToLowerInvariant(), "" } : new[] { "" })
            {
                if (!index.TryGetValue(group, out var candidates)) continue;
                foreach (var candidate in candidates)
                {
                    if (i + candidate.Length > text.Length || !text.AsSpan(i, candidate.Length).Equals(candidate, StringComparison.OrdinalIgnoreCase)) continue;
                    var after = i + candidate.Length;
                    if (after < text.Length && IsWord(text[after]) && IsWord(candidate[^1])) continue;
                    length = candidate.Length; key = candidate;
                    return i;
                }
            }
        }
        return text.Length + 1;
    }

    private static string Replace(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        var pos = 0;
        while (pos < text.Length)
        {
            var at = Find(text, pos, out var length, out var key);
            if (at > text.Length) break;
            sb.Append(text, pos, at - pos);
            var value = _map[key];
            if (text[at] is var first && char.IsUpper(first) && value.Length > 0 && char.IsLower(value[0])) value = char.ToUpperInvariant(value[0]) + value[1..];
            sb.Append(value);
            pos = at + length;
        }
        sb.Append(text, pos, text.Length - pos);
        return sb.ToString();
    }

    private static void Install(Dictionary<string, string> map)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var key in map.Keys.OrderByDescending(k => k.Length).ThenBy(k => k, StringComparer.Ordinal))
        {
            var first = FirstWord(key);
            if (!groups.TryGetValue(first, out var list)) groups[first] = list = new List<string>();
            list.Add(key);
        }
        var index = groups.ToDictionary(g => g.Key, g => g.Value.ToArray(), StringComparer.Ordinal);
        _map = map; _index = index; Cache.Clear();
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
