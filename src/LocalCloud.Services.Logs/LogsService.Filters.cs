using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Logs;

public sealed partial class LogsService
{
    // ---- metric filters ----------------------------------------------------------------------------------------------

    private static string CheckFilterName(string name)
    {
        if (name.Length is < 1 or > 512 || name.Contains(':') || name.Contains('*')) throw Req.Invalid("The filter name must be 1 to 512 characters and cannot contain : or *.");
        return name;
    }

    private JsonObject PutMetricFilter(AwsContext c)
    {
        var j = c.Json;
        var group = GroupName(j);
        var name = CheckFilterName(Req.Text(j, "filterName"));
        var patternText = j.Text("filterPattern") ?? throw Req.Invalid("filterPattern is required.");
        var pattern = Compile(patternText);
        var list = j.Array("metricTransformations") ?? throw Req.Invalid("metricTransformations is required.");
        if (list.Count != 1) throw Req.Invalid("metricTransformations must hold exactly one transformation.");
        var t = list[0] as JsonObject ?? throw Req.Invalid("A metric transformation must be an object.");
        var transformation = new TransformationDoc
        {
            MetricName = Req.Text(t, "metricName", 1, 255),
            MetricNamespace = Req.Text(t, "metricNamespace", 1, 255),
            MetricValue = Req.Text(t, "metricValue", 1, 100),
            DefaultValue = t.Double("defaultValue"),
            Unit = t.Text("unit"),
        };
        if (transformation.MetricName.Length == 0 || transformation.MetricNamespace.StartsWith("AWS/", StringComparison.Ordinal)) throw Req.Invalid("The metric namespace is reserved.");
        if (transformation.Unit is not null && !LogsLimits.Units.Contains(transformation.Unit)) throw Req.Invalid($"The unit {transformation.Unit} is not valid.");
        if (!transformation.MetricValue.StartsWith('$') && !double.TryParse(transformation.MetricValue, NumberStyles.Float, CultureInfo.InvariantCulture, out var literal))
            throw Req.Invalid("metricValue must be a number or a $field reference.");
        if (transformation.MetricValue.StartsWith('$') && patternText.Trim().Length > 0 && !patternText.TrimStart().StartsWith('{') && !patternText.TrimStart().StartsWith('['))
            throw Req.Invalid("A $field metricValue needs a JSON or space-delimited pattern.");
        if (t.Object("dimensions") is { } dimensions)
        {
            if (dimensions.Count > 3) throw Req.Invalid("A metric filter can have at most 3 dimensions.");
            foreach (var (k, v) in dimensions)
            {
                var selector = v?.GetValue<string>() ?? "";
                if (k.Length is < 1 or > 255 || !selector.StartsWith('$')) throw Req.Invalid("A dimension needs a name and a $ reference.");
                transformation.Dimensions[k] = selector;
            }
        }
        _ = pattern;
        c.Authorize("logs:PutMetricFilter", GroupArn(c.AccountId, c.Region, group) + ":*");
        Db(c).Write(s =>
        {
            LoadGroup(s, group);
            var existing = s.List<MetricFilterDoc>("mfilter", group + "\n");
            if (existing.All(f => f.Name != name) && existing.Count >= LogsLimits.MaxMetricFilters) throw Req.Limit("The maximum number of metric filters for this log group was reached.");
            var created = existing.FirstOrDefault(f => f.Name == name)?.Created ?? c.Now.ToUnixTimeMilliseconds();
            s.Put("mfilter", Key(group, name), new MetricFilterDoc { Group = group, Name = name, Pattern = patternText, Created = created, Transformations = [transformation] });
        });
        return new JsonObject();
    }

