using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Logs;

public sealed record LogGroupInfo(string Name, int? Retention, long Bytes, string Arn, DateTimeOffset Created, string KmsKey)
{
    public override string ToString() => $"{Name}|{Retention}|{Bytes}|{KmsKey}";
}

public sealed record LogStreamInfo(string Name, DateTimeOffset? First, DateTimeOffset? LastEvent, long Bytes)
{
    public override string ToString() => $"{Name}|{LastEvent}|{Bytes}";
}

public sealed record LogEntry(DateTimeOffset Time, string Stream, string Message, string Id = "");
public sealed record MetricFilterInfo(string Name, string Pattern, string Metric, string Namespace, string Value);
public sealed record SubscriptionInfo(string Name, string Pattern, string Destination, string Role);
public sealed record QueryOutcome(string Id, string Status, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string>> Rows, double Matched, double Scanned);

/// <summary>Log group, stream, event, filter and Insights calls against the engine. No drawing in here.</summary>
public sealed class LogsOps(EngineClient client)
{
    public static readonly int[] RetentionDays = [1, 3, 5, 7, 14, 30, 60, 90, 120, 150, 180, 365, 400, 545, 731, 1096, 1827, 2192, 2557, 2922, 3288, 3653];
    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("logs", "Logs_20140328." + action, body, "1.1");

    private static DateTimeOffset? Millis(JsonNode? n) => n is not null && long.TryParse(n.ToString(), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
    private static long Long(JsonNode? n) => n is not null && long.TryParse(n.ToString(), out var v) ? v : 0;

    // ---- groups ---------------------------------------------------------------------------------------------

    public async Task<List<LogGroupInfo>> GroupsAsync(string? prefix = null)
    {
        var all = new List<LogGroupInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["limit"] = 50 };
            if (!string.IsNullOrEmpty(prefix)) request["logGroupNamePrefix"] = prefix;
            if (token is not null) request["nextToken"] = token;
            var response = await Call("DescribeLogGroups", request);
            all.AddRange((response["logGroups"] as JsonArray ?? []).OfType<JsonObject>().Select(g => new LogGroupInfo(g["logGroupName"]?.ToString() ?? "", g["retentionInDays"] is { } r && int.TryParse(r.ToString(), out var d) ? d : null,
                Long(g["storedBytes"]), g["arn"]?.ToString() ?? "", Millis(g["creationTime"]) ?? default, g["kmsKeyId"]?.ToString() ?? "")));
            token = response["nextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token));
        return all.OrderBy(g => g.Name, StringComparer.Ordinal).ToList();
    }

    public Task CreateGroupAsync(string name, IEnumerable<(string Key, string Value)>? tags = null, string? kmsKey = null)
    {
        var request = new JsonObject { ["logGroupName"] = name };
        var list = (tags ?? []).Where(t => t.Key.Trim().Length > 0).ToList();
        if (list.Count > 0) { var o = new JsonObject(); foreach (var (k, v) in list) o[k.Trim()] = v; request["tags"] = o; }
        if (!string.IsNullOrWhiteSpace(kmsKey)) request["kmsKeyId"] = kmsKey;
        return Call("CreateLogGroup", request);
    }

    public Task DeleteGroupAsync(string name) => Call("DeleteLogGroup", new JsonObject { ["logGroupName"] = name });
    public Task SetRetentionAsync(string name, int? days) => days is { } d ? Call("PutRetentionPolicy", new JsonObject { ["logGroupName"] = name, ["retentionInDays"] = d }) : Call("DeleteRetentionPolicy", new JsonObject { ["logGroupName"] = name });

    public async Task<Dictionary<string, string>> TagsAsync(string group)
    {
        var response = await Call("ListTagsLogGroup", new JsonObject { ["logGroupName"] = group });
        return (response["tags"] as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "", StringComparer.Ordinal);
    }

    public async Task SetTagsAsync(string group, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var current = await TagsAsync(group);
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Keys.Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0) await Call("UntagLogGroup", new JsonObject { ["logGroupName"] = group, ["tags"] = new JsonArray(remove.Select(k => (JsonNode?)k).ToArray()) });
        if (keep.Count > 0) { var o = new JsonObject(); foreach (var (k, v) in keep) o[k] = v; await Call("TagLogGroup", new JsonObject { ["logGroupName"] = group, ["tags"] = o }); }
    }

    // ---- streams and events ---------------------------------------------------------------------------------

