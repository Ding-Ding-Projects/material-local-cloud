using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;
using LocalCloud.Schedules;

namespace LocalCloud.Services.Events;

public sealed partial class EventsService
{
    private static RuleDoc LoadRule(ServiceStore.Session s, string bus, string name) =>
        s.Get<RuleDoc>("rule", RuleKey(bus, name)) ?? throw Req.Missing($"Rule {name} does not exist on EventBus {bus}.");

    private static JsonObject DescribeRuleDoc(AwsContext c, RuleDoc r)
    {
        var o = new JsonObject
        {
            ["Name"] = r.Name, ["Arn"] = RuleArn(c.AccountId, c.Region, r.Bus, r.Name), ["State"] = r.State, ["EventBusName"] = r.Bus,
        };
        if (r.Pattern is not null) o["EventPattern"] = r.Pattern;
        if (r.Schedule is not null) o["ScheduleExpression"] = r.Schedule;
        if (r.Description.Length > 0) o["Description"] = r.Description;
        if (r.RoleArn is not null) o["RoleArn"] = r.RoleArn;
        return o;
    }

    // ---- rules -------------------------------------------------------------------------------------------------------

    private JsonObject PutRule(AwsContext c)
    {
        var j = c.Json;
        var name = Req.Text(j, "Name", 1, 64, NamePattern);
        var bus = BusOf(c, j);
        var arn = RuleArn(c.AccountId, c.Region, bus, name);
        c.Authorize("events:PutRule", arn);
        var pattern = Req.Optional(j, "EventPattern", 1, 4096);
        var schedule = Req.Optional(j, "ScheduleExpression", 1, 256);
        if (pattern is null && schedule is null) throw Req.Invalid("Parameter(s) EventPattern or ScheduleExpression must be specified.");
        if (pattern is not null && schedule is not null) throw Req.Invalid("Parameter(s) EventPattern and ScheduleExpression cannot both be specified.");
        if (pattern is not null) Compile(pattern);
        ScheduleExpression? parsed = null;
        if (schedule is not null)
        {
            if (bus != "default") throw Req.Invalid("ScheduleExpression is supported only on the default event bus.");
            parsed = Schedule.Parse(schedule);
        }
        var state = j.Text("State") ?? "ENABLED";
        if (state is not ("ENABLED" or "DISABLED")) throw state == "ENABLED_WITH_ALL_CLOUDTRAIL_MANAGEMENT_EVENTS" ? AwsException.NotBuilt("events", state) : Req.Invalid("State must be ENABLED or DISABLED.");
        var now = c.Now;
        var tags = Req.Tags(j);
        var role = Req.Optional(j, "RoleArn", 1, 1600);
        var description = Req.Optional(j, "Description", 0, 512) ?? "";
        Db(c).Write(s =>
        {
            LoadBus(s, bus);
            var old = s.Get<RuleDoc>("rule", RuleKey(bus, name));
            if (old is null && s.List<RuleDoc>("rule", bus + "\n").Count >= EventsLimits.MaxRules) throw Req.Limit($"You've reached the limit of {EventsLimits.MaxRules} rules per event bus.");
            var rule = new RuleDoc { Bus = bus, Name = name, Pattern = pattern, Schedule = schedule, State = state, Description = description, RoleArn = role, Created = old?.Created ?? now.ToUnixTimeMilliseconds(), Tags = old is null ? tags : Req.Tags(j, old.Tags) };
            if (parsed is not null && state == "ENABLED")
                rule.NextRun = old is not null && old.Schedule == schedule && old.State == "ENABLED" ? old.NextRun : parsed.Next(now)?.ToUnixTimeMilliseconds() ?? 0;
            s.Put("rule", RuleKey(bus, name), rule);
        });
        return new JsonObject { ["RuleArn"] = arn };
    }

