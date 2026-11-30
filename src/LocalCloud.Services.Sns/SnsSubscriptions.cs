using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Sns;

public sealed partial class SnsService
{
    private static readonly string[] Refused = ["http", "https", "email", "email-json", "sms", "application", "firehose"];

    private static string CheckEndpoint(string protocol, string endpoint, bool fifoTopic)
    {
        if (Refused.Contains(protocol, StringComparer.Ordinal))
            throw Err.Invalid($"Protocol: {protocol} delivery is not available in this local engine, which opens no outbound connections.");
        var parts = endpoint.Split(':');
        switch (protocol)
        {
            case "sqs":
                if (parts.Length != 6 || parts[0] != "arn" || parts[2] != "sqs" || parts[4].Length != 12 || !parts[4].All(char.IsAsciiDigit) || parts[5].Length == 0) throw Err.Invalid("Endpoint");
                if (parts[5].EndsWith(".fifo", StringComparison.Ordinal) && !fifoTopic) throw Err.Invalid("Invalid parameter: Endpoint Reason: FIFO SQS Queues can not be subscribed to standard SNS topics");
                return parts[4];
            case "lambda":
                if (fifoTopic) throw Err.Invalid("Protocol: A FIFO topic delivers to queues only in this local engine.");
                if (parts.Length is not (7 or 8) || parts[0] != "arn" || parts[2] != "lambda" || parts[4].Length != 12 || !parts[4].All(char.IsAsciiDigit) || parts[5] != "function") throw Err.Invalid("Endpoint");
                return parts[4];
            default: throw Err.Invalid("Protocol");
        }
    }

