using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Sns;

/// <summary>One topic with its attributes as the engine reports them.</summary>
public sealed record TopicInfo(string Arn, string Name, IReadOnlyDictionary<string, string> A)
{
    public bool Fifo => Name.EndsWith(".fifo", StringComparison.Ordinal);
    public int Confirmed => Int("SubscriptionsConfirmed");
    public int Pending => Int("SubscriptionsPending");
    public string DisplayName => Get("DisplayName");
    public string Policy => Get("Policy");
    public bool ContentDedup => Get("ContentBasedDeduplication") == "true";
    public string Signature => Get("SignatureVersion");
    public string Get(string key) => A.TryGetValue(key, out var v) ? v : "";
    private int Int(string key) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;
    public override string ToString() => string.Join('|', A.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)) + Arn;
}

public sealed record TopicSubscription(string Arn, string TopicArn, string Protocol, string Endpoint, string Owner)
{
    public bool Pending => Arn == "PendingConfirmation";
    public override string ToString() => $"{Arn}|{Protocol}|{Endpoint}";
}

public sealed record DeliveryInfo(string MessageId, string SubscriptionArn, string Protocol, string Endpoint, string Status, int Attempts, string Error, DateTimeOffset? Created, DateTimeOffset? Next)
{
    public override string ToString() => $"{MessageId}|{SubscriptionArn}|{Status}|{Attempts}|{Error}";
}

public sealed record PublishResult(string MessageId, string? Sequence);
public sealed record FilterVerdict(bool Valid, string Error, bool Matches);

/// <summary>Topic calls against the engine. No drawing in here, so the checks can run them without a window.</summary>
public sealed class SnsOps(EngineClient client)
{
    private const string Version = "2010-03-31";

    /// <summary>The result element of a call, so its fields can be read by name.</summary>
    private async Task<XElement> Call(string action, IEnumerable<KeyValuePair<string, string>>? parameters = null)
    {
        var root = await client.QueryAsync("sns", action, Version, parameters);
        return root.Elements().FirstOrDefault(e => e.Name.LocalName.EndsWith("Result", StringComparison.Ordinal)) ?? root;
    }
    private static KeyValuePair<string, string> P(string key, string value) => new(key, value);
    private static string Text(XElement e, string name) => e.Element(name)?.Value ?? "";

    public static bool ValidName(string name, bool fifo) =>
        name.Length is > 0 and <= 256 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && name.EndsWith(".fifo", StringComparison.Ordinal) == fifo
        && name.Count(c => c == '.') == (fifo ? 1 : 0);

    /// <summary>How a sample attribute value is typed: a JSON list is a string array, a plain number is a number, anything else is text.</summary>
    public static string TypeOf(string value)
    {
        var v = value.Trim();
        if (v.StartsWith('[') && v.EndsWith(']')) return "String.Array";
        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? "Number" : "String";
    }

    // ---- topics ---------------------------------------------------------------------------------------------

    public async Task<List<TopicInfo>> ListAsync()
    {
        var arns = new List<string>();
        string? token = null;
        do
        {
            var page = await Call("ListTopics", token is null ? null : [P("NextToken", token)]);
            arns.AddRange(page.Descendants("TopicArn").Select(e => e.Value));
            token = page.Element("NextToken")?.Value;
        } while (!string.IsNullOrEmpty(token));
        var result = new List<TopicInfo>();
        foreach (var arn in arns)
        {
            try { result.Add(await DescribeAsync(arn)); }
            catch (EngineException e) when (e.Code == "NotFound") { }
        }
        return result.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    public async Task<TopicInfo> DescribeAsync(string arn)
    {
        var root = await Call("GetTopicAttributes", [P("TopicArn", arn)]);
        var attributes = root.Descendants("entry").ToDictionary(e => Text(e, "key"), e => Text(e, "value"), StringComparer.Ordinal);
        return new TopicInfo(arn, arn[(arn.LastIndexOf(':') + 1)..], attributes);
    }

    private static List<KeyValuePair<string, string>> Entries(string prefix, string keyName, string valueName, IEnumerable<KeyValuePair<string, string>> pairs, string? member = "entry")
    {
        var list = new List<KeyValuePair<string, string>>();
        var i = 1;
        foreach (var (k, v) in pairs)
        {
            list.Add(P($"{prefix}.{member}.{i}.{keyName}", k));
            list.Add(P($"{prefix}.{member}.{i}.{valueName}", v));
            i++;
        }
        return list;
    }

    public async Task<string> CreateAsync(string name, IReadOnlyDictionary<string, string> attributes, IEnumerable<(string Key, string Value)>? tags = null)
    {
        var parameters = new List<KeyValuePair<string, string>> { P("Name", name) };
        var attrs = attributes.ToDictionary(p => p.Key, p => p.Value);
        if (name.EndsWith(".fifo", StringComparison.Ordinal)) attrs["FifoTopic"] = "true";
        parameters.AddRange(Entries("Attributes", "key", "value", attrs));
        var tagList = (tags ?? []).Where(t => t.Key.Trim().Length > 0).Select(t => P(t.Key.Trim(), t.Value)).ToList();
        parameters.AddRange(Entries("Tags", "Key", "Value", tagList, "member"));
        return (await Call("CreateTopic", parameters)).Element("TopicArn")?.Value ?? "";
    }

    public Task SetAttributeAsync(string arn, string name, string value) =>
        Call("SetTopicAttributes", [P("TopicArn", arn), P("AttributeName", name), P("AttributeValue", value)]);

    public Task DeleteAsync(string arn) => Call("DeleteTopic", [P("TopicArn", arn)]);

    public async Task<Dictionary<string, string>> TagsAsync(string arn)
    {
        var root = await Call("ListTagsForResource", [P("ResourceArn", arn)]);
        return root.Descendants("member").Where(m => m.Element("Key") is not null).ToDictionary(m => Text(m, "Key"), m => Text(m, "Value"), StringComparer.Ordinal);
    }

    /// <summary>Makes the topic's tags equal to <paramref name="wanted"/>.</summary>
    public async Task SetTagsAsync(string arn, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var current = await TagsAsync(arn);
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Keys.Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0)
        {
            var parameters = new List<KeyValuePair<string, string>> { P("ResourceArn", arn) };
            for (var i = 0; i < remove.Count; i++) parameters.Add(P($"TagKeys.member.{i + 1}", remove[i]));
            await Call("UntagResource", parameters);
        }
        if (keep.Count > 0) await Call("TagResource", new[] { P("ResourceArn", arn) }.Concat(Entries("Tags", "Key", "Value", keep, "member")));
    }

