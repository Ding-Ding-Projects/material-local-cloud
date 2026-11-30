using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Events;

public sealed record BusInfo(string Name, string Arn, string Description, string Policy, DateTimeOffset Created)
{
    public override string ToString() => $"{Name}|{Description}|{Policy}";
}

public sealed record RuleInfo(string Name, string Bus, string Arn, string State, string Pattern, string Schedule, string Description)
{
    public override string ToString() => $"{Bus}|{Name}|{State}|{Pattern}|{Schedule}";
    public string Id => Bus + "/" + Name;
}

public sealed record TargetInfo(string Id, string Arn, string Input, string InputPath, string Template, IReadOnlyDictionary<string, string> Paths, string DeadLetter, int? MaxAttempts, string GroupId);
public sealed record ArchiveInfo(string Name, string Source, string State, int Retention, long Events, long Bytes, DateTimeOffset Created)
{
    public override string ToString() => $"{Name}|{State}|{Events}|{Bytes}";
}

public sealed record ReplayInfo(string Name, string Archive, string State, DateTimeOffset Start, DateTimeOffset End, DateTimeOffset? Last, string Reason)
{
    public override string ToString() => $"{Name}|{State}|{Last}";
}

public sealed record PutResult(string? EventId, string? Error);

/// <summary>Event bus, rule, target, archive and replay calls against the engine. No drawing in here.</summary>
public sealed class EventsOps(EngineClient client)
{
    public const string SampleEvent = """
        {
          "version": "0",
          "id": "6a7e8feb-b491-4cf7-a9f1-bf3703467718",
          "detail-type": "Order Placed",
          "source": "shop.orders",
          "account": "000000000000",
          "time": "2026-11-30T10:00:00Z",
          "region": "us-east-1",
          "resources": ["arn:aws:shop:::order/1"],
          "detail": { "state": "Paid", "amount": 42.5, "customer": { "name": "Ann", "tier": "gold" }, "tags": ["a", "b"] }
        }
        """;

    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("events", "AWSEvents." + action, body, "1.1");

    private static DateTimeOffset Seconds(JsonNode? n) => n is not null && double.TryParse(n.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(s * 1000)) : default;
    private static double Epoch(DateTimeOffset t) => t.ToUnixTimeMilliseconds() / 1000d;
    private static long Long(JsonNode? n) => n is not null && long.TryParse(n.ToString(), out var v) ? v : 0;

    // ---- buses ----------------------------------------------------------------------------------------------

    public async Task<List<BusInfo>> BusesAsync()
    {
        var all = new List<BusInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["Limit"] = 100 };
            if (token is not null) request["NextToken"] = token;
            var response = await Call("ListEventBuses", request);
            all.AddRange((response["EventBuses"] as JsonArray ?? []).OfType<JsonObject>().Select(b => new BusInfo(b["Name"]?.ToString() ?? "", b["Arn"]?.ToString() ?? "", b["Description"]?.ToString() ?? "", b["Policy"]?.ToString() ?? "", Seconds(b["CreationTime"]))));
            token = response["NextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token));
        return all.OrderBy(b => b.Name == "default" ? "" : b.Name, StringComparer.Ordinal).ToList();
    }

    public Task CreateBusAsync(string name, string description, IEnumerable<(string Key, string Value)> tags)
    {
        var request = new JsonObject { ["Name"] = name };
        if (description.Length > 0) request["Description"] = description;
        var list = tags.Where(t => t.Key.Trim().Length > 0).Select(t => (JsonNode)new JsonObject { ["Key"] = t.Key.Trim(), ["Value"] = t.Value }).ToArray();
        if (list.Length > 0) request["Tags"] = new JsonArray(list);
        return Call("CreateEventBus", request);
    }

    public Task DeleteBusAsync(string name) => Call("DeleteEventBus", new JsonObject { ["Name"] = name });

