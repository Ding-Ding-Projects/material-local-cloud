using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudFormation.Providers;

public sealed class S3BucketProvider : ResourceProvider
{
    public override string Type => "AWS::S3::Bucket";
    public override IReadOnlyCollection<string> Attributes => ["Arn", "DomainName", "RegionalDomainName", "DualStackDomainName", "WebsiteURL"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("BucketName", false, true), P("VersioningConfiguration"), P("Tags"));

    private static readonly XNamespace Ns = "http://s3.amazonaws.com/doc/2006-03-01/";

    private static ProviderResult Result(ProviderContext c, string bucket) => new()
    {
        Physical = bucket,
        Attributes =
        {
            ["Arn"] = "arn:aws:s3:::" + bucket, ["DomainName"] = bucket + ".s3.amazonaws.com", ["DualStackDomainName"] = bucket + ".s3.dualstack." + c.Region + ".amazonaws.com",
            ["RegionalDomainName"] = bucket + ".s3." + c.Region + ".amazonaws.com", ["WebsiteURL"] = $"http://{bucket}.s3-website-{c.Region}.amazonaws.com",
        },
    };

    private static byte[] Xml(XElement e) => Encoding.UTF8.GetBytes(new XDocument(e).ToString(SaveOptions.DisableFormatting));

    private static async Task Configure(ProviderContext c, string bucket, JsonObject? previous)
    {
        if (c.Object("VersioningConfiguration") is { } versioning && !Same(previous?["VersioningConfiguration"], versioning))
            await Put(c, bucket, "versioning", new XElement(Ns + "VersioningConfiguration", new XElement(Ns + "Status", Template.Evaluator.Text(versioning["Status"]))));
        if (c.Array("Tags") is { } tags && !Same(previous?["Tags"], tags))
            await Put(c, bucket, "tagging", new XElement(Ns + "Tagging", new XElement(Ns + "TagSet", tags.OfType<JsonObject>().Select(t => new XElement(Ns + "Tag", new XElement(Ns + "Key", Template.Evaluator.Text(t["Key"])), new XElement(Ns + "Value", Template.Evaluator.Text(t["Value"])))))));
        else if (previous?["Tags"] is not null && c.Array("Tags") is null) await c.Rest("s3", "DELETE", "/" + bucket, null, [new("tagging", "")]);
    }

    private static async Task Put(ProviderContext c, string bucket, string sub, XElement body) =>
        await c.Caller.CallRestAsync(c.Principal, c.Region, "s3", "PUT", "/" + bucket, [new(sub, "")], [new("Content-Type", "application/xml")], Xml(body), c.Cancel);

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var bucket = c.Text("BucketName") ?? c.NameHint.ToLowerInvariant();
        byte[]? body = c.Region == "us-east-1" ? null : Xml(new XElement(Ns + "CreateBucketConfiguration", new XElement(Ns + "LocationConstraint", c.Region)));
        try { await c.Caller.CallRestAsync(c.Principal, c.Region, "s3", "PUT", "/" + bucket, null, body is null ? null : [new("Content-Type", "application/xml")], body, c.Cancel); }
        catch (AwsException e) when (e.Code == "BucketAlreadyOwnedByYou" && c.Text("BucketName") is null) { }
        await Configure(c, bucket, null);
        return Result(c, bucket);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Configure(c, physical, previous);
        return Result(c, physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("s3", "DELETE", "/" + physical); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () =>
        {
            await c.Rest("s3", "HEAD", "/" + physical);
            return Result(c, physical);
        });

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        if (await ReadAsync(c, physical, properties) is null) return null;
        var actual = new JsonObject();
        if (properties["VersioningConfiguration"] is not null)
        {
            var response = await c.Rest("s3", "GET", "/" + physical, null, [new("versioning", "")]);
            var status = response.Body.Length == 0 ? null : XDocument.Parse(response.Text).Descendants().FirstOrDefault(e => e.Name.LocalName == "Status")?.Value;
            actual["VersioningConfiguration"] = new JsonObject { ["Status"] = status ?? "Suspended" };
        }
        return actual;
    }
}

public sealed class S3BucketPolicyProvider : ResourceProvider
{
    public override string Type => "AWS::S3::BucketPolicy";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Bucket", true, true), P("PolicyDocument", true));