    private JsonObject DeleteRule(AwsContext c)
    {
        var j = c.Json;
        var name = Req.Text(j, "Name", 1, 64, NamePattern);
        var bus = BusOf(c, j);
        c.Authorize("events:DeleteRule", RuleArn(c.AccountId, c.Region, bus, name));
        var force = j.Flag("Force") ?? false;
        Db(c).Write(s =>
        {
            LoadRule(s, bus, name);
            var targets = s.List<TargetDoc>("target", RuleKey(bus, name) + "\n");
            if (targets.Count > 0 && !force) throw Req.Invalid("Rule can't be deleted since it has targets.");
            foreach (var t in targets) s.Delete("target", RuleKey(bus, name) + "\n" + t.Id);
            s.Run("DELETE FROM outbox WHERE rule_arn=$a", ("$a", RuleArn(c.AccountId, c.Region, bus, name)));
            s.Delete("rule", RuleKey(bus, name));
        });
        return new JsonObject();
    }

    private JsonObject DescribeRule(AwsContext c)
    {
        var name = Req.Text(c.Json, "Name", 1, 64, NamePattern);
        var bus = BusOf(c, c.Json);
        c.Authorize("events:DescribeRule", RuleArn(c.AccountId, c.Region, bus, name));
        var rule = Db(c).Read(s => LoadRule(s, bus, name));
        var o = DescribeRuleDoc(c, rule);
        o["CreatedBy"] = c.AccountId;
        return o;
    }

