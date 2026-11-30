using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Events;

internal sealed class BusDoc
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Policy { get; set; }
    public long Created { get; set; }
    public long Modified { get; set; }
    public string? DeadLetterArn { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
}

internal sealed class RuleDoc
{
    public string Bus { get; set; } = "default";
    public string Name { get; set; } = "";
    public string? Pattern { get; set; }
    public string? Schedule { get; set; }
    public string State { get; set; } = "ENABLED";
    public string Description { get; set; } = "";
    public string? RoleArn { get; set; }
    public long Created { get; set; }
    public long NextRun { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
}

internal sealed class TargetDoc
{
    public string Id { get; set; } = "";
    public string Arn { get; set; } = "";
    public string? RoleArn { get; set; }
    public string? Input { get; set; }
    public string? InputPath { get; set; }
    public Dictionary<string, string> TransformerPaths { get; set; } = new();
    public string? TransformerTemplate { get; set; }
    public string? DeadLetterArn { get; set; }
    public int? MaxAttempts { get; set; }
    public int? MaxAge { get; set; }
    public string? GroupId { get; set; }
}

internal sealed class ArchiveDoc
{
    public string Name { get; set; } = "";
    public string SourceArn { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Pattern { get; set; }
    public int Retention { get; set; }
    public long Created { get; set; }
    public string State { get; set; } = "ENABLED";
}

internal sealed class ReplayDoc
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string ArchiveName { get; set; } = "";
    public string DestinationArn { get; set; } = "";
    public List<string> FilterArns { get; set; } = [];
    public long Start { get; set; }
    public long End { get; set; }
    public string State { get; set; } = "STARTING";
    public string? StateReason { get; set; }
    public long Cursor { get; set; }
    public long? Began { get; set; }
    public long? Finished { get; set; }
    public long? LastReplayed { get; set; }
    public bool Cancel { get; set; }
}

internal static class EventsLimits
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS outbox(
          id INTEGER PRIMARY KEY AUTOINCREMENT, rule_arn TEXT NOT NULL, rule TEXT NOT NULL, target_id TEXT NOT NULL, target_arn TEXT NOT NULL, payload TEXT NOT NULL,
          grp TEXT, dedup TEXT, dlq TEXT, max_attempts INTEGER NOT NULL, max_age INTEGER NOT NULL, attempt INTEGER NOT NULL DEFAULT 0, due INTEGER NOT NULL,
          created INTEGER NOT NULL, hops INTEGER NOT NULL DEFAULT 0, error TEXT);
        CREATE INDEX IF NOT EXISTS outbox_due ON outbox(due, id);
        CREATE TABLE IF NOT EXISTS archived(
          seq INTEGER PRIMARY KEY AUTOINCREMENT, archive TEXT NOT NULL, ts INTEGER NOT NULL, size INTEGER NOT NULL, event TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS archived_time ON archived(archive, ts, seq);
        """;

    public const int MaxEntries = 10;
    public const int MaxEntryBytes = 262_144;
    public const int MaxTargets = 5;
    public const int MaxRules = 300;
    public const int DefaultAttempts = 185;
    public const int DefaultAge = 86_400;
    public const int MaxHops = 5;
}

/// <summary>Reads request members and raises the error codes EventBridge uses.</summary>
internal static class Req
{
    public static AwsException Invalid(string message) => new("ValidationException", message);
    public static AwsException Missing(string message) => new("ResourceNotFoundException", message);
    public static AwsException Exists(string message) => new("ResourceAlreadyExistsException", message);
    public static AwsException Limit(string message) => new("LimitExceededException", message);

    public static string Text(JsonObject o, string name, int min = 1, int max = int.MaxValue, string? pattern = null)
    {
        var value = o.Text(name) ?? throw Invalid($"Parameter {name} is required.");
        Check(name, value, min, max, pattern);
        return value;
    }

    public static string? Optional(JsonObject o, string name, int min = 0, int max = int.MaxValue, string? pattern = null)
    {
        var value = o.Text(name);
        if (value is not null) Check(name, value, min, max, pattern);
        return value;
    }

    private static void Check(string name, string value, int min, int max, string? pattern)
    {
        if (value.Length < min || value.Length > max) throw Invalid($"1 validation error detected: Value at '{name}' failed to satisfy constraint: Member must have length between {min} and {max}.");
        if (pattern is not null && !System.Text.RegularExpressions.Regex.IsMatch(value, pattern)) throw Invalid($"1 validation error detected: Value '{value}' at '{name}' failed to satisfy constraint: Member must satisfy regular expression pattern: {pattern}");
    }

    public static int? Int(JsonObject o, string name, int min, int max)
    {
        if (o.Double(name) is not { } d) return null;
        if (d != Math.Floor(d) || d < min || d > max) throw Invalid($"Value {d.ToString(CultureInfo.InvariantCulture)} at '{name}' failed to satisfy constraint: Member must have value between {min} and {max}.");
        return (int)d;
    }

    /// <summary>A time in milliseconds from epoch seconds.</summary>
    public static long? Time(JsonObject o, string name) => o.Double(name) is { } s ? (long)Math.Round(s * 1000) : null;

    public static double Seconds(long ms) => Math.Round(ms / 1000d, 3);

    public static Dictionary<string, string> Tags(JsonObject o, Dictionary<string, string>? current = null)
    {
        var tags = new Dictionary<string, string>(current ?? [], StringComparer.Ordinal);
        if (o.Array("Tags") is not { } list) return tags;
        foreach (var node in list)
        {
            var t = node as JsonObject ?? throw Invalid("A tag must be an object.");
            var key = Text(t, "Key", 1, 128);
            if (key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw Invalid("Tag keys cannot start with aws:.");
            tags[key] = Optional(t, "Value", 0, 256) ?? "";
        }
        if (tags.Count > 50) throw Limit("A resource can have at most 50 tags.");
        return tags;
    }

    public static JsonArray TagArray(Dictionary<string, string> tags) =>
        new(tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject { ["Key"] = t.Key, ["Value"] = t.Value }).ToArray());

    public static List<string> Strings(JsonObject o, string name)
    {
        var list = new List<string>();
        if (o.Array(name) is not { } a) return list;
        foreach (var n in a) list.Add(n is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw Invalid($"{name} must hold text."));
        return list;
    }

    public static List<T> Page<T>(IEnumerable<T> sorted, Func<T, string> key, string? token, int limit, out string? next)
    {
        var rest = token is null ? sorted : sorted.Where(i => string.CompareOrdinal(key(i), token) > 0);
        var list = rest.Take(limit + 1).ToList();
        next = null;
        if (list.Count > limit) { list.RemoveAt(limit); next = key(list[^1]); }
        return list;
    }
}
