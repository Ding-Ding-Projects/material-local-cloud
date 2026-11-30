using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudFormation.Providers;

public sealed class LogGroupProvider : ResourceProvider
{
    public override string Type => "AWS::Logs::LogGroup";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("LogGroupName", false, true), P("RetentionInDays"), P("KmsKeyId"), P("Tags"));

    private static async Task<ProviderResult?> Describe(ProviderContext c, string name)
    {
        var groups = await c.Json("logs", "DescribeLogGroups", new JsonObject { ["logGroupNamePrefix"] = name });
        var group = groups.Array("logGroups")?.OfType<JsonObject>().FirstOrDefault(g => g.Text("logGroupName") == name);
        return group is null ? null : new ProviderResult { Physical = name, Attributes = { ["Arn"] = group.Text("arn") ?? $"arn:aws:logs:{c.Region}:{c.Account}:log-group:{name}:*" } };
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("LogGroupName") ?? c.NameHint;
        var body = new JsonObject { ["logGroupName"] = name };
        if (c.Text("KmsKeyId") is { } key) body["kmsKeyId"] = key;
        if (c.Array("Tags") is { } tags) body["tags"] = TagMap(tags);
        await c.Json("logs", "CreateLogGroup", body);
        if (c.Number("RetentionInDays") is { } days) await c.Json("logs", "PutRetentionPolicy", new JsonObject { ["logGroupName"] = name, ["retentionInDays"] = days });
        return await Describe(c, name) ?? new ProviderResult { Physical = name };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        if (!Same(previous["RetentionInDays"], c.Properties["RetentionInDays"]))
        {
            if (c.Number("RetentionInDays") is { } days) await c.Json("logs", "PutRetentionPolicy", new JsonObject { ["logGroupName"] = physical, ["retentionInDays"] = days });
            else await c.Json("logs", "DeleteRetentionPolicy", new JsonObject { ["logGroupName"] = physical });
        }
        if (!Same(previous["Tags"], c.Properties["Tags"]))
        {
            var removed = Removed(previous.Array("Tags"), c.Array("Tags")).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Key"])).Except((c.Array("Tags") ?? []).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Key"]))).ToList();
            var arn = (await Describe(c, physical))?.Attributes["Arn"] ?? "";
            if (removed.Count > 0) await c.Json("logs", "UntagResource", new JsonObject { ["resourceArn"] = arn, ["tagKeys"] = new JsonArray(removed.Select(r => (JsonNode?)r).ToArray()) });
            if (c.Array("Tags") is { Count: > 0 } tags) await c.Json("logs", "TagResource", new JsonObject { ["resourceArn"] = arn, ["tags"] = TagMap(tags) });
        }
        return await Describe(c, physical) ?? new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("logs", "DeleteLogGroup", new JsonObject { ["logGroupName"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) => await Describe(c, physical);

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var groups = await c.Json("logs", "DescribeLogGroups", new JsonObject { ["logGroupNamePrefix"] = physical });
        var group = groups.Array("logGroups")?.OfType<JsonObject>().FirstOrDefault(g => g.Text("logGroupName") == physical);
        if (group is null) return null;
        var actual = new JsonObject();
        if (properties["RetentionInDays"] is not null) actual["RetentionInDays"] = group["retentionInDays"]?.DeepClone();
        return actual;
    }
}

