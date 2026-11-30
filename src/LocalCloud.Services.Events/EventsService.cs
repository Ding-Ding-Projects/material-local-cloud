using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Events;

/// <summary>EventBridge: buses, rules with event patterns and schedules, targets, event delivery with retries and dead letters, archives and replays.</summary>
public sealed partial class EventsService : IAwsService, IBackgroundWork, IEventSink
{
    private const string NamePattern = @"^[\.\-_A-Za-z0-9]+$";
    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonObject>> _ops;
    private readonly ConcurrentDictionary<string, EventPattern> _patterns = new(StringComparer.Ordinal);
    private readonly ConcurrentBag<Task> _background = new();
    private readonly SemaphoreSlim _delivering = new(1, 1);
    private readonly AsyncLocal<int> _hops = new();

    public EventsService(EngineServices engine)
    {
        _engine = engine;
        engine.Share<IEventSink>(this);
        engine.Targets.Register("events", DeliverToBusAsync);
        _ops = new(StringComparer.Ordinal)
        {
            ["CreateEventBus"] = CreateEventBus,
            ["DeleteEventBus"] = DeleteEventBus,
            ["DescribeEventBus"] = DescribeEventBus,
            ["ListEventBuses"] = ListEventBuses,
            ["UpdateEventBus"] = UpdateEventBus,
            ["PutPermission"] = PutPermission,
            ["RemovePermission"] = RemovePermission,
            ["PutRule"] = PutRule,
            ["DeleteRule"] = DeleteRule,
            ["DescribeRule"] = DescribeRule,
            ["ListRules"] = ListRules,
            ["EnableRule"] = EnableRule,
            ["DisableRule"] = DisableRule,
            ["PutTargets"] = PutTargets,
            ["RemoveTargets"] = RemoveTargets,
            ["ListTargetsByRule"] = ListTargetsByRule,
            ["ListRuleNamesByTarget"] = ListRuleNamesByTarget,
            ["TestEventPattern"] = TestEventPattern,
            ["PutEvents"] = PutEvents,
            ["CreateArchive"] = CreateArchive,
            ["DescribeArchive"] = DescribeArchive,
            ["ListArchives"] = ListArchives,
            ["UpdateArchive"] = UpdateArchive,
            ["DeleteArchive"] = DeleteArchive,
            ["StartReplay"] = StartReplay,
            ["DescribeReplay"] = DescribeReplay,
            ["ListReplays"] = ListReplays,
            ["CancelReplay"] = CancelReplay,
            ["TagResource"] = TagResource,
            ["UntagResource"] = UntagResource,
            ["ListTagsForResource"] = ListTagsForResource,
        };
    }