    private static Task Set(ProviderContext c, string bucket) =>
        c.Caller.CallRestAsync(c.Principal, c.Region, "s3", "PUT", "/" + bucket, [new("policy", "")], [new("Content-Type", "application/json")], Encoding.UTF8.GetBytes(Document(c.Properties["PolicyDocument"])), c.Cancel);

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var bucket = c.Text("Bucket")!;
        await Set(c, bucket);
        return new ProviderResult { Physical = c.NameHint };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Set(c, c.Text("Bucket")!);
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Rest("s3", "DELETE", "/" + Template.Evaluator.Text(properties["Bucket"]), null, [new("policy", "")]); }
        catch (AwsException e) when (Missing(e) || e.Code == "NoSuchBucketPolicy") { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () =>
        {
            await c.Rest("s3", "GET", "/" + Template.Evaluator.Text(properties["Bucket"]), null, [new("policy", "")]);
            return new ProviderResult { Physical = physical };
        });
}

public sealed class SqsQueueProvider : ResourceProvider
{
    public override string Type => "AWS::SQS::Queue";
    public override IReadOnlyCollection<string> Attributes => ["Arn", "QueueName", "QueueUrl"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("QueueName", false, true), P("FifoQueue", false, true), P("ContentBasedDeduplication"), P("DelaySeconds"), P("MaximumMessageSize"),
        P("MessageRetentionPeriod"), P("ReceiveMessageWaitTimeSeconds"), P("VisibilityTimeout"), P("RedrivePolicy"), P("KmsMasterKeyId"), P("KmsDataKeyReusePeriodSeconds"), P("Tags"));

    private static readonly string[] AttributeNames =
        ["ContentBasedDeduplication", "DelaySeconds", "MaximumMessageSize", "MessageRetentionPeriod", "ReceiveMessageWaitTimeSeconds", "VisibilityTimeout", "RedrivePolicy", "KmsMasterKeyId", "KmsDataKeyReusePeriodSeconds"];

    private static JsonObject QueueAttributes(ProviderContext c, bool includeFifo)
    {
        var a = new JsonObject();
        if (includeFifo && c.Flag("FifoQueue") == true) a["FifoQueue"] = "true";
        foreach (var n in AttributeNames)
            if (c.Properties[n] is { } v) a[n] = n == "RedrivePolicy" ? Document(v) : Template.Evaluator.Text(v);
        return a;
    }