public sealed class LogStreamProvider : ResourceProvider
{
    public override string Type => "AWS::Logs::LogStream";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("LogGroupName", true, true), P("LogStreamName", false, true));

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("LogStreamName") ?? c.NameHint;
        await c.Json("logs", "CreateLogStream", new JsonObject { ["logGroupName"] = c.Text("LogGroupName"), ["logStreamName"] = name });
        return new ProviderResult { Physical = name };
    }

    public override Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical) => Task.FromResult(new ProviderResult { Physical = physical });

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("logs", "DeleteLogStream", new JsonObject { ["logGroupName"] = Template.Evaluator.Text(properties["LogGroupName"]), ["logStreamName"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var streams = await Absent(() => c.Json("logs", "DescribeLogStreams", new JsonObject { ["logGroupName"] = Template.Evaluator.Text(properties["LogGroupName"]), ["logStreamNamePrefix"] = physical }));
        return streams?.Array("logStreams")?.OfType<JsonObject>().Any(s => s.Text("logStreamName") == physical) == true ? new ProviderResult { Physical = physical } : null;
    }
}

public sealed class MetricFilterProvider : ResourceProvider
{
    public override string Type => "AWS::Logs::MetricFilter";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("LogGroupName", true, true), P("FilterName", false, true), P("FilterPattern", true), P("MetricTransformations", true));

    private static Task Put(ProviderContext c, string name)
    {
        var transformations = new JsonArray();
        foreach (var t in c.Array("MetricTransformations")?.OfType<JsonObject>() ?? [])
        {
            var item = new JsonObject { ["metricName"] = t["MetricName"]?.DeepClone(), ["metricNamespace"] = t["MetricNamespace"]?.DeepClone(), ["metricValue"] = t["MetricValue"]?.DeepClone() };
            if (t["DefaultValue"] is { } d && double.TryParse(Template.Evaluator.Text(d), System.Globalization.CultureInfo.InvariantCulture, out var number)) item["defaultValue"] = number;
            if (t["Unit"] is { } u) item["unit"] = u.DeepClone();
            transformations.Add(item);
        }
        return c.Json("logs", "PutMetricFilter", new JsonObject { ["logGroupName"] = c.Text("LogGroupName"), ["filterName"] = name, ["filterPattern"] = c.Text("FilterPattern") ?? "", ["metricTransformations"] = transformations });
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("FilterName") ?? c.NameHint;
        await Put(c, name);
        return new ProviderResult { Physical = name };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Put(c, physical);
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("logs", "DeleteMetricFilter", new JsonObject { ["logGroupName"] = Template.Evaluator.Text(properties["LogGroupName"]), ["filterName"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var filters = await Absent(() => c.Json("logs", "DescribeMetricFilters", new JsonObject { ["logGroupName"] = Template.Evaluator.Text(properties["LogGroupName"]), ["filterNamePrefix"] = physical }));
        return filters?.Array("metricFilters")?.OfType<JsonObject>().Any(f => f.Text("filterName") == physical) == true ? new ProviderResult { Physical = physical } : null;
    }
}

public sealed class SubscriptionFilterProvider : ResourceProvider
{
    public override string Type => "AWS::Logs::SubscriptionFilter";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("LogGroupName", true, true), P("FilterName", false, true), P("FilterPattern", true), P("DestinationArn", true), P("RoleArn"), P("Distribution"));

    private static Task Put(ProviderContext c, string name)
    {
        var body = new JsonObject { ["logGroupName"] = c.Text("LogGroupName"), ["filterName"] = name, ["filterPattern"] = c.Text("FilterPattern") ?? "", ["destinationArn"] = c.Text("DestinationArn") };
        if (c.Text("RoleArn") is { } role) body["roleArn"] = role;
        if (c.Text("Distribution") is { } distribution) body["distribution"] = distribution;
        return c.Json("logs", "PutSubscriptionFilter", body);
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("FilterName") ?? c.NameHint;
        await Put(c, name);
        return new ProviderResult { Physical = name };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Put(c, physical);
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("logs", "DeleteSubscriptionFilter", new JsonObject { ["logGroupName"] = Template.Evaluator.Text(properties["LogGroupName"]), ["filterName"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var filters = await Absent(() => c.Json("logs", "DescribeSubscriptionFilters", new JsonObject { ["logGroupName"] = Template.Evaluator.Text(properties["LogGroupName"]), ["filterNamePrefix"] = physical }));
        return filters?.Array("subscriptionFilters")?.OfType<JsonObject>().Any(f => f.Text("filterName") == physical) == true ? new ProviderResult { Physical = physical } : null;
    }
}

public sealed class CloudWatchAlarmProvider : ResourceProvider
{
    public override string Type => "AWS::CloudWatch::Alarm";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("AlarmName", false, true), P("ComparisonOperator", true), P("EvaluationPeriods", true), P("MetricName"), P("Namespace"), P("Period"), P("Statistic"), P("Threshold"),
        P("Dimensions"), P("AlarmActions"), P("OKActions"), P("InsufficientDataActions"), P("AlarmDescription"), P("ActionsEnabled"), P("TreatMissingData"), P("Unit"), P("DatapointsToAlarm"), P("ExtendedStatistic"));

    private static ProviderResult Result(ProviderContext c, string name) => new() { Physical = name, Attributes = { ["Arn"] = $"arn:aws:cloudwatch:{c.Region}:{c.Account}:alarm:{name}" } };

    private static async Task Put(ProviderContext c, string name)
    {
        var p = new List<KeyValuePair<string, string>> { new("AlarmName", name) };
        foreach (var n in new[] { "AlarmDescription", "ComparisonOperator", "EvaluationPeriods", "MetricName", "Namespace", "Period", "Statistic", "Threshold", "ActionsEnabled", "TreatMissingData", "Unit", "DatapointsToAlarm", "ExtendedStatistic" })
            Add(p, n, c.Text(n));
        var i = 1;
        foreach (var d in c.Array("Dimensions")?.OfType<JsonObject>() ?? [])
        {
            p.Add(new($"Dimensions.member.{i}.Name", Template.Evaluator.Text(d["Name"])));
            p.Add(new($"Dimensions.member.{i++}.Value", Template.Evaluator.Text(d["Value"])));
        }
        foreach (var list in new[] { "AlarmActions", "OKActions", "InsufficientDataActions" }) Members(p, list, (c.Array(list) ?? []).Select(Template.Evaluator.Text));
        await c.Query("monitoring", "PutMetricAlarm", p);
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("AlarmName") ?? c.NameHint;
        await Put(c, name);
        return Result(c, name);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Put(c, physical);
        return Result(c, physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => await c.Query("monitoring", "DeleteAlarms", [new("AlarmNames.member.1", physical)]));

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var alarms = await Absent(() => c.Query("monitoring", "DescribeAlarms", [new("AlarmNames.member.1", physical)]));
        return alarms is not null && alarms.Descendants().Any(e => e.Name.LocalName == "AlarmName" && e.Value == physical) ? Result(c, physical) : null;
    }

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var alarms = await Absent(() => c.Query("monitoring", "DescribeAlarms", [new("AlarmNames.member.1", physical)]));
        var alarm = alarms?.Descendants().FirstOrDefault(e => e.Name.LocalName == "member" && e.Elements().Any(x => x.Name.LocalName == "AlarmName" && x.Value == physical));
        if (alarm is null) return null;
        string F(string n) => alarm.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value ?? "";
        var actual = new JsonObject();
        foreach (var n in new[] { "ComparisonOperator", "EvaluationPeriods", "Threshold", "Period", "Statistic", "MetricName", "Namespace" })
            if (properties[n] is not null) actual[n] = F(n);
        return actual;
    }
}

public sealed class CloudWatchCompositeAlarmProvider : ResourceProvider
{
    public override string Type => "AWS::CloudWatch::CompositeAlarm";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("AlarmName", true, true), P("AlarmRule", true), P("AlarmDescription"), P("ActionsEnabled"), P("AlarmActions"), P("OKActions"), P("InsufficientDataActions"));

    private static ProviderResult Result(ProviderContext c, string name) => new() { Physical = name, Attributes = { ["Arn"] = $"arn:aws:cloudwatch:{c.Region}:{c.Account}:alarm:{name}" } };

    private static async Task Put(ProviderContext c, string name)
    {
        var p = new List<KeyValuePair<string, string>> { new("AlarmName", name), new("AlarmRule", c.Text("AlarmRule")!) };
        Add(p, "AlarmDescription", c.Text("AlarmDescription"));
        Add(p, "ActionsEnabled", c.Text("ActionsEnabled"));
        foreach (var list in new[] { "AlarmActions", "OKActions", "InsufficientDataActions" }) Members(p, list, (c.Array(list) ?? []).Select(Template.Evaluator.Text));
        await c.Query("monitoring", "PutCompositeAlarm", p);
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("AlarmName")!;
        await Put(c, name);
        return Result(c, name);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Put(c, physical);
        return Result(c, physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => await c.Query("monitoring", "DeleteAlarms", [new("AlarmNames.member.1", physical)]));

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var alarms = await Absent(() => c.Query("monitoring", "DescribeAlarms", [new("AlarmNames.member.1", physical), new("AlarmTypes.member.1", "CompositeAlarm")]));
        return alarms is not null && alarms.Descendants().Any(e => e.Name.LocalName == "AlarmName" && e.Value == physical) ? Result(c, physical) : null;
    }
}

public sealed class CloudWatchDashboardProvider : ResourceProvider
{
    public override string Type => "AWS::CloudWatch::Dashboard";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("DashboardName", false, true), P("DashboardBody", true));

    private static Task Put(ProviderContext c, string name) => c.Query("monitoring", "PutDashboard", [new("DashboardName", name), new("DashboardBody", Document(c.Properties["DashboardBody"]))]);

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("DashboardName") ?? c.NameHint;
        await Put(c, name);
        return new ProviderResult { Physical = name };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Put(c, physical);
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => await c.Query("monitoring", "DeleteDashboards", [new("DashboardNames.member.1", physical)]));

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Query("monitoring", "GetDashboard", [new("DashboardName", physical)]); return new ProviderResult { Physical = physical }; });
}

