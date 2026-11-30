using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Logs;

public sealed record LogGroupInfo(string Name, int? Retention, long Bytes, string Arn);
public sealed record LogStreamInfo(string Name, DateTimeOffset? LastEvent, long Bytes);
public sealed record LogEntry(DateTimeOffset Time, string Stream, string Message);

/// <summary>Log group, stream and event calls against the engine. No drawing in here.</summary>
public sealed class LogsOps(EngineClient client)
{
    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("logs", "Logs_20140328." + action, body, "1.1");

    private static DateTimeOffset? Millis(JsonNode? n) => n is not null && long.TryParse(n.ToString(), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;

    public async Task<List<LogGroupInfo>> GroupsAsync()
    {
        var response = await Call("DescribeLogGroups", new JsonObject());
        return (response["logGroups"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(g => new LogGroupInfo(g["logGroupName"]?.ToString() ?? "", g["retentionInDays"] is { } r && int.TryParse(r.ToString(), out var d) ? d : null, g["storedBytes"] is { } b && long.TryParse(b.ToString(), out var n) ? n : 0, g["arn"]?.ToString() ?? ""))
            .OrderBy(g => g.Name, StringComparer.Ordinal).ToList();
    }

    public Task CreateGroupAsync(string name) => Call("CreateLogGroup", new JsonObject { ["logGroupName"] = name });
    public Task DeleteGroupAsync(string name) => Call("DeleteLogGroup", new JsonObject { ["logGroupName"] = name });

    public async Task<List<LogStreamInfo>> StreamsAsync(string group)
    {
        var response = await Call("DescribeLogStreams", new JsonObject { ["logGroupName"] = group });
        return (response["logStreams"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(s => new LogStreamInfo(s["logStreamName"]?.ToString() ?? "", Millis(s["lastEventTimestamp"]), s["storedBytes"] is { } b && long.TryParse(b.ToString(), out var n) ? n : 0))
            .OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>Writes one event, creating the stream when it does not exist yet.</summary>
    public async Task WriteAsync(string group, string stream, string message)
    {
        try { await Call("CreateLogStream", new JsonObject { ["logGroupName"] = group, ["logStreamName"] = stream }); }
        catch (EngineException e) when (e.Code.Contains("ResourceAlreadyExists", StringComparison.Ordinal)) { }
        await Call("PutLogEvents", new JsonObject
        {
            ["logGroupName"] = group, ["logStreamName"] = stream,
            ["logEvents"] = new JsonArray(new JsonObject { ["timestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["message"] = message }),
        });
    }

    public async Task<List<LogEntry>> EventsAsync(string group, string? pattern, int limit = 200)
    {
        var body = new JsonObject { ["logGroupName"] = group, ["limit"] = limit };
        if (!string.IsNullOrWhiteSpace(pattern)) body["filterPattern"] = pattern;
        var response = await Call("FilterLogEvents", body);
        return (response["events"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(e => new LogEntry(Millis(e["timestamp"]) ?? default, e["logStreamName"]?.ToString() ?? "", e["message"]?.ToString()?.TrimEnd() ?? ""))
            .OrderByDescending(e => e.Time).ToList();
    }
}