    private static async Task<ProviderResult> Describe(ProviderContext c, string url)
    {
        var attributes = await c.Json("sqs", "GetQueueAttributes", new JsonObject { ["QueueUrl"] = url, ["AttributeNames"] = new JsonArray("QueueArn") });
        var arn = attributes.Object("Attributes")?.Text("QueueArn") ?? "";
        return new ProviderResult { Physical = url, Attributes = { ["Arn"] = arn, ["QueueName"] = arn[(arn.LastIndexOf(':') + 1)..], ["QueueUrl"] = url } };
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("QueueName") ?? c.NameHint;
        if (c.Flag("FifoQueue") == true && !name.EndsWith(".fifo", StringComparison.Ordinal)) name += ".fifo";
        var body = new JsonObject { ["QueueName"] = name, ["Attributes"] = QueueAttributes(c, true) };
        if (c.Array("Tags") is { } tags) body["tags"] = TagMap(tags);
        var created = await c.Json("sqs", "CreateQueue", body);
        return await Describe(c, created.Text("QueueUrl")!);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        var attributes = QueueAttributes(c, false);
        foreach (var n in AttributeNames) if (c.Properties[n] is null && previous[n] is not null) attributes[n] = n == "RedrivePolicy" ? "" : "0";
        if (attributes.Count > 0) await c.Json("sqs", "SetQueueAttributes", new JsonObject { ["QueueUrl"] = physical, ["Attributes"] = attributes });
        if (!Same(previous["Tags"], c.Properties["Tags"]))
        {
            var removed = Removed(previous.Array("Tags"), c.Array("Tags")).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Key"])).Except((c.Array("Tags") ?? []).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Key"]))).ToList();
            if (removed.Count > 0) await c.Json("sqs", "UntagQueue", new JsonObject { ["QueueUrl"] = physical, ["TagKeys"] = new JsonArray(removed.Select(r => (JsonNode?)r).ToArray()) });
            if (c.Array("Tags") is { Count: > 0 } tags) await c.Json("sqs", "TagQueue", new JsonObject { ["QueueUrl"] = physical, ["Tags"] = TagMap(tags) });
        }
        return await Describe(c, physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("sqs", "DeleteQueue", new JsonObject { ["QueueUrl"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) => await Absent(() => Describe(c, physical));
}

public sealed class SqsQueuePolicyProvider : ResourceProvider
{
    public override string Type => "AWS::SQS::QueuePolicy";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Queues", true), P("PolicyDocument", true));

    private static async Task Apply(ProviderContext c, IEnumerable<JsonNode?> queues, string policy)
    {
        foreach (var q in queues)
            await c.Json("sqs", "SetQueueAttributes", new JsonObject { ["QueueUrl"] = Template.Evaluator.Text(q), ["Attributes"] = new JsonObject { ["Policy"] = policy } });
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        await Apply(c, c.Array("Queues")!, Document(c.Properties["PolicyDocument"]));
        return new ProviderResult { Physical = c.NameHint };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Apply(c, Removed(previous.Array("Queues"), c.Array("Queues")), "");
        await Apply(c, c.Array("Queues")!, Document(c.Properties["PolicyDocument"]));
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await Apply(c, properties.Array("Queues") ?? [], ""); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) => Task.FromResult<ProviderResult?>(new ProviderResult { Physical = physical });
}

public sealed class SnsTopicProvider : ResourceProvider
{
    public override string Type => "AWS::SNS::Topic";
    public override IReadOnlyCollection<string> Attributes => ["TopicArn", "TopicName"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("TopicName", false, true), P("DisplayName"), P("FifoTopic", false, true), P("ContentBasedDeduplication"), P("KmsMasterKeyId"), P("Subscription"), P("Tags"));

    private static ProviderResult Result(string arn) => new() { Physical = arn, Attributes = { ["TopicArn"] = arn, ["TopicName"] = arn[(arn.LastIndexOf(':') + 1)..] } };

    private static readonly string[] Settable = ["DisplayName", "ContentBasedDeduplication", "KmsMasterKeyId"];

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("TopicName") ?? c.NameHint;
        if (c.Flag("FifoTopic") == true && !name.EndsWith(".fifo", StringComparison.Ordinal)) name += ".fifo";
        var p = new List<KeyValuePair<string, string>> { new("Name", name) };
        var i = 1;
        if (c.Flag("FifoTopic") == true) { p.Add(new($"Attributes.entry.{i}.key", "FifoTopic")); p.Add(new($"Attributes.entry.{i++}.value", "true")); }
        foreach (var n in Settable)
            if (c.Text(n) is { } v) { p.Add(new($"Attributes.entry.{i}.key", n)); p.Add(new($"Attributes.entry.{i++}.value", v)); }
        QueryTags(p, "Tags", c.Array("Tags"));
        var created = await c.Query("sns", "CreateTopic", p);
        var arn = created.Descendants().First(e => e.Name.LocalName == "TopicArn").Value;
        foreach (var s in c.Array("Subscription")?.OfType<JsonObject>() ?? []) await Subscribe(c, arn, s);
        return Result(arn);
    }

    private static Task Subscribe(ProviderContext c, string arn, JsonObject s) =>
        c.Query("sns", "Subscribe", [new("TopicArn", arn), new("Protocol", Template.Evaluator.Text(s["Protocol"])), new("Endpoint", Template.Evaluator.Text(s["Endpoint"]))]);

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        foreach (var n in Settable)
            if (!Same(previous[n], c.Properties[n]))
                await c.Query("sns", "SetTopicAttributes", [new("TopicArn", physical), new("AttributeName", n), new("AttributeValue", c.Text(n) ?? "")]);
        foreach (var s in Added(previous.Array("Subscription"), c.Array("Subscription")).OfType<JsonObject>()) await Subscribe(c, physical, s);
        var gone = Removed(previous.Array("Subscription"), c.Array("Subscription")).OfType<JsonObject>().ToList();
        if (gone.Count > 0)
        {
            var existing = await c.Query("sns", "ListSubscriptionsByTopic", [new("TopicArn", physical)]);
            foreach (var m in existing.Descendants().Where(e => e.Name.LocalName == "member").ToList())
            {
                string F(string n) => m.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value ?? "";
                if (gone.Any(g => Template.Evaluator.Text(g["Protocol"]) == F("Protocol") && Template.Evaluator.Text(g["Endpoint"]) == F("Endpoint")))
                    await c.Query("sns", "Unsubscribe", [new("SubscriptionArn", F("SubscriptionArn"))]);
            }
        }
        return Result(physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Query("sns", "DeleteTopic", [new("TopicArn", physical)]); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Query("sns", "GetTopicAttributes", [new("TopicArn", physical)]); return Result(physical); });
}