    // ---- subscriptions --------------------------------------------------------------------------------------

    public async Task<List<TopicSubscription>> SubscriptionsAsync(string? topicArn = null)
    {
        var list = new List<TopicSubscription>();
        string? token = null;
        do
        {
            var parameters = new List<KeyValuePair<string, string>>();
            if (topicArn is not null) parameters.Add(P("TopicArn", topicArn));
            if (token is not null) parameters.Add(P("NextToken", token));
            var page = await Call(topicArn is null ? "ListSubscriptions" : "ListSubscriptionsByTopic", parameters);
            list.AddRange(page.Descendants("member").Where(m => m.Element("SubscriptionArn") is not null)
                .Select(m => new TopicSubscription(Text(m, "SubscriptionArn"), Text(m, "TopicArn"), Text(m, "Protocol"), Text(m, "Endpoint"), Text(m, "Owner"))));
            token = page.Element("NextToken")?.Value;
        } while (!string.IsNullOrEmpty(token));
        return list;
    }

    public async Task<Dictionary<string, string>> SubscriptionAttributesAsync(string subscriptionArn)
    {
        var root = await Call("GetSubscriptionAttributes", [P("SubscriptionArn", subscriptionArn)]);
        return root.Descendants("entry").ToDictionary(e => Text(e, "key"), e => Text(e, "value"), StringComparer.Ordinal);
    }

    public async Task<string> SubscribeAsync(string topicArn, string protocol, string endpoint, IReadOnlyDictionary<string, string>? attributes = null)
    {
        var parameters = new List<KeyValuePair<string, string>> { P("TopicArn", topicArn), P("Protocol", protocol), P("Endpoint", endpoint), P("ReturnSubscriptionArn", "true") };
        parameters.AddRange(Entries("Attributes", "key", "value", attributes ?? new Dictionary<string, string>()));
        return (await Call("Subscribe", parameters)).Element("SubscriptionArn")?.Value ?? "";
    }

    public Task UnsubscribeAsync(string subscriptionArn) => Call("Unsubscribe", [P("SubscriptionArn", subscriptionArn)]);

    public Task SetSubscriptionAttributeAsync(string subscriptionArn, string name, string value) =>
        Call("SetSubscriptionAttributes", [P("SubscriptionArn", subscriptionArn), P("AttributeName", name), P("AttributeValue", value)]);

    // ---- publishing -----------------------------------------------------------------------------------------