    private JsonObject DescribeMetricFilters(AwsContext c)
    {
        var j = c.Json;
        var group = j.Text("logGroupName") is null && j.Text("logGroupIdentifier") is null ? null : GroupName(j);
        var prefix = Req.Optional(j, "filterNamePrefix", 512);
        var metricName = j.Text("metricName");
        var ns = j.Text("metricNamespace");
        if ((metricName is null) != (ns is null)) throw Req.Invalid("metricName and metricNamespace must be given together.");
        var limit = Req.Int(j, "limit", 1, 50, 50);
        c.Authorize("logs:DescribeMetricFilters", GroupArn(c.AccountId, c.Region, group ?? "*") + ":*");
        var filters = Db(c).Read(s =>
        {
            if (group is not null) LoadGroup(s, group);
            return s.List<MetricFilterDoc>("mfilter", group is null ? "" : group + "\n");
        });
        var sorted = filters.Where(f => (prefix is null || f.Name.StartsWith(prefix, StringComparison.Ordinal))
            && (metricName is null || f.Transformations.Any(t => t.MetricName == metricName && t.MetricNamespace == ns)))
            .OrderBy(f => f.Group, StringComparer.Ordinal).ThenBy(f => f.Name, StringComparer.Ordinal);
        var page = Page(sorted, f => Key(f.Group, f.Name), j.Text("nextToken"), limit, out var next);
        var result = new JsonObject
        {
            ["metricFilters"] = Items(page.Select(f => new JsonObject
            {
                ["filterName"] = f.Name, ["filterPattern"] = f.Pattern, ["creationTime"] = f.Created, ["logGroupName"] = f.Group,
                ["metricTransformations"] = Items(f.Transformations.Select(t =>
                {
                    var o = new JsonObject { ["metricName"] = t.MetricName, ["metricNamespace"] = t.MetricNamespace, ["metricValue"] = t.MetricValue };
                    if (t.DefaultValue is { } d) o["defaultValue"] = d;
                    if (t.Unit is not null) o["unit"] = t.Unit;
                    if (t.Dimensions.Count > 0) o["dimensions"] = new JsonObject(t.Dimensions.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));
                    return o;
                })),
            })),
        };
        if (next is not null) result["nextToken"] = next;
        return result;
    }

    private JsonObject DeleteMetricFilter(AwsContext c)
    {
        var group = GroupName(c.Json);
        var name = CheckFilterName(Req.Text(c.Json, "filterName"));
        c.Authorize("logs:DeleteMetricFilter", GroupArn(c.AccountId, c.Region, group) + ":*");
        Db(c).Write(s =>
        {
            LoadGroup(s, group);
            if (!s.Delete("mfilter", Key(group, name))) throw Req.Missing("The specified metric filter does not exist.");
        });
        return new JsonObject();
    }

    private JsonObject TestMetricFilter(AwsContext c)
    {
        var pattern = Compile(c.Json.Text("filterPattern") ?? throw Req.Invalid("filterPattern is required."));
        var messages = c.Json.Array("logEventMessages") ?? throw Req.Invalid("logEventMessages is required.");
        if (messages.Count is < 1 or > 50) throw Req.Invalid("logEventMessages must hold between 1 and 50 messages.");
        c.Authorize("logs:TestMetricFilter", "*");
        var matches = new JsonArray();
        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i]?.GetValue<string>() ?? throw Req.Invalid("A message must be text.");
            if (pattern.Match(message) is not { } captured) continue;
            matches.Add(new JsonObject
            {
                ["eventNumber"] = i + 1, ["eventMessage"] = message,
                ["extractedValues"] = new JsonObject(captured.Select(p => KeyValuePair.Create("$" + p.Key, (JsonNode?)p.Value))),
            });
        }
        return new JsonObject { ["matches"] = matches };
    }

    private void Emit(string account, string region, string group, string stream, IngestOutcome outcome)
    {
        if (outcome.Accepted.Count == 0) return;
        if (outcome.MetricFilters.Count > 0 && _engine.Shared<IMetricSink>() is { } sink)
        {
            var points = new List<MetricPoint>();
            foreach (var filter in outcome.MetricFilters)
            {
                var pattern = Compile(filter.Pattern);
                foreach (var e in outcome.Accepted)
                {
                    if (pattern.Match(e.Message) is not { } captured) continue;
                    foreach (var t in filter.Transformations)
                    {
                        if (Extract(t.MetricValue, e.Message, captured) is not { } text || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) continue;
                        var dimensions = new Dictionary<string, string>(StringComparer.Ordinal);
                        var complete = true;
                        foreach (var (name, selector) in t.Dimensions)
                        {
                            if (Extract(selector, e.Message, captured) is { } d) dimensions[name] = d; else complete = false;
                        }
                        if (complete) points.Add(new MetricPoint(t.MetricNamespace, t.MetricName, dimensions, value, t.Unit ?? "None", DateTimeOffset.FromUnixTimeMilliseconds(e.Timestamp)));
                    }
                }
            }
            if (points.Count > 0)
            {
                try { sink.Put(account, region, points); }
                catch (AwsException) { }
            }
        }
        foreach (var subscription in outcome.Subscriptions)
        {
            var pattern = Compile(subscription.Pattern);
            var matched = outcome.Accepted.Where(e => pattern.Matches(e.Message)).ToList();
            if (matched.Count == 0) continue;
            var payload = SubscriptionPayload(account, group, stream, subscription.Name, matched);
            var delivery = new TargetDispatcher.Delivery
            {
                TargetArn = subscription.Destination, SourceArn = GroupArn(account, region, group), SourceService = "logs", Payload = payload,
                Caller = Principal.Service("logs", account),
            };
            _deliveries.Add(Task.Run(async () =>
            {
                try { await _engine.Targets.SendAsync(delivery); }
                catch (AwsException) { }
            }));
        }
    }

    private static string SubscriptionPayload(string account, string group, string stream, string filter, List<Accepted> events)
    {
        var body = new JsonObject
        {
            ["messageType"] = "DATA_MESSAGE", ["owner"] = account, ["logGroup"] = group, ["logStream"] = stream,
            ["subscriptionFilters"] = new JsonArray(filter),
            ["logEvents"] = Items(events.Select(e => new JsonObject { ["id"] = EventId(group, stream, e.Seq), ["timestamp"] = e.Timestamp, ["message"] = e.Message })),
        };
        using var packed = new MemoryStream();
        using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(Encoding.UTF8.GetBytes(body.ToJsonString(Wire.Options)));
        return new JsonObject { ["awslogs"] = new JsonObject { ["data"] = Convert.ToBase64String(packed.ToArray()) } }.ToJsonString();
    }

    /// <summary>Reads a $.json.path or $field reference from a message.</summary>
    private static string? Extract(string reference, string message, Dictionary<string, string> captured)
    {
        if (!reference.StartsWith('$')) return reference;
        if (reference.StartsWith("$.", StringComparison.Ordinal) || reference.StartsWith("$[", StringComparison.Ordinal))
        {
            var node = FilterPattern.Select(message, reference).FirstOrDefault(n => n is not null);
            return node is JsonValue v ? (v.GetValueKind() == System.Text.Json.JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString()) : null;
        }
        return captured.GetValueOrDefault(reference[1..]);
    }

    // ---- subscription filters ----------------------------------------------------------------------------------------

    private JsonObject PutSubscriptionFilter(AwsContext c)
    {
        var j = c.Json;
        var group = GroupName(j);
        var name = CheckFilterName(Req.Text(j, "filterName"));
        var patternText = j.Text("filterPattern") ?? throw Req.Invalid("filterPattern is required.");
        Compile(patternText);
        var destination = Req.Text(j, "destinationArn", 1, 2048);
        var parts = destination.Split(':', 7);
        if (parts.Length < 6 || parts[0] != "arn" || parts[2] is not ("lambda" or "kinesis" or "firehose" or "logs"))
            throw Req.Invalid("The destination ARN is not valid.");
        if (parts[2] != "lambda") throw AwsException.NotBuilt("logs", "PutSubscriptionFilter to " + parts[2]);
        var distribution = j.Text("distribution") ?? "ByLogStream";
        if (distribution is not ("Random" or "ByLogStream")) throw Req.Invalid("distribution must be Random or ByLogStream.");
        c.Authorize("logs:PutSubscriptionFilter", GroupArn(c.AccountId, c.Region, group) + ":*");
        Db(c).Write(s =>
        {
            LoadGroup(s, group);
            var existing = s.List<SubscriptionDoc>("sfilter", group + "\n");
            if (existing.All(f => f.Name != name) && existing.Count >= LogsLimits.MaxSubscriptionFilters) throw Req.Limit("The maximum number of subscription filters for this log group was reached.");
            var created = existing.FirstOrDefault(f => f.Name == name)?.Created ?? c.Now.ToUnixTimeMilliseconds();
            s.Put("sfilter", Key(group, name), new SubscriptionDoc { Group = group, Name = name, Pattern = patternText, Destination = destination, RoleArn = j.Text("roleArn"), Distribution = distribution, Created = created });
        });
        return new JsonObject();
    }

    private JsonObject DescribeSubscriptionFilters(AwsContext c)
    {
        var j = c.Json;
        var group = GroupName(j);
        var prefix = Req.Optional(j, "filterNamePrefix", 512);
        var limit = Req.Int(j, "limit", 1, 50, 50);
        c.Authorize("logs:DescribeSubscriptionFilters", GroupArn(c.AccountId, c.Region, group) + ":*");
        var filters = Db(c).Read(s => { LoadGroup(s, group); return s.List<SubscriptionDoc>("sfilter", group + "\n"); });
        var sorted = filters.Where(f => prefix is null || f.Name.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(f => f.Name, StringComparer.Ordinal);
        var page = Page(sorted, f => f.Name, j.Text("nextToken"), limit, out var next);
        var result = new JsonObject
        {
            ["subscriptionFilters"] = Items(page.Select(f =>
            {
                var o = new JsonObject { ["filterName"] = f.Name, ["logGroupName"] = f.Group, ["filterPattern"] = f.Pattern, ["destinationArn"] = f.Destination, ["distribution"] = f.Distribution, ["creationTime"] = f.Created };
                if (f.RoleArn is not null) o["roleArn"] = f.RoleArn;
                return o;
            })),
        };
        if (next is not null) result["nextToken"] = next;
        return result;
    }

    private JsonObject DeleteSubscriptionFilter(AwsContext c)
    {
        var group = GroupName(c.Json);
        var name = CheckFilterName(Req.Text(c.Json, "filterName"));
        c.Authorize("logs:DeleteSubscriptionFilter", GroupArn(c.AccountId, c.Region, group) + ":*");
        Db(c).Write(s =>
        {
            LoadGroup(s, group);
            if (!s.Delete("sfilter", Key(group, name))) throw Req.Missing("The specified subscription filter does not exist.");
        });
        return new JsonObject();
    }

    // ---- tags --------------------------------------------------------------------------------------------------------

    private static Dictionary<string, string> ReadTags(JsonObject? tags, Dictionary<string, string> into)
    {
        if (tags is null) return into;
        foreach (var (k, v) in tags)
        {
            var value = v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.String ? jv.GetValue<string>() : throw Req.Invalid("A tag value must be text.");
            if (k.Length is < 1 or > 128 || value.Length > 256) throw Req.Invalid("A tag key must be 1 to 128 characters and a value at most 256.");
            into[k] = value;
        }
        if (into.Count > LogsLimits.MaxTags) throw Req.Limit("A log group can hold at most 50 tags.");
        return into;
    }

    private JsonObject TagGroup(AwsContext c, string group, string action, Action<GroupDoc> change)
    {
        c.Authorize(action, GroupArn(c.AccountId, c.Region, group) + ":*");
        Db(c).Write(s => { var g = LoadGroup(s, group); change(g); s.Put("group", group, g); });
        return new JsonObject();
    }

    private JsonObject TagLogGroup(AwsContext c)
    {
        var tags = c.Json.Object("tags") ?? throw Req.Invalid("tags is required.");
        return TagGroup(c, GroupName(c.Json), "logs:TagLogGroup", g => ReadTags(tags, g.Tags));
    }

    private JsonObject UntagLogGroup(AwsContext c)
    {
        var keys = c.Json.Array("tags") ?? throw Req.Invalid("tags is required.");
        return TagGroup(c, GroupName(c.Json), "logs:UntagLogGroup", g => { foreach (var k in keys) g.Tags.Remove(k?.GetValue<string>() ?? ""); });
    }

    private JsonObject ListTagsLogGroup(AwsContext c) => ListTags(c, GroupName(c.Json), "logs:ListTagsLogGroup");

    private JsonObject ListTags(AwsContext c, string group, string action)
    {
        c.Authorize(action, GroupArn(c.AccountId, c.Region, group) + ":*");
        var doc = Db(c).Read(s => LoadGroup(s, group));
        return new JsonObject { ["tags"] = new JsonObject(doc.Tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value))) };
    }

    private static string GroupOfResource(JsonObject j) => CheckGroupName(GroupFromArn(Req.Text(j, "resourceArn", 1, 2048)));

    private JsonObject TagResource(AwsContext c)
    {
        var tags = c.Json.Object("tags") ?? throw Req.Invalid("tags is required.");
        return TagGroup(c, GroupOfResource(c.Json), "logs:TagResource", g => ReadTags(tags, g.Tags));
    }

    private JsonObject UntagResource(AwsContext c)
    {
        var keys = c.Json.Array("tagKeys") ?? throw Req.Invalid("tagKeys is required.");
        return TagGroup(c, GroupOfResource(c.Json), "logs:UntagResource", g => { foreach (var k in keys) g.Tags.Remove(k?.GetValue<string>() ?? ""); });
    }

    private JsonObject ListTagsForResource(AwsContext c) => ListTags(c, GroupOfResource(c.Json), "logs:ListTagsForResource");

    // ---- encryption --------------------------------------------------------------------------------------------------

    private static void CheckKey(AwsContext c, string keyId)
    {
        var keys = c.Engine.KeyService ?? throw AwsException.NotBuilt("logs", "encryption of log groups with a key");
        keys.Encrypt(c.Principal, c.AccountId, c.Region, keyId, [0], new Dictionary<string, string>(), out _);
    }

    private JsonObject AssociateKmsKey(AwsContext c)
    {
        var group = GroupName(c.Json);
        var key = Req.Text(c.Json, "kmsKeyId", 1, 256);
        c.Authorize("logs:AssociateKmsKey", GroupArn(c.AccountId, c.Region, group) + ":*");
        CheckKey(c, key);
        Db(c).Write(s => { var g = LoadGroup(s, group); g.KmsKeyId = key; s.Put("group", group, g); });
        return new JsonObject();
    }

    private JsonObject DisassociateKmsKey(AwsContext c)
    {
        var group = GroupName(c.Json);
        c.Authorize("logs:DisassociateKmsKey", GroupArn(c.AccountId, c.Region, group) + ":*");
        Db(c).Write(s => { var g = LoadGroup(s, group); g.KmsKeyId = null; s.Put("group", group, g); });
        return new JsonObject();
    }
}