    private JsonObject ListRules(AwsContext c)
    {
        var j = c.Json;
        var bus = BusOf(c, j);
        c.Authorize("events:ListRules", $"arn:aws:events:{c.Region}:{c.AccountId}:rule/" + (bus == "default" ? "*" : bus + "/*"));
        var prefix = Req.Optional(j, "NamePrefix", 1, 64);
        var limit = Req.Int(j, "Limit", 1, 100) ?? 100;
        var token = j.Text("NextToken");
        var rules = Db(c).Read(s => { LoadBus(s, bus); return s.List<RuleDoc>("rule", bus + "\n"); });
        var filtered = rules.Where(r => prefix is null || r.Name.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(r => r.Name, StringComparer.Ordinal);
        var page = Req.Page(filtered, r => r.Name, token, limit, out var next);
        var result = new JsonObject { ["Rules"] = new JsonArray(page.Select(r => (JsonNode)DescribeRuleDoc(c, r)).ToArray()) };
        if (next is not null) result["NextToken"] = next;
        return result;
    }

    private JsonObject EnableRule(AwsContext c) => Toggle(c, "ENABLED");

    private JsonObject DisableRule(AwsContext c) => Toggle(c, "DISABLED");

    private JsonObject Toggle(AwsContext c, string state)
    {
        var name = Req.Text(c.Json, "Name", 1, 64, NamePattern);
        var bus = BusOf(c, c.Json);
        c.Authorize(state == "ENABLED" ? "events:EnableRule" : "events:DisableRule", RuleArn(c.AccountId, c.Region, bus, name));
        var now = c.Now;
        Db(c).Write(s =>
        {
            var rule = LoadRule(s, bus, name);
            if (rule.State != state && rule.Schedule is not null) rule.NextRun = state == "ENABLED" ? Schedule.Parse(rule.Schedule).Next(now)?.ToUnixTimeMilliseconds() ?? 0 : 0;
            rule.State = state;
            s.Put("rule", RuleKey(bus, name), rule);
        });
        return new JsonObject();
    }

    // ---- targets -----------------------------------------------------------------------------------------------------

    private static TargetDoc ReadTarget(JsonObject t)
    {
        var target = new TargetDoc
        {
            Id = Req.Text(t, "Id", 1, 64, NamePattern), Arn = Req.Text(t, "Arn", 1, 1600), RoleArn = Req.Optional(t, "RoleArn", 1, 1600),
        };
        if (!target.Arn.StartsWith("arn:", StringComparison.Ordinal)) throw Req.Invalid($"Parameter {target.Arn} is not valid. Reason: Provided Arn is not in correct format.");
        foreach (var unsupported in new[] { "KinesisParameters", "EcsParameters", "BatchParameters", "HttpParameters", "RunCommandParameters", "RedshiftDataParameters", "SageMakerPipelineParameters", "AppSyncParameters" })
            if (t.ContainsKey(unsupported) && t[unsupported] is not null) throw AwsException.NotBuilt("events", "target parameter " + unsupported);
        var input = Req.Optional(t, "Input", 1, 8192);
        var path = Req.Optional(t, "InputPath", 1, 256);
        var transformer = t.Object("InputTransformer");
        if ((input is not null ? 1 : 0) + (path is not null ? 1 : 0) + (transformer is not null ? 1 : 0) > 1) throw Req.Invalid("Only one of Input, InputPath and InputTransformer can be specified.");
        if (input is not null)
        {
            try { using var _ = JsonDocument.Parse(input); }
            catch (JsonException) { throw Req.Invalid("Invalid JSON in Input."); }
            target.Input = input;
        }
        if (path is not null)
        {
            if (!TargetInput.ValidPath(path)) throw Req.Invalid($"Invalid InputPath {path}.");
            target.InputPath = path;
        }
        if (transformer is not null)
        {
            var paths = new Dictionary<string, string>(StringComparer.Ordinal);
            if (transformer.Object("InputPathsMap") is { } map)
                foreach (var (k, v) in map) paths[k] = v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : throw Req.Invalid("InputPathsMap must map names to paths.");
            var template = Req.Text(transformer, "InputTemplate", 1, 8192);
            TargetInput.CheckTransformer(paths, template);
            target.TransformerPaths = paths;
            target.TransformerTemplate = template;
        }
        if (t.Object("DeadLetterConfig") is { } dead && dead.Text("Arn") is { } arn)
        {
            if (!arn.StartsWith("arn:aws:sqs:", StringComparison.Ordinal)) throw Req.Invalid("A dead-letter queue must be an SQS queue ARN.");
            target.DeadLetterArn = arn;
        }
        if (t.Object("RetryPolicy") is { } retry)
        {
            target.MaxAttempts = Req.Int(retry, "MaximumRetryAttempts", 0, 185);
            target.MaxAge = Req.Int(retry, "MaximumEventAgeInSeconds", 60, 86_400);
        }
        if (t.Object("SqsParameters") is { } sqs) target.GroupId = Req.Optional(sqs, "MessageGroupId", 1, 128);
        return target;
    }

    private static JsonObject DescribeTarget(TargetDoc t)
    {
        var o = new JsonObject { ["Id"] = t.Id, ["Arn"] = t.Arn };
        if (t.RoleArn is not null) o["RoleArn"] = t.RoleArn;
        if (t.Input is not null) o["Input"] = t.Input;
        if (t.InputPath is not null) o["InputPath"] = t.InputPath;
        if (t.TransformerTemplate is not null)
            o["InputTransformer"] = new JsonObject
            {
                ["InputPathsMap"] = new JsonObject(t.TransformerPaths.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))),
                ["InputTemplate"] = t.TransformerTemplate,
            };
        if (t.DeadLetterArn is not null) o["DeadLetterConfig"] = new JsonObject { ["Arn"] = t.DeadLetterArn };
        if (t.MaxAttempts is not null || t.MaxAge is not null)
        {
            var retry = new JsonObject();
            if (t.MaxAttempts is { } a) retry["MaximumRetryAttempts"] = a;
            if (t.MaxAge is { } age) retry["MaximumEventAgeInSeconds"] = age;
            o["RetryPolicy"] = retry;
        }
        if (t.GroupId is not null) o["SqsParameters"] = new JsonObject { ["MessageGroupId"] = t.GroupId };
        return o;
    }

    private JsonObject PutTargets(AwsContext c)
    {
        var j = c.Json;
        var rule = Req.Text(j, "Rule", 1, 64, NamePattern);
        var bus = BusOf(c, j);
        c.Authorize("events:PutTargets", RuleArn(c.AccountId, c.Region, bus, rule));
        var list = j.Array("Targets") ?? throw Req.Invalid("Parameter Targets is required.");
        if (list.Count is 0 or > 10) throw Req.Invalid("Targets must hold between 1 and 10 entries.");
        var targets = list.Select(n => ReadTarget(n as JsonObject ?? throw Req.Invalid("A target must be an object."))).ToList();
        if (targets.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() != targets.Count) throw Req.Invalid("Target ids must be unique within one request.");
        Db(c).Write(s =>
        {
            LoadRule(s, bus, rule);
            var existing = s.List<TargetDoc>("target", RuleKey(bus, rule) + "\n").Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            if (existing.Union(targets.Select(t => t.Id)).Count() > EventsLimits.MaxTargets) throw Req.Limit("The requested resource exceeds the maximum number allowed.");
            foreach (var t in targets) s.Put("target", RuleKey(bus, rule) + "\n" + t.Id, t);
        });
        return new JsonObject { ["FailedEntryCount"] = 0, ["FailedEntries"] = new JsonArray() };
    }

    private JsonObject RemoveTargets(AwsContext c)
    {
        var j = c.Json;
        var rule = Req.Text(j, "Rule", 1, 64, NamePattern);
        var bus = BusOf(c, j);
        c.Authorize("events:RemoveTargets", RuleArn(c.AccountId, c.Region, bus, rule));
        var ids = Req.Strings(j, "Ids");
        if (ids.Count is 0 or > 100) throw Req.Invalid("Ids must hold between 1 and 100 entries.");
        Db(c).Write(s =>
        {
            LoadRule(s, bus, rule);
            foreach (var id in ids) s.Delete("target", RuleKey(bus, rule) + "\n" + id);
        });
        return new JsonObject { ["FailedEntryCount"] = 0, ["FailedEntries"] = new JsonArray() };
    }

    private JsonObject ListTargetsByRule(AwsContext c)
    {
        var j = c.Json;
        var rule = Req.Text(j, "Rule", 1, 64, NamePattern);
        var bus = BusOf(c, j);
        c.Authorize("events:ListTargetsByRule", RuleArn(c.AccountId, c.Region, bus, rule));
        var limit = Req.Int(j, "Limit", 1, 100) ?? 100;
        var targets = Db(c).Read(s => { LoadRule(s, bus, rule); return s.List<TargetDoc>("target", RuleKey(bus, rule) + "\n"); });
        var page = Req.Page(targets.OrderBy(t => t.Id, StringComparer.Ordinal), t => t.Id, j.Text("NextToken"), limit, out var next);
        var result = new JsonObject { ["Targets"] = new JsonArray(page.Select(t => (JsonNode)DescribeTarget(t)).ToArray()) };
        if (next is not null) result["NextToken"] = next;
        return result;
    }

    private JsonObject ListRuleNamesByTarget(AwsContext c)
    {
        var j = c.Json;
        var arn = Req.Text(j, "TargetArn", 1, 1600);
        var bus = BusOf(c, j);
        c.Authorize("events:ListRuleNamesByTarget", $"arn:aws:events:{c.Region}:{c.AccountId}:rule/" + (bus == "default" ? "*" : bus + "/*"));
        var limit = Req.Int(j, "Limit", 1, 100) ?? 100;
        var names = Db(c).Read(s => s.List<RuleDoc>("rule", bus + "\n").Where(r => s.List<TargetDoc>("target", RuleKey(bus, r.Name) + "\n").Any(t => t.Arn == arn)).Select(r => r.Name).OrderBy(n => n, StringComparer.Ordinal).ToList());
        var page = Req.Page(names, n => n, j.Text("NextToken"), limit, out var next);
        var result = new JsonObject { ["RuleNames"] = new JsonArray(page.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()) };
        if (next is not null) result["NextToken"] = next;
        return result;
    }
}