    public async Task<List<LogStreamInfo>> StreamsAsync(string group)
    {
        var all = new List<LogStreamInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["logGroupName"] = group, ["limit"] = 50 };
            if (token is not null) request["nextToken"] = token;
            var response = await Call("DescribeLogStreams", request);
            all.AddRange((response["logStreams"] as JsonArray ?? []).OfType<JsonObject>().Select(s => new LogStreamInfo(s["logStreamName"]?.ToString() ?? "", Millis(s["firstEventTimestamp"]), Millis(s["lastEventTimestamp"]), Long(s["storedBytes"]))));
            token = response["nextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token));
        return all.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    public Task CreateStreamAsync(string group, string stream) => Call("CreateLogStream", new JsonObject { ["logGroupName"] = group, ["logStreamName"] = stream });
    public Task DeleteStreamAsync(string group, string stream) => Call("DeleteLogStream", new JsonObject { ["logGroupName"] = group, ["logStreamName"] = stream });

    /// <summary>Writes events, creating the stream when it does not exist yet.</summary>
    public async Task WriteAsync(string group, string stream, params string[] messages)
    {
        try { await CreateStreamAsync(group, stream); }
        catch (EngineException e) when (e.Code.Contains("ResourceAlreadyExists", StringComparison.Ordinal)) { }
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await Call("PutLogEvents", new JsonObject
        {
            ["logGroupName"] = group, ["logStreamName"] = stream,
            ["logEvents"] = new JsonArray(messages.Select((m, i) => (JsonNode?)new JsonObject { ["timestamp"] = now + i, ["message"] = m }).ToArray()),
        });
    }

    /// <summary>Events from a group, oldest first, with an optional filter pattern, stream and time range.</summary>
    public async Task<List<LogEntry>> EventsAsync(string group, string? pattern = null, DateTimeOffset? from = null, DateTimeOffset? to = null, string? stream = null, int limit = 500)
    {
        var all = new List<LogEntry>();
        string? token = null;
        do
        {
            var body = new JsonObject { ["logGroupName"] = group, ["limit"] = Math.Min(1000, limit - all.Count) };
            if (!string.IsNullOrWhiteSpace(pattern)) body["filterPattern"] = pattern;
            if (!string.IsNullOrWhiteSpace(stream)) body["logStreamNames"] = new JsonArray(stream);
            if (from is { } f) body["startTime"] = f.ToUnixTimeMilliseconds();
            if (to is { } t) body["endTime"] = t.ToUnixTimeMilliseconds();
            if (token is not null) body["nextToken"] = token;
            var response = await Call("FilterLogEvents", body);
            all.AddRange((response["events"] as JsonArray ?? []).OfType<JsonObject>().Select(e => new LogEntry(Millis(e["timestamp"]) ?? default, e["logStreamName"]?.ToString() ?? "", e["message"]?.ToString()?.TrimEnd() ?? "", e["eventId"]?.ToString() ?? "")));
            token = response["nextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token) && all.Count < limit);
        return all.OrderBy(e => e.Time).ThenBy(e => e.Id, StringComparer.Ordinal).ToList();
    }

    // ---- metric and subscription filters --------------------------------------------------------------------

    public async Task<List<MetricFilterInfo>> MetricFiltersAsync(string group)
    {
        var response = await Call("DescribeMetricFilters", new JsonObject { ["logGroupName"] = group });
        return (response["metricFilters"] as JsonArray ?? []).OfType<JsonObject>().Select(f =>
        {
            var t = (f["metricTransformations"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
            return new MetricFilterInfo(f["filterName"]?.ToString() ?? "", f["filterPattern"]?.ToString() ?? "", t?["metricName"]?.ToString() ?? "", t?["metricNamespace"]?.ToString() ?? "", t?["metricValue"]?.ToString() ?? "1");
        }).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
    }

    public Task PutMetricFilterAsync(string group, MetricFilterInfo f) => Call("PutMetricFilter", new JsonObject
    {
        ["logGroupName"] = group, ["filterName"] = f.Name, ["filterPattern"] = f.Pattern,
        ["metricTransformations"] = new JsonArray(new JsonObject { ["metricName"] = f.Metric, ["metricNamespace"] = f.Namespace, ["metricValue"] = f.Value }),
    });

    public Task DeleteMetricFilterAsync(string group, string name) => Call("DeleteMetricFilter", new JsonObject { ["logGroupName"] = group, ["filterName"] = name });

    /// <summary>The number of sample lines a pattern matches, and which lines they are.</summary>
    public async Task<List<int>> TestPatternAsync(string pattern, IReadOnlyList<string> lines)
    {
        var response = await Call("TestMetricFilter", new JsonObject { ["filterPattern"] = pattern, ["logEventMessages"] = new JsonArray(lines.Select(l => (JsonNode?)l).ToArray()) });
        return (response["matches"] as JsonArray ?? []).OfType<JsonObject>().Select(m => int.TryParse(m["eventNumber"]?.ToString(), out var n) ? n : 0).ToList();
    }

    public async Task<List<SubscriptionInfo>> SubscriptionsAsync(string group)
    {
        var response = await Call("DescribeSubscriptionFilters", new JsonObject { ["logGroupName"] = group });
        return (response["subscriptionFilters"] as JsonArray ?? []).OfType<JsonObject>().Select(f => new SubscriptionInfo(f["filterName"]?.ToString() ?? "", f["filterPattern"]?.ToString() ?? "", f["destinationArn"]?.ToString() ?? "", f["roleArn"]?.ToString() ?? "")).OrderBy(f => f.Name, StringComparer.Ordinal).ToList();
    }

    public Task PutSubscriptionAsync(string group, SubscriptionInfo f)
    {
        var body = new JsonObject { ["logGroupName"] = group, ["filterName"] = f.Name, ["filterPattern"] = f.Pattern, ["destinationArn"] = f.Destination };
        if (f.Role.Length > 0) body["roleArn"] = f.Role;
        return Call("PutSubscriptionFilter", body);
    }

    public Task DeleteSubscriptionAsync(string group, string name) => Call("DeleteSubscriptionFilter", new JsonObject { ["logGroupName"] = group, ["filterName"] = name });

    // ---- Insights -------------------------------------------------------------------------------------------

    public async Task<QueryOutcome> QueryAsync(IReadOnlyList<string> groups, string query, DateTimeOffset from, DateTimeOffset to, int waitSeconds = 20)
    {
        var started = await Call("StartQuery", new JsonObject
        {
            ["logGroupNames"] = new JsonArray(groups.Select(g => (JsonNode?)g).ToArray()), ["queryString"] = query, ["startTime"] = from.ToUnixTimeSeconds(), ["endTime"] = to.ToUnixTimeSeconds(), ["limit"] = 1000,
        });
        var id = started["queryId"]?.ToString() ?? "";
        var end = DateTime.UtcNow.AddSeconds(waitSeconds);
        while (true)
        {
            var r = await Call("GetQueryResults", new JsonObject { ["queryId"] = id });
            var status = r["status"]?.ToString() ?? "";
            if (status is "Complete" or "Failed" or "Cancelled" or "Timeout" || DateTime.UtcNow > end)
            {
                var rows = (r["results"] as JsonArray ?? []).Select(row => (row as JsonArray ?? []).OfType<JsonObject>().ToList()).ToList();
                var columns = rows.SelectMany(row => row.Select(c => c["field"]?.ToString() ?? "")).Where(c => c.Length > 0 && c != "@ptr").Distinct().ToList();
                var table = rows.Select(row => (IReadOnlyList<string>)columns.Select(c => row.FirstOrDefault(x => x["field"]?.ToString() == c)?["value"]?.ToString() ?? "").ToList()).ToList();
                var stats = r["statistics"] as JsonObject;
                return new QueryOutcome(id, status, columns, table, double.TryParse(stats?["recordsMatched"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var m) ? m : 0, double.TryParse(stats?["recordsScanned"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0);
            }
            await Task.Delay(200);
        }
    }

    public Task StopQueryAsync(string id) => Call("StopQuery", new JsonObject { ["queryId"] = id });

    // ---- export ---------------------------------------------------------------------------------------------

    public static string ToText(IEnumerable<LogEntry> entries) => string.Join(Environment.NewLine, entries.Select(e => $"{e.Time.ToUniversalTime():yyyy-MM-dd HH:mm:ss.fff}\t{e.Stream}\t{e.Message.ReplaceLineEndings(" ")}"));

    public static string ToJson(IEnumerable<LogEntry> entries) =>
        new JsonArray(entries.Select(e => (JsonNode?)new JsonObject { ["timestamp"] = e.Time.ToUnixTimeMilliseconds(), ["logStreamName"] = e.Stream, ["message"] = e.Message }).ToArray()).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    public static string ToCsv(IEnumerable<LogEntry> entries)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var b = new StringBuilder("timestamp,logStreamName,message\r\n");
        foreach (var e in entries) b.Append(e.Time.ToUnixTimeMilliseconds()).Append(',').Append(Q(e.Stream)).Append(',').Append(Q(e.Message)).Append("\r\n");
        return b.ToString();
    }

    public static string TableToCsv(IReadOnlyList<string> columns, IReadOnlyList<IReadOnlyList<string>> rows)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        return string.Join("\r\n", rows.Select(r => string.Join(',', r.Select(Q))).Prepend(string.Join(',', columns.Select(Q)))) + "\r\n";
    }
}