public sealed class SnsSubscriptionProvider : ResourceProvider
{
    public override string Type => "AWS::SNS::Subscription";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("TopicArn", true, true), P("Protocol", true, true), P("Endpoint", false, true), P("RawMessageDelivery"), P("FilterPolicy"), P("RedrivePolicy"));

    private static readonly string[] Settable = ["RawMessageDelivery", "FilterPolicy", "RedrivePolicy"];

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var p = new List<KeyValuePair<string, string>> { new("TopicArn", c.Text("TopicArn")!), new("Protocol", c.Text("Protocol")!), new("ReturnSubscriptionArn", "true") };
        Add(p, "Endpoint", c.Text("Endpoint"));
        var i = 1;
        foreach (var n in Settable)
            if (c.Properties[n] is { } v) { p.Add(new($"Attributes.entry.{i}.key", n)); p.Add(new($"Attributes.entry.{i++}.value", n == "RawMessageDelivery" ? Template.Evaluator.Text(v) : Document(v))); }
        var created = await c.Query("sns", "Subscribe", p);
        return new ProviderResult { Physical = created.Descendants().First(e => e.Name.LocalName == "SubscriptionArn").Value };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        foreach (var n in Settable)
            if (!Same(previous[n], c.Properties[n]))
                await c.Query("sns", "SetSubscriptionAttributes", [new("SubscriptionArn", physical), new("AttributeName", n), new("AttributeValue", c.Properties[n] is { } v ? (n == "RawMessageDelivery" ? Template.Evaluator.Text(v) : Document(v)) : "")]);
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Query("sns", "Unsubscribe", [new("SubscriptionArn", physical)]); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Query("sns", "GetSubscriptionAttributes", [new("SubscriptionArn", physical)]); return new ProviderResult { Physical = physical }; });
}

public sealed class SnsTopicPolicyProvider : ResourceProvider
{
    public override string Type => "AWS::SNS::TopicPolicy";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Topics", true), P("PolicyDocument", true));

    private static async Task Apply(ProviderContext c, IEnumerable<JsonNode?> topics, string policy)
    {
        foreach (var t in topics) await c.Query("sns", "SetTopicAttributes", [new("TopicArn", Template.Evaluator.Text(t)), new("AttributeName", "Policy"), new("AttributeValue", policy)]);
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        await Apply(c, c.Array("Topics")!, Document(c.Properties["PolicyDocument"]));
        return new ProviderResult { Physical = c.NameHint };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Apply(c, c.Array("Topics")!, Document(c.Properties["PolicyDocument"]));
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await Apply(c, properties.Array("Topics") ?? [], """{"Version":"2012-10-17","Statement":[]}"""); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) => Task.FromResult<ProviderResult?>(new ProviderResult { Physical = physical });
}

public sealed class DynamoTableProvider : ResourceProvider
{
    public override string Type => "AWS::DynamoDB::Table";
    public override IReadOnlyCollection<string> Attributes => ["Arn", "StreamArn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("TableName", false, true), P("AttributeDefinitions", true, true), P("KeySchema", true, true), P("BillingMode"), P("ProvisionedThroughput"),
        P("GlobalSecondaryIndexes"), P("LocalSecondaryIndexes", false, true), P("StreamSpecification"), P("TimeToLiveSpecification"), P("DeletionProtectionEnabled"), P("Tags"));