    public async Task<PublishResult> PublishAsync(string topicArn, string message, string? subject = null, IEnumerable<(string Name, string Type, string Value)>? attributes = null, string? group = null, string? dedup = null, bool structured = false, bool contentBased = false)
    {
        var parameters = new List<KeyValuePair<string, string>> { P("TopicArn", topicArn), P("Message", message) };
        if (!string.IsNullOrWhiteSpace(subject)) parameters.Add(P("Subject", subject.Trim()));
        if (structured) parameters.Add(P("MessageStructure", "json"));
        var i = 1;
        foreach (var (name, type, value) in (attributes ?? []).Where(a => a.Name.Trim().Length > 0))
        {
            parameters.Add(P($"MessageAttributes.entry.{i}.Name", name.Trim()));
            parameters.Add(P($"MessageAttributes.entry.{i}.Value.DataType", type));
            parameters.Add(P($"MessageAttributes.entry.{i}.Value." + (type.StartsWith("Binary", StringComparison.Ordinal) ? "BinaryValue" : "StringValue"), value));
            i++;
        }
        if (topicArn.EndsWith(".fifo", StringComparison.Ordinal))
        {
            parameters.Add(P("MessageGroupId", string.IsNullOrWhiteSpace(group) ? "console" : group.Trim()));
            if (!string.IsNullOrWhiteSpace(dedup)) parameters.Add(P("MessageDeduplicationId", dedup.Trim()));
            else if (!contentBased) parameters.Add(P("MessageDeduplicationId", Guid.NewGuid().ToString("N")));
        }
        var root = await Call("Publish", parameters);
        return new PublishResult(Text(root, "MessageId"), root.Element("SequenceNumber")?.Value);
    }

    // ---- local extensions of the engine ---------------------------------------------------------------------

    /// <summary>The recent deliveries of a topic. This is a local extension of the engine, not an AWS operation.</summary>
    public async Task<List<DeliveryInfo>> DeliveriesAsync(string topicArn)
    {
        var root = await Call("LocalCloudListDeliveries", [P("TopicArn", topicArn)]);
        return root.Descendants("member").Where(m => m.Element("Status") is not null).Select(m => new DeliveryInfo(
            Text(m, "MessageId"), Text(m, "SubscriptionArn"), Text(m, "Protocol"), Text(m, "Endpoint"), Text(m, "Status"),
            int.TryParse(Text(m, "Attempts"), CultureInfo.InvariantCulture, out var a) ? a : 0, Text(m, "Error"),
            long.TryParse(Text(m, "Created"), CultureInfo.InvariantCulture, out var c) ? DateTimeOffset.FromUnixTimeMilliseconds(c) : null,
            long.TryParse(Text(m, "NextAttempt"), CultureInfo.InvariantCulture, out var n) && n > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(n) : null)).ToList();
    }

    /// <summary>Checks a filter policy with the engine's own rules and tests it against a sample message. Local extension, not an AWS operation.</summary>
    public async Task<FilterVerdict> TestFilterAsync(string policy, bool body, string sampleBody, IEnumerable<(string Name, string Type, string Value)> attributes)
    {
        var parameters = new List<KeyValuePair<string, string>> { P("FilterPolicy", policy), P("FilterPolicyScope", body ? "MessageBody" : "MessageAttributes"), P("Message", sampleBody) };
        var i = 1;
        foreach (var (name, type, value) in attributes.Where(a => a.Name.Trim().Length > 0))
        {
            parameters.Add(P($"MessageAttributes.entry.{i}.Name", name.Trim()));
            parameters.Add(P($"MessageAttributes.entry.{i}.Value.DataType", type));
            parameters.Add(P($"MessageAttributes.entry.{i}.Value." + (type.StartsWith("Binary", StringComparison.Ordinal) ? "BinaryValue" : "StringValue"), value));
            i++;
        }
        var root = await Call("LocalCloudTestFilterPolicy", parameters);
        return new FilterVerdict(Text(root, "Valid") == "true", Text(root, "Error"), Text(root, "Matches") == "true");
    }

    // ---- shared policy text ---------------------------------------------------------------------------------

    public static string AccessTemplate(string topicArn, string account, string action) => new JsonObject
    {
        ["Version"] = "2012-10-17",
        ["Statement"] = new JsonArray(new JsonObject
        {
            ["Sid"] = "console-" + action.Replace("sns:", "", StringComparison.Ordinal).ToLowerInvariant(),
            ["Effect"] = "Allow",
            ["Principal"] = new JsonObject { ["AWS"] = $"arn:aws:iam::{account}:root" },
            ["Action"] = action,
            ["Resource"] = topicArn,
        }),
    }.ToJsonString();

    public static string ServiceTemplate(string topicArn, string service, string sourceArn) => new JsonObject
    {
        ["Version"] = "2012-10-17",
        ["Statement"] = new JsonArray(new JsonObject
        {
            ["Sid"] = "console-" + service,
            ["Effect"] = "Allow",
            ["Principal"] = new JsonObject { ["Service"] = service + ".amazonaws.com" },
            ["Action"] = "sns:Publish",
            ["Resource"] = topicArn,
            ["Condition"] = new JsonObject { ["ArnLike"] = new JsonObject { ["aws:SourceArn"] = sourceArn } },
        }),
    }.ToJsonString();
}
