using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Logs;

internal sealed class GroupDoc
{
    public string Name { get; set; } = "";
    public long Created { get; set; }
    public int? Retention { get; set; }
    public string? KmsKeyId { get; set; }
    public string Class { get; set; } = "STANDARD";
    public Dictionary<string, string> Tags { get; set; } = new();
}

internal sealed class StreamDoc
{
    public string Group { get; set; } = "";
    public string Name { get; set; } = "";
    public long Created { get; set; }
    public long? First { get; set; }
    public long? Last { get; set; }
    public long? LastIngested { get; set; }
    public long NextSeq { get; set; } = 1;
    public long Bytes { get; set; }
}

internal sealed class TransformationDoc
{
    public string MetricName { get; set; } = "";
    public string MetricNamespace { get; set; } = "";
    public string MetricValue { get; set; } = "";
    public double? DefaultValue { get; set; }
    public Dictionary<string, string> Dimensions { get; set; } = new();
    public string? Unit { get; set; }
}

internal sealed class MetricFilterDoc
{
    public string Group { get; set; } = "";
    public string Name { get; set; } = "";
    public string Pattern { get; set; } = "";
    public long Created { get; set; }
    public List<TransformationDoc> Transformations { get; set; } = [];
}

internal sealed class SubscriptionDoc
{
    public string Group { get; set; } = "";
    public string Name { get; set; } = "";
    public string Pattern { get; set; } = "";
    public string Destination { get; set; } = "";
    public string? RoleArn { get; set; }
    public string Distribution { get; set; } = "ByLogStream";
    public long Created { get; set; }
}

internal sealed class QueryDoc
{
    public string Id { get; set; } = "";
    public string Query { get; set; } = "";
    public List<string> Groups { get; set; } = [];
    public long Start { get; set; }
    public long End { get; set; }
    public long Created { get; set; }
    public string Status { get; set; } = "Complete";
    public List<List<string[]>> Results { get; set; } = [];
    public long Matched { get; set; }
    public long Scanned { get; set; }
    public long Bytes { get; set; }
}

internal static class LogsLimits
{
    public const string Schema = """
        CREATE TABLE IF NOT EXISTS events(grp TEXT NOT NULL, stream TEXT NOT NULL, seq INTEGER NOT NULL, ts INTEGER NOT NULL, ingested INTEGER NOT NULL, message TEXT NOT NULL, PRIMARY KEY(grp,stream,seq)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS events_by_time ON events(grp, ts, stream, seq);
        """;

    public const int MaxEventsPerBatch = 10_000;
    public const int MaxBatchBytes = 1_048_576;
    public const int MaxEventBytes = 262_144;
    public const int EventOverhead = 26;
    public const long TooOldMs = 14L * 86_400_000;
    public const long TooNewMs = 2L * 3_600_000;
    public const long MaxBatchSpanMs = 24L * 3_600_000;
    public const int MaxResponseBytes = 1_048_576;
    public const int MaxMetricFilters = 100;
    public const int MaxSubscriptionFilters = 2;
    public const int MaxTags = 50;
    public const int MaxQueryRecords = 500_000;

    public static readonly HashSet<int> RetentionDays = [1, 3, 5, 7, 14, 30, 60, 90, 120, 150, 180, 365, 400, 545, 731, 1096, 1827, 2192, 2557, 2922, 3288, 3653];
    public static readonly HashSet<string> Units = ["Seconds", "Microseconds", "Milliseconds", "Bytes", "Kilobytes", "Megabytes", "Gigabytes", "Terabytes", "Bits", "Kilobits", "Megabits", "Gigabits", "Terabits", "Percent", "Count", "Bytes/Second", "Kilobytes/Second", "Megabytes/Second", "Gigabytes/Second", "Terabytes/Second", "Bits/Second", "Kilobits/Second", "Megabits/Second", "Gigabits/Second", "Terabits/Second", "Count/Second", "None"];
}

/// <summary>Reads request members and raises the error codes CloudWatch Logs uses.</summary>
internal static class Req
{
    public static AwsException Invalid(string message) => new("InvalidParameterException", message);
    public static AwsException Missing(string message) => new("ResourceNotFoundException", message);
    public static AwsException Exists(string message) => new("ResourceAlreadyExistsException", message);
    public static AwsException Limit(string message) => new("LimitExceededException", message);

    public static string Text(JsonObject o, string name, int min = 1, int max = int.MaxValue)
    {
        var value = o.Text(name) ?? throw Invalid($"{name} is required.");
        if (value.Length < min || value.Length > max) throw Invalid($"{name} must be between {min} and {max} characters.");
        return value;
    }

    public static string? Optional(JsonObject o, string name, int max = int.MaxValue)
    {
        var value = o.Text(name);
        if (value is not null && value.Length > max) throw Invalid($"{name} is too long.");
        return value;
    }

    public static int Int(JsonObject o, string name, int min, int max, int fallback)
    {
        if (!o.TryGetPropertyValue(name, out var node) || node is null) return fallback;
        var value = node.AsDouble() ?? throw Invalid($"{name} must be a number.");
        if (value < min || value > max || value != Math.Floor(value)) throw Invalid($"{name} must be between {min} and {max}.");
        return (int)value;
    }

    public static long? Long(JsonObject o, string name, long min = 0)
    {
        if (!o.TryGetPropertyValue(name, out var node) || node is null) return null;
        var value = node.AsDouble() ?? throw Invalid($"{name} must be a number.");
        if (value < min || value > 9.2e18) throw Invalid($"{name} is out of range.");
        return (long)value;
    }

    public static string Time(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
}