    private static async Task<ProviderResult> Describe(ProviderContext c, string name)
    {
        var table = (await c.Json("dynamodb", "DescribeTable", new JsonObject { ["TableName"] = name })).Object("Table") ?? new JsonObject();
        return new ProviderResult { Physical = name, Attributes = { ["Arn"] = table.Text("TableArn") ?? "", ["StreamArn"] = table.Text("LatestStreamArn") ?? "" } };
    }

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("TableName") ?? c.NameHint;
        var body = Copy(c.Properties, "AttributeDefinitions", "KeySchema", "ProvisionedThroughput", "GlobalSecondaryIndexes", "LocalSecondaryIndexes", "StreamSpecification");
        body["TableName"] = name;
        var billing = c.Text("BillingMode") ?? (c.Properties["ProvisionedThroughput"] is null ? "PAY_PER_REQUEST" : "PROVISIONED");
        body["BillingMode"] = billing;
        if (c.Flag("DeletionProtectionEnabled") is { } protect) body["DeletionProtectionEnabled"] = protect;
        if (c.Array("Tags") is { } tags) body["Tags"] = TagList(tags);
        await c.Json("dynamodb", "CreateTable", body);
        if (c.Object("TimeToLiveSpecification") is { } ttl) await SetTtl(c, name, ttl);
        return await Describe(c, name);
    }

    private static Task SetTtl(ProviderContext c, string name, JsonObject ttl) =>
        c.Json("dynamodb", "UpdateTimeToLive", new JsonObject { ["TableName"] = name, ["TimeToLiveSpecification"] = new JsonObject { ["AttributeName"] = ttl["AttributeName"]?.DeepClone(), ["Enabled"] = Template.Evaluator.Text(ttl["Enabled"]) == "true" } });

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        if (!Same(previous["GlobalSecondaryIndexes"], c.Properties["GlobalSecondaryIndexes"]))
            throw AwsException.NotBuilt("cloudformation", "AWS::DynamoDB::Table update of GlobalSecondaryIndexes");
        var change = new JsonObject { ["TableName"] = physical };
        var dirty = false;
        if (!Same(previous["BillingMode"], c.Properties["BillingMode"]) || !Same(previous["ProvisionedThroughput"], c.Properties["ProvisionedThroughput"]))
        {
            change["BillingMode"] = c.Text("BillingMode") ?? (c.Properties["ProvisionedThroughput"] is null ? "PAY_PER_REQUEST" : "PROVISIONED");
            if (c.Properties["ProvisionedThroughput"] is { } pt) change["ProvisionedThroughput"] = pt.DeepClone();
            dirty = true;
        }
        if (!Same(previous["StreamSpecification"], c.Properties["StreamSpecification"]))
        {
            var stream = c.Object("StreamSpecification");
            change["StreamSpecification"] = new JsonObject { ["StreamEnabled"] = stream is not null, ["StreamViewType"] = stream?["StreamViewType"]?.DeepClone() };
            dirty = true;
        }
        if (!Same(previous["DeletionProtectionEnabled"], c.Properties["DeletionProtectionEnabled"])) { change["DeletionProtectionEnabled"] = c.Flag("DeletionProtectionEnabled") ?? false; dirty = true; }
        if (dirty) await c.Json("dynamodb", "UpdateTable", change);
        if (!Same(previous["TimeToLiveSpecification"], c.Properties["TimeToLiveSpecification"]))
            await SetTtl(c, physical, c.Object("TimeToLiveSpecification") ?? new JsonObject { ["AttributeName"] = previous.Object("TimeToLiveSpecification")?["AttributeName"]?.DeepClone(), ["Enabled"] = false });
        return await Describe(c, physical);
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try { await c.Json("dynamodb", "DeleteTable", new JsonObject { ["TableName"] = physical }); }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) => await Absent(() => Describe(c, physical));

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var table = await Absent(async () => (await c.Json("dynamodb", "DescribeTable", new JsonObject { ["TableName"] = physical })).Object("Table"));
        if (table is null) return null;
        var actual = new JsonObject { ["KeySchema"] = table["KeySchema"]?.DeepClone() };
        if (properties["BillingMode"] is not null) actual["BillingMode"] = table.Object("BillingModeSummary")?.Text("BillingMode") ?? "PROVISIONED";
        if (properties["ProvisionedThroughput"] is not null && table.Object("ProvisionedThroughput") is { } throughput)
            actual["ProvisionedThroughput"] = new JsonObject { ["ReadCapacityUnits"] = throughput["ReadCapacityUnits"]?.DeepClone(), ["WriteCapacityUnits"] = throughput["WriteCapacityUnits"]?.DeepClone() };
        if (properties["DeletionProtectionEnabled"] is not null) actual["DeletionProtectionEnabled"] = table["DeletionProtectionEnabled"]?.DeepClone() ?? false;
        return actual;
    }
}
