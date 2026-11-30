using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

internal sealed class AlarmDoc
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Composite { get; set; }
    public string Rule { get; set; } = "";
    public bool ActionsEnabled { get; set; } = true;
    public List<string> OkActions { get; set; } = [];
    public List<string> AlarmActions { get; set; } = [];
    public List<string> InsufficientActions { get; set; } = [];
    public string? Namespace { get; set; }
    public string? MetricName { get; set; }
    public Dictionary<string, string> Dimensions { get; set; } = new();
    public string? Statistic { get; set; }
    public string? ExtendedStatistic { get; set; }
    public int Period { get; set; } = 60;
    public string? Unit { get; set; }
    public int EvaluationPeriods { get; set; } = 1;
    public int DatapointsToAlarm { get; set; } = 1;
    public double Threshold { get; set; }
    public string Comparison { get; set; } = "GreaterThanThreshold";
    public string TreatMissingData { get; set; } = "missing";
    public string? LowSample { get; set; }
    public string? ThresholdMetricId { get; set; }
    public string? MetricsJson { get; set; }
    public string State { get; set; } = "INSUFFICIENT_DATA";
    public string StateReason { get; set; } = "Unchecked: Initial alarm creation";
    public string? StateReasonData { get; set; }
    public long StateUpdated { get; set; }
    public long StateTransitioned { get; set; }
    public long ConfigUpdated { get; set; }
    public long LastEvaluation { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
}

internal sealed class DashboardDoc
{
    public string Name { get; set; } = "";
    public string Body { get; set; } = "";
    public long Modified { get; set; }
}