    public Task AllowAsync(string bus, string statementId, string principal) =>
        Call("PutPermission", new JsonObject { ["EventBusName"] = bus, ["StatementId"] = statementId, ["Principal"] = principal, ["Action"] = "events:PutEvents" });

    public Task RevokeAsync(string bus, string statementId) => Call("RemovePermission", new JsonObject { ["EventBusName"] = bus, ["StatementId"] = statementId });

    public async Task<PutResult> PutEventAsync(string bus, string source, string type, string detail)
    {
        var response = await Call("PutEvents", new JsonObject { ["Entries"] = new JsonArray(new JsonObject { ["EventBusName"] = bus, ["Source"] = source, ["DetailType"] = type, ["Detail"] = detail }) });
        var entry = (response["Entries"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault();
        return entry?["ErrorCode"] is { } code ? new PutResult(null, code + ": " + entry["ErrorMessage"]) : new PutResult(entry?["EventId"]?.ToString(), null);
    }

    public async Task<bool> TestAsync(string pattern, string eventJson) => (await Call("TestEventPattern", new JsonObject { ["EventPattern"] = pattern, ["Event"] = eventJson }))["Result"]?.ToString() == "true";

    // ---- rules and targets ----------------------------------------------------------------------------------

    public async Task<List<RuleInfo>> RulesAsync(string bus)
    {
        var all = new List<RuleInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["EventBusName"] = bus, ["Limit"] = 100 };
            if (token is not null) request["NextToken"] = token;
            var response = await Call("ListRules", request);
            all.AddRange((response["Rules"] as JsonArray ?? []).OfType<JsonObject>().Select(r => new RuleInfo(r["Name"]?.ToString() ?? "", bus, r["Arn"]?.ToString() ?? "", r["State"]?.ToString() ?? "", r["EventPattern"]?.ToString() ?? "", r["ScheduleExpression"]?.ToString() ?? "", r["Description"]?.ToString() ?? "")));
            token = response["NextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token));
        return all.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    public Task PutRuleAsync(string bus, string name, string? pattern, string? schedule, bool enabled, string description)
    {
        var request = new JsonObject { ["Name"] = name, ["EventBusName"] = bus, ["State"] = enabled ? "ENABLED" : "DISABLED" };
        if (!string.IsNullOrWhiteSpace(pattern)) request["EventPattern"] = pattern;
        if (!string.IsNullOrWhiteSpace(schedule)) request["ScheduleExpression"] = schedule;
        if (description.Length > 0) request["Description"] = description;
        return Call("PutRule", request);
    }

    public Task ToggleRuleAsync(string bus, string name, bool enabled) => Call(enabled ? "EnableRule" : "DisableRule", new JsonObject { ["Name"] = name, ["EventBusName"] = bus });
    public Task DeleteRuleAsync(string bus, string name) => Call("DeleteRule", new JsonObject { ["Name"] = name, ["EventBusName"] = bus, ["Force"] = true });

    public async Task<List<TargetInfo>> TargetsAsync(string bus, string rule)
    {
        var response = await Call("ListTargetsByRule", new JsonObject { ["Rule"] = rule, ["EventBusName"] = bus });
        return (response["Targets"] as JsonArray ?? []).OfType<JsonObject>().Select(t =>
        {
            var transformer = t["InputTransformer"] as JsonObject;
            var paths = (transformer?["InputPathsMap"] as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "", StringComparer.Ordinal);
            return new TargetInfo(t["Id"]?.ToString() ?? "", t["Arn"]?.ToString() ?? "", t["Input"]?.ToString() ?? "", t["InputPath"]?.ToString() ?? "", transformer?["InputTemplate"]?.ToString() ?? "", paths,
                (t["DeadLetterConfig"] as JsonObject)?["Arn"]?.ToString() ?? "", int.TryParse((t["RetryPolicy"] as JsonObject)?["MaximumRetryAttempts"]?.ToString(), out var n) ? n : null, (t["SqsParameters"] as JsonObject)?["MessageGroupId"]?.ToString() ?? "");
        }).ToList();
    }

    public Task PutTargetAsync(string bus, string rule, TargetInfo t)
    {
        var target = new JsonObject { ["Id"] = t.Id, ["Arn"] = t.Arn };
        if (t.Input.Length > 0) target["Input"] = t.Input;
        if (t.InputPath.Length > 0) target["InputPath"] = t.InputPath;
        if (t.Template.Length > 0) target["InputTransformer"] = new JsonObject { ["InputPathsMap"] = new JsonObject(t.Paths.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))), ["InputTemplate"] = t.Template };
        if (t.DeadLetter.Length > 0) target["DeadLetterConfig"] = new JsonObject { ["Arn"] = t.DeadLetter };
        if (t.MaxAttempts is { } n) target["RetryPolicy"] = new JsonObject { ["MaximumRetryAttempts"] = n };
        if (t.GroupId.Length > 0) target["SqsParameters"] = new JsonObject { ["MessageGroupId"] = t.GroupId };
        return Call("PutTargets", new JsonObject { ["Rule"] = rule, ["EventBusName"] = bus, ["Targets"] = new JsonArray(target) });
    }

    public Task RemoveTargetAsync(string bus, string rule, string id) => Call("RemoveTargets", new JsonObject { ["Rule"] = rule, ["EventBusName"] = bus, ["Ids"] = new JsonArray((JsonNode)id), ["Force"] = true });

    // ---- archives and replays -------------------------------------------------------------------------------

    public async Task<List<ArchiveInfo>> ArchivesAsync()
    {
        var response = await Call("ListArchives", new JsonObject { ["Limit"] = 100 });
        return (response["Archives"] as JsonArray ?? []).OfType<JsonObject>().Select(a => new ArchiveInfo(a["ArchiveName"]?.ToString() ?? "", a["EventSourceArn"]?.ToString() ?? "", a["State"]?.ToString() ?? "", (int)Long(a["RetentionDays"]), Long(a["EventCount"]), Long(a["SizeBytes"]), Seconds(a["CreationTime"]))).OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
    }

    public Task CreateArchiveAsync(string name, string busArn, string? pattern, int retention)
    {
        var request = new JsonObject { ["ArchiveName"] = name, ["EventSourceArn"] = busArn, ["RetentionDays"] = retention };
        if (!string.IsNullOrWhiteSpace(pattern)) request["EventPattern"] = pattern;
        return Call("CreateArchive", request);
    }

    public Task DeleteArchiveAsync(string name) => Call("DeleteArchive", new JsonObject { ["ArchiveName"] = name });

    public async Task<List<ReplayInfo>> ReplaysAsync()
    {
        var response = await Call("ListReplays", new JsonObject { ["Limit"] = 100 });
        return (response["Replays"] as JsonArray ?? []).OfType<JsonObject>().Select(r => new ReplayInfo(r["ReplayName"]?.ToString() ?? "", (r["EventSourceArn"]?.ToString() ?? "").Split('/')[^1], r["State"]?.ToString() ?? "", Seconds(r["EventStartTime"]), Seconds(r["EventEndTime"]),
            r["EventLastReplayedTime"] is { } last ? Seconds(last) : null, r["StateReason"]?.ToString() ?? "")).OrderByDescending(r => r.Start).ToList();
    }

    public Task StartReplayAsync(string name, string archiveArn, string busArn, DateTimeOffset start, DateTimeOffset end) =>
        Call("StartReplay", new JsonObject { ["ReplayName"] = name, ["EventSourceArn"] = archiveArn, ["Destination"] = new JsonObject { ["Arn"] = busArn }, ["EventStartTime"] = Epoch(start), ["EventEndTime"] = Epoch(end) });

    public Task CancelReplayAsync(string name) => Call("CancelReplay", new JsonObject { ["ReplayName"] = name });
}