public sealed class EventRuleProvider : ResourceProvider
{
    public override string Type => "AWS::Events::Rule";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Name", false, true), P("Description"), P("EventPattern"), P("ScheduleExpression"), P("State"), P("EventBusName", false, true), P("RoleArn"), P("Targets"));

    private static ProviderResult Result(ProviderContext c, string name) => new()
    {
        Physical = name,
        Attributes = { ["Arn"] = $"arn:aws:events:{c.Region}:{c.Account}:rule/" + (c.Text("EventBusName") is { } bus && bus != "default" ? bus + "/" : "") + name },
    };

    private static JsonObject Bus(ProviderContext c, JsonObject body)
    {
        if (c.Text("EventBusName") is { } bus) body["EventBusName"] = bus;
        return body;
    }

    private static JsonObject Target(JsonObject t)
    {
        var target = new JsonObject();
        foreach (var n in new[] { "Id", "Arn", "Input", "InputPath", "RoleArn" }) if (t[n] is { } v) target[n] = v.DeepClone();
        return target;
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("Name") ?? c.NameHint;
        var body = Bus(c, new JsonObject { ["Name"] = name, ["State"] = c.Text("State") ?? "ENABLED" });
        foreach (var n in new[] { "Description", "ScheduleExpression", "RoleArn" }) if (c.Text(n) is { } v) body[n] = v;
        if (c.Properties["EventPattern"] is { } pattern) body["EventPattern"] = Document(pattern);
        await c.Json("events", "PutRule", body);
        if (c.Array("Targets") is { Count: > 0 } targets)
            await c.Json("events", "PutTargets", Bus(c, new JsonObject { ["Rule"] = name, ["Targets"] = new JsonArray(targets.OfType<JsonObject>().Select(t => (JsonNode?)Target(t)).ToArray()) }));
        return Result(c, name);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        var body = Bus(c, new JsonObject { ["Name"] = physical, ["State"] = c.Text("State") ?? "ENABLED" });
        foreach (var n in new[] { "Description", "ScheduleExpression", "RoleArn" }) if (c.Text(n) is { } v) body[n] = v;
        if (c.Properties["EventPattern"] is { } pattern) body["EventPattern"] = Document(pattern);
        await c.Json("events", "PutRule", body);
        var gone = Removed(previous.Array("Targets"), c.Array("Targets")).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Id"])).Except((c.Array("Targets") ?? []).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Id"]))).ToList();
        if (gone.Count > 0) await c.Json("events", "RemoveTargets", Bus(c, new JsonObject { ["Rule"] = physical, ["Ids"] = new JsonArray(gone.Select(g => (JsonNode?)g).ToArray()), ["Force"] = true }));
        var added = Added(previous.Array("Targets"), c.Array("Targets")).OfType<JsonObject>().ToList();
        if (added.Count > 0) await c.Json("events", "PutTargets", Bus(c, new JsonObject { ["Rule"] = physical, ["Targets"] = new JsonArray(added.Select(t => (JsonNode?)Target(t)).ToArray()) }));
        return Result(c, physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var bus = properties["EventBusName"] is { } b ? Template.Evaluator.Text(b) : null;
        JsonObject Scoped(JsonObject body)
        {
            if (bus is not null) body["EventBusName"] = bus;
            return body;
        }
        try
        {
            if (properties.Array("Targets") is { Count: > 0 } targets)
                await c.Json("events", "RemoveTargets", Scoped(new JsonObject { ["Rule"] = physical, ["Ids"] = new JsonArray(targets.OfType<JsonObject>().Select(t => (JsonNode?)Template.Evaluator.Text(t["Id"])).ToArray()), ["Force"] = true }));
            await c.Json("events", "DeleteRule", Scoped(new JsonObject { ["Name"] = physical, ["Force"] = true }));
        }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Json("events", "DescribeRule", Bus(c, new JsonObject { ["Name"] = physical })); return Result(c, physical); });

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var rule = await Absent(() => c.Json("events", "DescribeRule", Bus(c, new JsonObject { ["Name"] = physical })));
        if (rule is null) return null;
        var actual = new JsonObject();
        if (properties["State"] is not null) actual["State"] = rule["State"]?.DeepClone();
        if (properties["ScheduleExpression"] is not null) actual["ScheduleExpression"] = rule["ScheduleExpression"]?.DeepClone();
        if (properties["EventPattern"] is not null) actual["EventPattern"] = rule["EventPattern"]?.DeepClone();
        return actual;
    }
}