    private static Dictionary<string, string> SubscriptionAttributes(IReadOnlyDictionary<string, string> input, string protocol, bool fifoTopic)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in input) result[name] = SubscriptionAttribute(name, value, protocol, fifoTopic);
        if (result.TryGetValue("FilterPolicy", out var f) && f.Length > 0 && !result.ContainsKey("FilterPolicyScope")) result["FilterPolicyScope"] = "MessageAttributes";
        return result;
    }

    private static string SubscriptionAttribute(string name, string value, string protocol, bool fifoTopic)
    {
        switch (name)
        {
            case "RawMessageDelivery":
                if (value is not ("true" or "false")) throw Err.Invalid("RawMessageDelivery");
                if (value == "true" && protocol != "sqs") throw Err.Invalid("RawMessageDelivery is supported only for sqs subscriptions in this local engine.");
                return value;
            case "FilterPolicyScope":
                return value is "MessageAttributes" or "MessageBody" ? value : throw Err.Invalid("FilterPolicyScope");
            case "FilterPolicy":
                return value;
            case "RedrivePolicy":
                if (value.Length == 0) return value;
                try
                {
                    var o = JsonNode.Parse(value) as JsonObject ?? throw Err.Invalid("RedrivePolicy");
                    if (SnsWire.Str(o, "deadLetterTargetArn") is not { } arn || arn.Split(':') is not { Length: 6 } p || p[2] != "sqs") throw Err.Invalid("RedrivePolicy: deadLetterTargetArn must be a queue ARN.");
                    if (o.Count != 1) throw Err.Invalid("RedrivePolicy: only deadLetterTargetArn is allowed.");
                    if (arn.EndsWith(".fifo", StringComparison.Ordinal) != fifoTopic) throw Err.Invalid("RedrivePolicy: the dead-letter queue must be FIFO exactly when the topic is.");
                }
                catch (System.Text.Json.JsonException) { throw Err.Invalid("RedrivePolicy"); }
                return value;
            default:
                throw Err.Invalid("AttributeName");
        }
    }

    /// <summary>Validates a filter policy against its scope when it changes; an empty value removes it.</summary>
    private static void CheckFilter(IReadOnlyDictionary<string, string> attributes)
    {
        if (attributes.GetValueOrDefault("FilterPolicy") is { Length: > 0 } text)
            SnsFilter.Validate(text, attributes.GetValueOrDefault("FilterPolicyScope") == "MessageBody");
    }

    private JsonObject Subscribe(AwsContext c, JsonObject b)
    {
        var (t, topic, store) = Open(c, b, "Subscribe");
        var protocol = SnsWire.Str(b, "Protocol") ?? throw Err.Invalid("Protocol");
        var endpoint = SnsWire.Str(b, "Endpoint") ?? throw Err.Invalid("Endpoint");
        var endpointAccount = CheckEndpoint(protocol, endpoint, topic.Fifo);
        var attributes = SubscriptionAttributes(SnsWire.Map(b, "Attributes"), protocol, topic.Fifo);
        CheckFilter(attributes);
        var returnArn = SnsWire.Str(b, "ReturnSubscriptionArn") == "true";
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        var (arn, confirmed) = store.Write(s =>
        {
            var existing = s.List<SubEntity>("sub", t.Name + ":").FirstOrDefault(x => x.Protocol == protocol && x.Endpoint == endpoint);
            if (existing is not null)
            {
                var same = existing.Attributes.Count == attributes.Count && attributes.All(p => existing.Attributes.GetValueOrDefault(p.Key) == p.Value);
                if (!same) throw Err.Invalid("Subscription already exists with different attributes");
                return (existing.Arn, existing.Confirmed);
            }
            var id = Guid.NewGuid().ToString();
            var sub = new SubEntity
            {
                Id = t.Name + ":" + id, Topic = t.Name, Arn = t.Arn + ":" + id, Protocol = protocol, Endpoint = endpoint, Owner = c.AccountId,
                Confirmed = endpointAccount == c.AccountId, Attributes = attributes, Created = now,
            };
            if (!sub.Confirmed)
            {
                sub.Token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                var message = $"You have chosen to subscribe to the topic {t.Arn}.\nTo confirm the subscription, call ConfirmSubscription with the token.";
                var payload = new JsonObject
                {
                    ["Type"] = "SubscriptionConfirmation", ["MessageId"] = Guid.NewGuid().ToString(), ["Token"] = sub.Token, ["TopicArn"] = t.Arn,
                    ["Message"] = message, ["SubscribeURL"] = $"{_engine.Options.BaseUrl}/?Action=ConfirmSubscription&TopicArn={t.Arn}&Token={sub.Token}",
                    ["Timestamp"] = Wire.Iso(_engine.Clock.Now), ["SignatureVersion"] = "1",
                };
                Enqueue(s, t.Arn, sub, payload.ToJsonString(Wire.Options), "{}", null, null, payload["MessageId"]!.GetValue<string>(), now);
            }
            s.Put("sub", sub.Id, sub);
            return (sub.Arn, sub.Confirmed);
        });
        WakeDelivery();
        return new JsonObject { ["SubscriptionArn"] = confirmed || returnArn ? arn : "pending confirmation" };
    }

    private JsonObject ConfirmSubscription(AwsContext c, JsonObject b)
    {
        var (t, _, store) = Open(c, b, "ConfirmSubscription");
        var token = SnsWire.Str(b, "Token") ?? throw Err.Invalid("Token");
        var arn = store.Write(s =>
        {
            var sub = s.List<SubEntity>("sub", t.Name + ":").FirstOrDefault(x => x.Token is not null && CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(x.Token), System.Text.Encoding.UTF8.GetBytes(token)))
                ?? throw Err.Invalid("Token");
            sub.Confirmed = true;
            sub.Token = null;
            s.Put("sub", sub.Id, sub);
            return sub.Arn;
        });
        return new JsonObject { ["SubscriptionArn"] = arn };
    }

    private (SubEntity Sub, TopicRef Topic, TopicEntity TopicEntity, ServiceStore Store) OpenSubscription(AwsContext c, JsonObject b, string action)
    {
        var arn = SnsWire.Str(b, "SubscriptionArn") ?? throw Err.Invalid("SubscriptionArn");
        if (arn == "PendingConfirmation") throw Err.Invalid("SubscriptionArn: Cannot act on a pending confirmation by its placeholder.");
        var topicArn = TopicArnOfSubscription(arn);
        var (account, region, name) = SnsRules.ParseTopicArn(topicArn);
        if (region != c.Region) throw Err.Invalid("SubscriptionArn");
        var store = StoreOf(account, region);
        var (topic, sub) = store.Read(s => (s.Get<TopicEntity>("topic", name), s.Get<SubEntity>("sub", name + ":" + arn.Split(':')[6])));
        Grant(c, action, topicArn, topic?.Policy, account);
        if (topic is null || sub is null) throw Err.NotFound("Subscription does not exist");
        return (sub, new TopicRef(account, region, name), topic, store);
    }

    private JsonObject Unsubscribe(AwsContext c, JsonObject b)
    {
        var (sub, _, _, store) = OpenSubscription(c, b, "Unsubscribe");
        store.Write(s =>
        {
            s.Delete("sub", sub.Id);
            s.Run("DELETE FROM outbox WHERE sub=$s AND status IN ('PENDING','REDRIVE')", ("$s", sub.Arn));
        });
        return new JsonObject();
    }

    private static JsonObject Summary(SubEntity x, TopicRef t) => new()
    {
        ["SubscriptionArn"] = x.Confirmed ? x.Arn : "PendingConfirmation", ["Owner"] = x.Owner, ["Protocol"] = x.Protocol, ["Endpoint"] = x.Endpoint, ["TopicArn"] = t.Arn,
    };

    private JsonObject ListSubscriptions(AwsContext c, JsonObject b)
    {
        Grant(c, "ListSubscriptions", "*", null, c.AccountId);
        var (after, take) = Page(b);
        var all = StoreOf(c.AccountId, c.Region).Read(s => s.List<SubEntity>("sub")).OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
        return Subscriptions(all, after, take, x => new TopicRef(c.AccountId, c.Region, x.Topic));
    }

    private JsonObject ListSubscriptionsByTopic(AwsContext c, JsonObject b)
    {
        var (t, _, store) = Open(c, b, "ListSubscriptionsByTopic");
        var (after, take) = Page(b);
        var all = store.Read(s => s.List<SubEntity>("sub", t.Name + ":")).OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
        return Subscriptions(all, after, take, _ => t);
    }

    private static JsonObject Subscriptions(List<SubEntity> all, string? after, int take, Func<SubEntity, TopicRef> topic)
    {
        var page = all.Where(x => after is null || string.CompareOrdinal(x.Id, after) > 0).Take(take + 1).ToList();
        var result = new JsonObject { ["Subscriptions"] = new JsonArray(page.Take(take).Select(x => (JsonNode)Summary(x, topic(x))).ToArray()) };
        if (page.Count > take) result["NextToken"] = Cursor(page[take - 1].Id);
        return result;
    }

    private JsonObject GetSubscriptionAttributes(AwsContext c, JsonObject b)
    {
        var (sub, t, _, _) = OpenSubscription(c, b, "GetSubscriptionAttributes");
        var a = new JsonObject
        {
            ["SubscriptionArn"] = sub.Arn, ["TopicArn"] = t.Arn, ["Owner"] = sub.Owner, ["Protocol"] = sub.Protocol, ["Endpoint"] = sub.Endpoint,
            ["ConfirmationWasAuthenticated"] = "true", ["PendingConfirmation"] = sub.Confirmed ? "false" : "true",
            ["RawMessageDelivery"] = sub.Raw ? "true" : "false", ["SubscriptionPrincipal"] = $"arn:aws:iam::{sub.Owner}:root",
        };
        foreach (var name in new[] { "FilterPolicy", "FilterPolicyScope", "RedrivePolicy" })
            if (sub.Attributes.TryGetValue(name, out var v) && v.Length > 0) a[name] = v;
        return new JsonObject { ["Attributes"] = a };
    }

    private JsonObject SetSubscriptionAttributes(AwsContext c, JsonObject b)
    {
        var (sub, _, topic, store) = OpenSubscription(c, b, "SetSubscriptionAttributes");
        var name = SnsWire.Str(b, "AttributeName") ?? throw Err.Invalid("AttributeName");
        var value = SnsWire.Str(b, "AttributeValue") ?? "";
        var normalized = SubscriptionAttribute(name, value, sub.Protocol, topic.Fifo);
        store.Write(s =>
        {
            var current = s.Get<SubEntity>("sub", sub.Id) ?? throw Err.NotFound("Subscription does not exist");
            if (normalized.Length == 0) current.Attributes.Remove(name);
            else current.Attributes[name] = normalized;
            if (name == "FilterPolicy" && normalized.Length > 0 && !current.Attributes.ContainsKey("FilterPolicyScope")) current.Attributes["FilterPolicyScope"] = "MessageAttributes";
            if (name == "FilterPolicy" && normalized.Length == 0) current.Attributes.Remove("FilterPolicyScope");
            CheckFilter(current.Attributes);
            s.Put("sub", current.Id, current);
        });
        return new JsonObject();
    }
}