    public string Name => "events";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Json];
    public IReadOnlyList<string> Targets { get; } = ["AWSEvents"];
    public string XmlNamespace => "";
    public IReadOnlyCollection<string> Operations => _ops.Keys;

    public Task HandleAsync(AwsContext c)
    {
        if (!_ops.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("events", c.Operation);
        return c.WriteJsonAsync(handler(c));
    }

    // ---- shared helpers ----------------------------------------------------------------------------------------------

    private static ServiceStore Db(AwsContext c) => c.Store(EventsLimits.Schema);
    private ServiceStore Db(string account, string region) => _engine.Stores.Get(account, region, "events", EventsLimits.Schema);
    private static string BusArn(string account, string region, string bus) => $"arn:aws:events:{region}:{account}:event-bus/{bus}";
    private static string RuleArn(string account, string region, string bus, string rule) => bus == "default" ? $"arn:aws:events:{region}:{account}:rule/{rule}" : $"arn:aws:events:{region}:{account}:rule/{bus}/{rule}";
    private static string ArchiveArn(string account, string region, string name) => $"arn:aws:events:{region}:{account}:archive/{name}";
    private static string ReplayArn(string account, string region, string name) => $"arn:aws:events:{region}:{account}:replay/{name}";
    private static string RuleKey(string bus, string rule) => bus + "\n" + rule;

    private EventPattern Compile(string pattern)
    {
        if (_patterns.TryGetValue(pattern, out var found)) return found;
        var parsed = EventPattern.Parse(pattern);
        if (_patterns.Count > 500) _patterns.Clear();
        return _patterns[pattern] = parsed;
    }

    /// <summary>Reads EventBusName or EventSourceArn style members holding a bus name or an ARN. Only this account and region are served.</summary>
    private static string BusOf(AwsContext c, JsonObject j, string member = "EventBusName") => BusFrom(c, j.Text(member));

    private static string BusFrom(AwsContext c, string? value)
    {
        if (value is null) return "default";
        if (value.StartsWith("arn:", StringComparison.Ordinal))
        {
            var parts = value.Split(':', 6);
            if (parts.Length < 6 || parts[2] != "events" || !parts[5].StartsWith("event-bus/", StringComparison.Ordinal)) throw Req.Invalid($"{value} is not an event bus ARN.");
            if (parts[4] != c.AccountId || parts[3] != c.Region) throw AwsException.NotBuilt("events", "event buses of another account or region");
            value = parts[5]["event-bus/".Length..];
        }
        if (value.Length is < 1 or > 256 || !System.Text.RegularExpressions.Regex.IsMatch(value, NamePattern)) throw Req.Invalid($"Event bus name {value} is not valid.");
        return value;
    }

    private static BusDoc LoadBus(ServiceStore.Session s, string name) =>
        name == "default" ? s.Get<BusDoc>("bus", name) ?? new BusDoc { Name = "default", Description = "" } : s.Get<BusDoc>("bus", name) ?? throw Req.Missing($"Event bus {name} does not exist.");

    // ---- buses -------------------------------------------------------------------------------------------------------

    private JsonObject CreateEventBus(AwsContext c)
    {
        var j = c.Json;
        var name = Req.Text(j, "Name", 1, 256, NamePattern);
        if (name == "default" || name.StartsWith("aws.", StringComparison.Ordinal)) throw Req.Invalid("Event bus names cannot be default or start with aws.");
        c.Authorize("events:CreateEventBus", BusArn(c.AccountId, c.Region, name));
        if (j.Text("EventSourceName") is not null) throw AwsException.NotBuilt("events", "partner event sources");
        if (j.Text("KmsKeyIdentifier") is not null) throw AwsException.NotBuilt("events", "event bus encryption keys");
        var dead = DeadLetter(j);
        var now = c.Now.ToUnixTimeMilliseconds();
        var doc = new BusDoc { Name = name, Description = Req.Optional(j, "Description", 0, 512) ?? "", Created = now, Modified = now, DeadLetterArn = dead, Tags = Req.Tags(j) };
        Db(c).Write(s =>
        {
            if (s.Get<BusDoc>("bus", name) is not null) throw Req.Exists($"Event bus {name} already exists.");
            s.Put("bus", name, doc);
        });
        return new JsonObject { ["EventBusArn"] = BusArn(c.AccountId, c.Region, name), ["Description"] = doc.Description };
    }

    private static string? DeadLetter(JsonObject j)
    {
        if (j.Object("DeadLetterConfig") is not { } d) return null;
        var arn = d.Text("Arn");
        if (arn is not null && !arn.StartsWith("arn:aws:sqs:", StringComparison.Ordinal)) throw Req.Invalid("A dead-letter queue must be an SQS queue ARN.");
        return arn;
    }

    private JsonObject DeleteEventBus(AwsContext c)
    {
        var name = Req.Text(c.Json, "Name", 1, 256, NamePattern);
        c.Authorize("events:DeleteEventBus", BusArn(c.AccountId, c.Region, name));
        if (name == "default") throw Req.Invalid("Cannot delete event bus default.");
        Db(c).Write(s =>
        {
            LoadBus(s, name);
            foreach (var r in s.List<RuleDoc>("rule", name + "\n"))
            {
                foreach (var t in s.List<TargetDoc>("target", RuleKey(name, r.Name) + "\n")) s.Delete("target", RuleKey(name, r.Name) + "\n" + t.Id);
                s.Run("DELETE FROM outbox WHERE rule_arn=$a", ("$a", RuleArn(c.AccountId, c.Region, name, r.Name)));
                s.Delete("rule", RuleKey(name, r.Name));
            }
            s.Delete("bus", name);
        });
        return new JsonObject();
    }

    private static JsonObject DescribeBusDoc(AwsContext c, BusDoc b)
    {
        var o = new JsonObject { ["Name"] = b.Name, ["Arn"] = BusArn(c.AccountId, c.Region, b.Name) };
        if (b.Description.Length > 0) o["Description"] = b.Description;
        if (b.Policy is not null) o["Policy"] = b.Policy;
        if (b.DeadLetterArn is not null) o["DeadLetterConfig"] = new JsonObject { ["Arn"] = b.DeadLetterArn };
        if (b.Created > 0) { o["CreationTime"] = Req.Seconds(b.Created); o["LastModifiedTime"] = Req.Seconds(b.Modified); }
        return o;
    }

    private JsonObject DescribeEventBus(AwsContext c)
    {
        var name = BusOf(c, c.Json, "Name");
        c.Authorize("events:DescribeEventBus", BusArn(c.AccountId, c.Region, name));
        return DescribeBusDoc(c, Db(c).Read(s => LoadBus(s, name)));
    }

    private JsonObject ListEventBuses(AwsContext c)
    {
        c.Authorize("events:ListEventBuses", "*");
        var prefix = Req.Optional(c.Json, "NamePrefix", 1, 256);
        var limit = Req.Int(c.Json, "Limit", 1, 100) ?? 100;
        var token = c.Json.Text("NextToken");
        var all = Db(c).Read(s => s.List<BusDoc>("bus"));
        var def = all.FirstOrDefault(b => b.Name == "default") ?? new BusDoc { Name = "default" };
        var list = all.Where(b => b.Name != "default").Append(def).Where(b => prefix is null || b.Name.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(b => b.Name, StringComparer.Ordinal);
        var page = Req.Page(list, b => b.Name, token, limit, out var next);
        var result = new JsonObject { ["EventBuses"] = new JsonArray(page.Select(b => (JsonNode)DescribeBusDoc(c, b)).ToArray()) };
        if (next is not null) result["NextToken"] = next;
        return result;
    }

    private JsonObject UpdateEventBus(AwsContext c)
    {
        var name = BusOf(c, c.Json, "Name");
        c.Authorize("events:UpdateEventBus", BusArn(c.AccountId, c.Region, name));
        if (c.Json.Text("KmsKeyIdentifier") is not null) throw AwsException.NotBuilt("events", "event bus encryption keys");
        var now = c.Now.ToUnixTimeMilliseconds();
        BusDoc doc = null!;
        Db(c).Write(s =>
        {
            doc = LoadBus(s, name);
            if (c.Json.ContainsKey("Description")) doc.Description = Req.Optional(c.Json, "Description", 0, 512) ?? "";
            if (c.Json.ContainsKey("DeadLetterConfig")) doc.DeadLetterArn = DeadLetter(c.Json);
            doc.Modified = now;
            if (doc.Created == 0) doc.Created = now;
            s.Put("bus", name, doc);
        });
        var result = new JsonObject { ["Arn"] = BusArn(c.AccountId, c.Region, name), ["Name"] = name };
        if (doc.Description.Length > 0) result["Description"] = doc.Description;
        return result;
    }

    // ---- resource policy ---------------------------------------------------------------------------------------------

    private JsonObject PutPermission(AwsContext c)
    {
        var j = c.Json;
        var bus = BusOf(c, j);
        c.Authorize("events:PutPermission", BusArn(c.AccountId, c.Region, bus));
        var now = c.Now.ToUnixTimeMilliseconds();
        Db(c).Write(s =>
        {
            var doc = LoadBus(s, bus);
            if (j.Text("Policy") is { } whole)
            {
                Policy.Parse("bus", whole);
                doc.Policy = whole;
            }
            else
            {
                var action = j.Text("Action") ?? "events:PutEvents";
                if (!action.StartsWith("events:", StringComparison.Ordinal)) throw Req.Invalid("Action must be an events action.");
                var principal = Req.Text(j, "Principal", 1, 12);
                var sid = Req.Text(j, "StatementId", 1, 64, @"^[a-zA-Z0-9-_]+$");
                var policy = doc.Policy is null ? new JsonObject { ["Version"] = "2012-10-17", ["Statement"] = new JsonArray() } : (JsonObject)JsonNode.Parse(doc.Policy)!;
                var statements = (JsonArray)policy["Statement"]!;
                if (statements.Any(x => (string?)x?["Sid"] == sid)) throw Req.Exists($"Statement already exists for sid {sid}.");
                var statement = new JsonObject
                {
                    ["Sid"] = sid, ["Effect"] = "Allow", ["Action"] = action, ["Resource"] = BusArn(c.AccountId, c.Region, bus),
                    ["Principal"] = principal == "*" ? "*" : new JsonObject { ["AWS"] = $"arn:aws:iam::{principal}:root" },
                };
                if (j.Object("Condition") is { } cond)
                    statement["Condition"] = new JsonObject { [Req.Text(cond, "Type")] = new JsonObject { [Req.Text(cond, "Key")] = Req.Text(cond, "Value") } };
                statements.Add(statement);
                doc.Policy = policy.ToJsonString(Wire.Options);
            }
            doc.Modified = now;
            if (doc.Created == 0) doc.Created = now;
            s.Put("bus", bus, doc);
        });
        return new JsonObject();
    }

    private JsonObject RemovePermission(AwsContext c)
    {
        var j = c.Json;
        var bus = BusOf(c, j);
        c.Authorize("events:RemovePermission", BusArn(c.AccountId, c.Region, bus));
        var all = j.Flag("RemoveAllPermissions") ?? false;
        var sid = all ? null : Req.Text(j, "StatementId", 1, 64);
        Db(c).Write(s =>
        {
            var doc = LoadBus(s, bus);
            if (all) doc.Policy = null;
            else
            {
                var policy = doc.Policy is null ? null : (JsonObject)JsonNode.Parse(doc.Policy)!;
                var statements = policy?["Statement"] as JsonArray;
                var hit = statements?.FirstOrDefault(x => (string?)x?["Sid"] == sid);
                if (hit is null) throw Req.Missing("Statement with the provided id does not exist.");
                statements!.Remove(hit);
                doc.Policy = statements.Count == 0 ? null : policy!.ToJsonString(Wire.Options);
            }
            s.Put("bus", bus, doc);
        });
        return new JsonObject();
    }

    // ---- tags and pattern test ---------------------------------------------------------------------------------------

    private (string Kind, string Key, string Bus, string Name) ResourceOf(AwsContext c, string arn)
    {
        var parts = arn.Split(':', 6);
        if (parts.Length < 6 || parts[2] != "events" || parts[4] != c.AccountId || parts[3] != c.Region) throw Req.Missing($"The resource {arn} does not exist.");
        var path = parts[5].Split('/');
        return path[0] switch
        {
            "event-bus" when path.Length == 2 => ("bus", path[1], path[1], path[1]),
            "rule" when path.Length == 2 => ("rule", RuleKey("default", path[1]), "default", path[1]),
            "rule" when path.Length == 3 => ("rule", RuleKey(path[1], path[2]), path[1], path[2]),
            _ => throw Req.Missing($"The resource {arn} does not exist."),
        };
    }

    private JsonObject WithTags(AwsContext c, JsonObject j, string action, Func<Dictionary<string, string>, Dictionary<string, string>?> change)
    {
        var arn = Req.Text(j, "ResourceARN", 1, 1600);
        c.Authorize(action, arn);
        var (kind, key, _, _) = ResourceOf(c, arn);
        Dictionary<string, string>? seen = null;
        Db(c).Write(s =>
        {
            if (kind == "bus")
            {
                var b = LoadBus(s, key);
                if (change(b.Tags) is { } t) { b.Tags = t; s.Put("bus", key, b); }
                seen = b.Tags;
            }
            else
            {
                var r = s.Get<RuleDoc>("rule", key) ?? throw Req.Missing($"Rule does not exist for {arn}.");
                if (change(r.Tags) is { } t) { r.Tags = t; s.Put("rule", key, r); }
                seen = r.Tags;
            }
        });
        return new JsonObject { ["Tags"] = Req.TagArray(seen ?? []) };
    }

    private JsonObject TagResource(AwsContext c)
    {
        var added = Req.Tags(c.Json);
        WithTags(c, c.Json, "events:TagResource", tags => { foreach (var (k, v) in added) tags[k] = v; if (tags.Count > 50) throw Req.Limit("A resource can have at most 50 tags."); return tags; });
        return new JsonObject();
    }

    private JsonObject UntagResource(AwsContext c)
    {
        var keys = Req.Strings(c.Json, "TagKeys");
        WithTags(c, c.Json, "events:UntagResource", tags => { foreach (var k in keys) tags.Remove(k); return tags; });
        return new JsonObject();
    }

    private JsonObject ListTagsForResource(AwsContext c) => WithTags(c, c.Json, "events:ListTagsForResource", _ => null);

    private JsonObject TestEventPattern(AwsContext c)
    {
        c.Authorize("events:TestEventPattern", "*");
        var pattern = Compile(Req.Text(c.Json, "EventPattern", 1, 4096));
        var text = Req.Text(c.Json, "Event", 1, 262_144);
        JsonNode? node;
        try { node = JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { throw Req.Invalid("Parameter Event is not valid. Reason: Event must be valid JSON."); }
        if (node is not JsonObject envelope) throw Req.Invalid("Parameter Event is not valid. Reason: Event must be a JSON object.");
        foreach (var field in new[] { "id", "account", "source", "time", "region", "resources", "detail-type" })
            if (!envelope.ContainsKey(field)) throw Req.Invalid($"Parameter Event is not valid. Reason: Missing required field {field}.");
        return new JsonObject { ["Result"] = pattern.Matches(envelope) };
    }

    // ---- loops -------------------------------------------------------------------------------------------------------

    /// <summary>Fires due schedules, delivers due events and advances replays on the engine clock.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try { Sweep(); }
                catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One pass of everything that depends on time. Tests call it after moving the engine clock.</summary>
    public void Sweep()
    {
        FireSchedules();
        ProcessReplays();
        Deliver();
        ExpireArchives();
    }

    /// <summary>Waits for deliveries started by recent events. Used by tests.</summary>
    public async Task DrainAsync()
    {
        while (_background.TryTake(out var task))
        {
            try { await task; }
            catch (Exception e) when (e is AwsException or HttpRequestException or InvalidOperationException) { }
        }
    }
}