/// <summary>Everything the service says about the request limits, kept in one place.</summary>
internal static class CwLimits
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS datums(
          id INTEGER PRIMARY KEY AUTOINCREMENT, ns TEXT NOT NULL, name TEXT NOT NULL, dim TEXT NOT NULL, ts INTEGER NOT NULL,
          cnt REAL NOT NULL, sum REAL NOT NULL, min REAL NOT NULL, max REAL NOT NULL, unit TEXT NOT NULL, samples TEXT, res INTEGER NOT NULL);
        CREATE INDEX IF NOT EXISTS datums_query ON datums(ns, name, dim, ts);
        CREATE INDEX IF NOT EXISTS datums_time ON datums(ts);
        CREATE TABLE IF NOT EXISTS metrics(ns TEXT NOT NULL, name TEXT NOT NULL, dim TEXT NOT NULL, dims TEXT NOT NULL, updated INTEGER NOT NULL, PRIMARY KEY(ns, name, dim)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS history(id INTEGER PRIMARY KEY AUTOINCREMENT, alarm TEXT NOT NULL, kind TEXT NOT NULL, ts INTEGER NOT NULL, type TEXT NOT NULL, summary TEXT NOT NULL, data TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS history_alarm ON history(alarm, ts);
        """;

    public const int MaxMetricData = 1000;
    public const int MaxValues = 150;
    public const int MaxDimensions = 30;
    public const int MaxDatapoints = 1440;
    public const int MaxQueries = 500;
    public const int MaxDashboardBytes = 102_400;
    public const int MaxTags = 50;
    public const int MaxActions = 5;
    public const long PastLimitMs = 14L * 86_400_000;
    public const long FutureLimitMs = 2L * 3_600_000;
    public const long RetentionMs = 455L * 86_400_000;
    public const long ListWindowMs = 14L * 86_400_000;
    public const long HistoryMs = 30L * 86_400_000;
    public const double MaxValue = 1.174271e108;
    public const double MinValue = 8.515920e-109;

    public static readonly HashSet<string> Units = new(StringComparer.Ordinal)
    {
        "Seconds", "Microseconds", "Milliseconds", "Bytes", "Kilobytes", "Megabytes", "Gigabytes", "Terabytes", "Bits", "Kilobits", "Megabits", "Gigabits", "Terabits",
        "Percent", "Count", "Bytes/Second", "Kilobytes/Second", "Megabytes/Second", "Gigabytes/Second", "Terabytes/Second", "Bits/Second", "Kilobits/Second",
        "Megabits/Second", "Gigabits/Second", "Terabits/Second", "Count/Second", "None",
    };

    public static readonly HashSet<string> Statistics = new(StringComparer.Ordinal) { "SampleCount", "Average", "Sum", "Minimum", "Maximum" };
    public static readonly HashSet<string> Comparisons = new(StringComparer.Ordinal) { "GreaterThanOrEqualToThreshold", "GreaterThanThreshold", "LessThanThreshold", "LessThanOrEqualToThreshold" };
    public static readonly HashSet<string> Missing = new(StringComparer.Ordinal) { "breaching", "notBreaching", "ignore", "missing" };
}

/// <summary>Reads request members and raises the error codes CloudWatch uses. Numbers and times arrive in several forms.</summary>
internal static class Cw
{
    public static AwsException Invalid(string message) => new("InvalidParameterValue", message);
    public static AwsException Combination(string message) => new("InvalidParameterCombination", message);
    public static AwsException Missing(string name) => new("MissingParameter", $"The parameter {name} is required.");
    public static AwsException NotFound(string message) => new("ResourceNotFound", message, 404);
    public static AwsException Limit(string message) => new("LimitExceeded", message);
    public static AwsException BadToken() => new("InvalidNextToken", "The next token is not valid.");

    /// <summary>Text, also accepting a number or flag the Query protocol delivered as text.</summary>
    public static string? Str(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var v) && v is JsonValue value ? value.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => value.GetValue<string>(),
            System.Text.Json.JsonValueKind.Number or System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => value.ToJsonString(),
            _ => null,
        } : null;

    public static string Text(JsonObject o, string name, int min = 1, int max = 255)
    {
        var value = Str(o, name) ?? throw Missing(name);
        if (value.Length < min || value.Length > max) throw Invalid($"The value for parameter {name} must be between {min} and {max} characters long.");
        return value;
    }

    public static double? Num(JsonObject o, string name)
    {
        if (!o.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node.AsDouble() is { } d) return d;
        if (node is JsonValue v && v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        throw Invalid($"The value for parameter {name} must be a number.");
    }

    public static int? Int(JsonObject o, string name, int min, int max)
    {
        if (Num(o, name) is not { } d) return null;
        if (d != Math.Floor(d) || d < min || d > max) throw Invalid($"The value for parameter {name} must be between {min} and {max}.");
        return (int)d;
    }

    public static bool? Flag(JsonObject o, string name)
    {
        if (!o.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node is JsonValue v && v.GetValueKind() is System.Text.Json.JsonValueKind.True) return true;
        if (node is JsonValue f && f.GetValueKind() is System.Text.Json.JsonValueKind.False) return false;
        return Str(o, name) switch { "true" => true, "false" => false, _ => throw Invalid($"The value for parameter {name} must be true or false.") };
    }

    /// <summary>A time in milliseconds: epoch seconds (JSON, CBOR) or an ISO 8601 text (Query).</summary>
    public static long? Time(JsonObject o, string name)
    {
        if (!o.TryGetPropertyValue(name, out var node) || node is null) return null;
        if (node.AsDouble() is { } seconds) return (long)Math.Round(seconds * 1000);
        if (node is JsonValue v && v.TryGetValue<string>(out var text))
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var epoch)) return (long)Math.Round(epoch * 1000);
            if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed)) return parsed.ToUnixTimeMilliseconds();
        }
        throw new AwsException("InvalidParameterValue", $"The parameter {name} must be a valid timestamp.");
    }

    public static List<string> Strings(JsonObject o, string name)
    {
        var list = new List<string>();
        if (o.Array(name) is not { } a) return list;
        foreach (var n in a) list.Add(n is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw Invalid($"The parameter {name} must hold text."));
        return list;
    }

    public static double Seconds(long ms) => Math.Round(ms / 1000d, 3);

    public static string Iso(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string Canonical(IReadOnlyDictionary<string, string> dims) =>
        string.Join('\u0002', dims.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + '\u0001' + p.Value));

    public static Dictionary<string, string> Parse(string canonical)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (canonical.Length == 0) return map;
        foreach (var part in canonical.Split('\u0002'))
        {
            var i = part.IndexOf('\u0001');
            map[part[..i]] = part[(i + 1)..];
        }
        return map;
    }

    public static Dictionary<string, string> Dimensions(JsonObject o, string member = "Dimensions")
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (o.Array(member) is not { } list) return map;
        if (list.Count > CwLimits.MaxDimensions) throw Invalid($"The parameter {member} must not have more than {CwLimits.MaxDimensions} members.");
        foreach (var node in list)
        {
            var d = node as JsonObject ?? throw Invalid("A dimension must be an object.");
            var name = Text(d, "Name");
            var value = Text(d, "Value");
            if (name.StartsWith(':') || !name.All(ch => ch is >= ' ' and <= '~')) throw Invalid($"The dimension name {name} is not valid.");
            if (!map.TryAdd(name, value)) throw Invalid($"The dimension name {name} is repeated.");
        }
        return map;
    }

    public static JsonArray DimensionArray(IReadOnlyDictionary<string, string> dims) =>
        new(dims.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (JsonNode)new JsonObject { ["Name"] = p.Key, ["Value"] = p.Value }).ToArray());

    public static JsonArray StringArray(IEnumerable<string> items) => new(items.Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());

    /// <summary>Pages a sorted list with the last key of the previous page as the token.</summary>
    public static List<T> Page<T>(IEnumerable<T> sorted, Func<T, string> key, string? token, int limit, out string? next)
    {
        var rest = token is null ? sorted : sorted.Where(i => string.CompareOrdinal(key(i), token) > 0);
        var list = rest.Take(limit + 1).ToList();
        next = null;
        if (list.Count > limit) { list.RemoveAt(limit); next = key(list[^1]); }
        return list;
    }

    public static string Token(string key) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(key));

    public static string Untoken(string? token)
    {
        if (token is null) return "";
        try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(token)); }
        catch (FormatException) { throw BadToken(); }
    }
}