public sealed class EventBusProvider : ResourceProvider
{
    public override string Type => "AWS::Events::EventBus";
    public override IReadOnlyCollection<string> Attributes => ["Arn", "Name"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Name", true, true), P("EventSourceName", false, true), P("Tags"));

    private static ProviderResult Result(ProviderContext c, string name) => new() { Physical = name, Attributes = { ["Arn"] = $"arn:aws:events:{c.Region}:{c.Account}:event-bus/{name}", ["Name"] = name } };

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("Name")!;
        var body = new JsonObject { ["Name"] = name };
        if (c.Text("EventSourceName") is { } source) body["EventSourceName"] = source;
        if (c.Array("Tags") is { } tags) body["Tags"] = TagList(tags);
        await c.Json("events", "CreateEventBus", body);
        return Result(c, name);
    }

    public override Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical) => Task.FromResult(Result(c, physical));

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("events", "DeleteEventBus", new JsonObject { ["Name"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Json("events", "DescribeEventBus", new JsonObject { ["Name"] = physical }); return Result(c, physical); });
}

/// <summary>Every resource type the engine can deploy.</summary>
public static class ProviderRegistry
{
    public static readonly IReadOnlyDictionary<string, ResourceProvider> All = new ResourceProvider[]
    {
        new IamRoleProvider(), new IamUserProvider(), new IamGroupProvider(), new IamInstanceProfileProvider(), new IamInlinePolicyProvider(), new IamManagedPolicyProvider(), new IamAccessKeyProvider(),
        new S3BucketProvider(), new S3BucketPolicyProvider(), new SqsQueueProvider(), new SqsQueuePolicyProvider(),
        new SnsTopicProvider(), new SnsSubscriptionProvider(), new SnsTopicPolicyProvider(), new DynamoTableProvider(),
        new LambdaFunctionProvider(), new LambdaPermissionProvider(), new LambdaEventSourceMappingProvider(), new LambdaVersionProvider(), new LambdaAliasProvider(), new LambdaLayerVersionProvider(), new LambdaUrlProvider(),
        new KmsKeyProvider(), new KmsAliasProvider(), new SecretProvider(), new SecretResourcePolicyProvider(), new SsmParameterProvider(),
        new LogGroupProvider(), new LogStreamProvider(), new MetricFilterProvider(), new SubscriptionFilterProvider(),
        new CloudWatchAlarmProvider(), new CloudWatchCompositeAlarmProvider(), new CloudWatchDashboardProvider(), new EventRuleProvider(), new EventBusProvider(),
    }.ToDictionary(p => p.Type, StringComparer.Ordinal);

    /// <summary>Types that exist in CloudFormation but are not built here, so the failure can say so by name.</summary>
    public const string NestedStack = "AWS::CloudFormation::Stack";
}
