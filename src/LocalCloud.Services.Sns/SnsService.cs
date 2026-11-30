using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Sns;

/// <summary>The topic service: topics, subscriptions, filter policies and the permissions of a topic.</summary>
public sealed partial class SnsService : IAwsService, IBackgroundWork
{
    internal const string Schema = """
        CREATE TABLE IF NOT EXISTS outbox(
          seq INTEGER PRIMARY KEY AUTOINCREMENT, id TEXT NOT NULL, message_id TEXT NOT NULL, topic TEXT NOT NULL, sub TEXT NOT NULL,
          protocol TEXT NOT NULL, endpoint TEXT NOT NULL, fifo INTEGER NOT NULL, payload TEXT NOT NULL, attrs TEXT, grp TEXT, dedup TEXT,
          status TEXT NOT NULL, attempts INTEGER NOT NULL DEFAULT 0, next_at INTEGER NOT NULL, error TEXT, created INTEGER NOT NULL, done INTEGER);
        CREATE INDEX IF NOT EXISTS outbox_due ON outbox(status, next_at);
        CREATE INDEX IF NOT EXISTS outbox_sub ON outbox(sub, status);
        CREATE INDEX IF NOT EXISTS outbox_topic ON outbox(topic);
        CREATE TABLE IF NOT EXISTS dedup(topic TEXT NOT NULL, key TEXT NOT NULL, message_id TEXT NOT NULL, sequence TEXT NOT NULL, until INTEGER NOT NULL, PRIMARY KEY(topic, key)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS sequences(topic TEXT PRIMARY KEY, last INTEGER NOT NULL) WITHOUT ROWID;
        """;

    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonObject, JsonObject>> _operations;

    public SnsService(EngineServices engine)
    {
        _engine = engine;
        _signingKey = new Lazy<System.Security.Cryptography.RSA>(LoadSigningKey);
        engine.Targets.Register("sns", PublishFromTarget);
        _operations = new(StringComparer.Ordinal)
        {
            ["CreateTopic"] = CreateTopic,
            ["DeleteTopic"] = DeleteTopic,
            ["ListTopics"] = ListTopics,
            ["GetTopicAttributes"] = GetTopicAttributes,
            ["SetTopicAttributes"] = SetTopicAttributes,
            ["TagResource"] = TagResource,
            ["UntagResource"] = UntagResource,
            ["ListTagsForResource"] = ListTagsForResource,
            ["Subscribe"] = Subscribe,
            ["ConfirmSubscription"] = ConfirmSubscription,
            ["Unsubscribe"] = Unsubscribe,
            ["ListSubscriptions"] = ListSubscriptions,
            ["ListSubscriptionsByTopic"] = ListSubscriptionsByTopic,
            ["GetSubscriptionAttributes"] = GetSubscriptionAttributes,
            ["SetSubscriptionAttributes"] = SetSubscriptionAttributes,
            ["Publish"] = Publish,
            ["PublishBatch"] = PublishBatch,
            ["AddPermission"] = AddPermission,
            ["RemovePermission"] = RemovePermission,
            ["LocalCloudListDeliveries"] = ListDeliveries,
            ["LocalCloudTestFilterPolicy"] = TestFilterPolicy,
        };
    }

    public string Name => "sns";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Query];
    public IReadOnlyList<string> Targets { get; } = ["AmazonSimpleNotificationService"];
    public string XmlNamespace => "https://sns.amazonaws.com/doc/2010-03-31/";
    public IReadOnlyCollection<string> Operations => _operations.Keys;

    public async Task HandleAsync(AwsContext c)
    {
        if (!_operations.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("sns", c.Operation);
        var result = handler(c, SnsWire.FromQuery(c.Query.All));
        await c.WriteQueryAsync(c.Operation, SnsWire.ToXml(result));
    }

    // ----- Helpers -----

    internal ServiceStore StoreOf(string account, string region) => _engine.Stores.Get(account, region, "sns", Schema);

    internal sealed record TopicRef(string Account, string Region, string Name)
    {
        public string Arn => $"arn:aws:sns:{Region}:{Account}:{Name}";
    }

    private static TopicRef TopicOf(AwsContext c, JsonObject b, string field = "TopicArn")
    {
        var arn = SnsWire.Str(b, field) ?? throw Err.Invalid(field);
        var (account, region, name) = SnsRules.ParseTopicArn(arn, field);
        if (region != c.Region) throw Err.Invalid(field);
        return new TopicRef(account, region, name);
    }

    private void Grant(AwsContext c, string action, string resource, string? policy, string account)
    {
        try { c.Authorize("sns:" + action, resource, policy is null ? null : Policy.Parse("topic", policy), account); }
        catch (AwsException e) when (e.Code is "AccessDenied" or "AccessDeniedException") { throw Err.Denied(e.Message); }
    }

    /// <summary>Resolves the topic, checks the permission against its policy, then reports a missing topic.</summary>
    private (TopicRef Ref, TopicEntity Topic, ServiceStore Store) Open(AwsContext c, JsonObject b, string action, string field = "TopicArn")
    {
        var t = TopicOf(c, b, field);
        var store = StoreOf(t.Account, t.Region);
        var entity = store.Read(s => s.Get<TopicEntity>("topic", t.Name));
        Grant(c, action, t.Arn, entity?.Policy, t.Account);
        return (t, entity ?? throw Err.NotFound("Topic does not exist"), store);
    }

    private static string TopicArnOfSubscription(string subscriptionArn, string field = "SubscriptionArn")
    {
        var parts = subscriptionArn.Split(':');
        if (parts.Length != 7 || parts[0] != "arn" || parts[2] != "sns" || !Guid.TryParse(parts[6], out _)) throw Err.Invalid(field);
        return string.Join(':', parts.Take(6));
    }

    private static (string? Token, int Take) Page(JsonObject b)
    {
        var token = SnsWire.Str(b, "NextToken");
        if (token is null) return (null, 100);
        try { return (Encoding.UTF8.GetString(Convert.FromBase64String(token)), 100); }
        catch (FormatException) { throw Err.Invalid("NextToken"); }
    }

    private static string Cursor(string last) => Convert.ToBase64String(Encoding.UTF8.GetBytes(last));

    // ----- Topics -----

    private static readonly HashSet<string> CreateAttributes = new(StringComparer.Ordinal)
    {
        "DisplayName", "Policy", "ContentBasedDeduplication", "FifoTopic", "FifoThroughputScope", "SignatureVersion",
    };

    private static string Normalize(string name, string value, bool fifo, bool creating)
    {
        if (!CreateAttributes.Contains(name) || name == "FifoTopic" && !creating) throw Err.Invalid("AttributeName");
        switch (name)
        {
            case "DisplayName":
                return value.Length <= 100 ? value : throw Err.Invalid("DisplayName: Display name must be at most 100 characters.");
            case "Policy":
                if (value.Length == 0) return value;
                try { Policy.Parse("topic", value); }
                catch (AwsException e) { throw Err.Invalid("Policy: " + e.Message); }
                return value;
            case "ContentBasedDeduplication":
                if (!fifo) throw Err.Invalid("AttributeName: ContentBasedDeduplication is only for FIFO topics.");
                return value is "true" or "false" ? value : throw Err.Invalid("ContentBasedDeduplication");
            case "FifoThroughputScope":
                if (!fifo) throw Err.Invalid("AttributeName: FifoThroughputScope is only for FIFO topics.");
                return value is "Topic" or "MessageGroup" ? value : throw Err.Invalid("FifoThroughputScope");
            case "SignatureVersion":
                return value is "1" or "2" ? value : throw Err.Invalid("SignatureVersion");
            default:
                if (value is not ("true" or "false")) throw Err.Invalid("FifoTopic");
                if ((value == "true") != fifo) throw Err.Invalid("Fifo Topic names must end with .fifo and Standard Topic names must not end with .fifo.");
                return value;
        }
    }

    private static void CheckTags(IReadOnlyList<KeyValuePair<string, string>> tags)
    {
        if (tags.Select(t => t.Key).Distinct(StringComparer.Ordinal).Count() != tags.Count) throw Err.Invalid("Tags: Duplicate tag keys.");
        foreach (var (key, value) in tags)
        {
            if (key.Length is 0 or > 128 || value.Length > 256 || key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw Err.Invalid("Tags: A tag key or value is not valid.");
        }
        if (tags.Count > SnsRules.MaxTags) throw Err.Limit("TagLimitExceeded", $"Could not complete request: tag quota of per resource exceeded ({SnsRules.MaxTags}).");
    }

    private JsonObject CreateTopic(AwsContext c, JsonObject b)
    {
        var name = SnsWire.Str(b, "Name") ?? throw Err.Invalid("Name");
        if (!SnsRules.ValidTopicName(name)) throw Err.Invalid("Topic Name");
        var fifo = name.EndsWith(".fifo", StringComparison.Ordinal);
        var supplied = SnsWire.Map(b, "Attributes");
        if (fifo && supplied.GetValueOrDefault("FifoTopic") != "true") throw Err.Invalid("Fifo Topic names must end with .fifo and Standard Topic names must not end with .fifo.");
        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in supplied) attributes[k] = Normalize(k, v, fifo, true);
        if (!fifo) attributes.Remove("FifoTopic");
        var tags = SnsWire.Tags(b, "Tags");
        CheckTags(tags);
        var t = new TopicRef(c.AccountId, c.Region, name);
        Grant(c, "CreateTopic", t.Arn, null, t.Account);
        var store = StoreOf(t.Account, t.Region);
        store.Write(s =>
        {
            if (s.Get<TopicEntity>("topic", name) is { } existing)
            {
                var same = existing.Attributes.Count == attributes.Count && attributes.All(p => existing.Attributes.GetValueOrDefault(p.Key) == p.Value);
                if (!same) throw Err.Invalid("Attributes Reason: Topic already exists with different attributes");
                if (tags.Count > 0 && !tags.OrderBy(x => x.Key, StringComparer.Ordinal).SequenceEqual(existing.Tags.OrderBy(x => x.Key, StringComparer.Ordinal)))
                    throw Err.Invalid("Tags Reason: Topic already exists with different tags");
                return;
            }
            if (s.Scalar<long>("SELECT COUNT(*) FROM documents WHERE kind='topic'") >= 100000) throw Err.Limit("TopicLimitExceeded", "Topic limit exceeded.");
            s.Put("topic", name, new TopicEntity { Name = name, Attributes = attributes, Tags = [.. tags], Created = _engine.Clock.Now.ToUnixTimeMilliseconds() });
        });
        return new JsonObject { ["TopicArn"] = t.Arn };
    }

    private JsonObject DeleteTopic(AwsContext c, JsonObject b)
    {
        var (t, _, store) = OpenOrMissing(c, b, "DeleteTopic");
        store.Write(s =>
        {
            s.Delete("topic", t.Name);
            s.Run("DELETE FROM documents WHERE kind='sub' AND id>=$p AND substr(id,1,length($p))=$p", ("$p", t.Name + ":"));
            s.Run("DELETE FROM outbox WHERE topic=$t", ("$t", t.Arn));
            s.Run("DELETE FROM dedup WHERE topic=$t", ("$t", t.Name));
            s.Run("DELETE FROM sequences WHERE topic=$t", ("$t", t.Name));
        });
        return new JsonObject();
    }

    /// <summary>The same as <see cref="Open"/> for an operation that succeeds when the topic is already gone.</summary>
    private (TopicRef Ref, TopicEntity? Topic, ServiceStore Store) OpenOrMissing(AwsContext c, JsonObject b, string action)
    {
        var t = TopicOf(c, b);
        var store = StoreOf(t.Account, t.Region);
        var entity = store.Read(s => s.Get<TopicEntity>("topic", t.Name));
        Grant(c, action, t.Arn, entity?.Policy, t.Account);
        return (t, entity, store);
    }

    private JsonObject ListTopics(AwsContext c, JsonObject b)
    {
        Grant(c, "ListTopics", "*", null, c.AccountId);
        var (after, take) = Page(b);
        var names = StoreOf(c.AccountId, c.Region).Read(s => s.List<TopicEntity>("topic").Select(t => t.Name).Order(StringComparer.Ordinal).ToList());
        var page = names.Where(n => after is null || string.CompareOrdinal(n, after) > 0).Take(take + 1).ToList();
        var topics = new JsonArray(page.Take(take).Select(n => (JsonNode)new JsonObject { ["TopicArn"] = new TopicRef(c.AccountId, c.Region, n).Arn }).ToArray());
        var result = new JsonObject { ["Topics"] = topics };
        if (page.Count > take) result["NextToken"] = Cursor(page[take - 1]);
        return result;
    }

    private JsonObject GetTopicAttributes(AwsContext c, JsonObject b)
    {
        var (t, topic, store) = Open(c, b, "GetTopicAttributes");
        var (confirmed, pending) = store.Read(s =>
        {
            var subs = s.List<SubEntity>("sub", t.Name + ":");
            return (subs.Count(x => x.Confirmed), subs.Count(x => !x.Confirmed));
        });
        var a = new JsonObject
        {
            ["TopicArn"] = t.Arn,
            ["Owner"] = t.Account,
            ["Policy"] = topic.Policy ?? DefaultPolicy(t),
            ["SubscriptionsConfirmed"] = confirmed.ToString(CultureInfo.InvariantCulture),
            ["SubscriptionsPending"] = pending.ToString(CultureInfo.InvariantCulture),
            ["SubscriptionsDeleted"] = "0",
            ["SignatureVersion"] = topic.Signature,
        };
        if (topic.Attributes.TryGetValue("DisplayName", out var display)) a["DisplayName"] = display;
        if (topic.Fifo)
        {
            a["FifoTopic"] = "true";
            a["ContentBasedDeduplication"] = topic.ContentDedup ? "true" : "false";
            a["FifoThroughputScope"] = topic.Attributes.GetValueOrDefault("FifoThroughputScope", "Topic");
        }
        return new JsonObject { ["Attributes"] = a };
    }

    private static string DefaultPolicy(TopicRef t) => new JsonObject
    {
        ["Version"] = "2008-10-17",
        ["Id"] = "__default_policy_ID",
        ["Statement"] = new JsonArray(new JsonObject
        {
            ["Sid"] = "__default_statement_ID",
            ["Effect"] = "Allow",
            ["Principal"] = new JsonObject { ["AWS"] = "*" },
            ["Action"] = new JsonArray("SNS:GetTopicAttributes", "SNS:SetTopicAttributes", "SNS:AddPermission", "SNS:RemovePermission", "SNS:DeleteTopic", "SNS:Subscribe", "SNS:ListSubscriptionsByTopic", "SNS:Publish"),
            ["Resource"] = t.Arn,
            ["Condition"] = new JsonObject { ["StringEquals"] = new JsonObject { ["AWS:SourceOwner"] = t.Account } },
        }),
    }.ToJsonString(Wire.Options);

    private JsonObject SetTopicAttributes(AwsContext c, JsonObject b)
    {
        var (t, topic, store) = Open(c, b, "SetTopicAttributes");
        var name = SnsWire.Str(b, "AttributeName") ?? throw Err.Invalid("AttributeName");
        var value = SnsWire.Str(b, "AttributeValue") ?? "";
        var normalized = Normalize(name, value, topic.Fifo, false);
        store.Write(s =>
        {
            var current = s.Get<TopicEntity>("topic", t.Name) ?? throw Err.NotFound("Topic does not exist");
            if (normalized.Length == 0 && name is "Policy" or "DisplayName") current.Attributes.Remove(name);
            else current.Attributes[name] = normalized;
            s.Put("topic", t.Name, current);
        });
        return new JsonObject();
    }

    // ----- Tags -----

    private (TopicRef Ref, TopicEntity Topic, ServiceStore Store) OpenResource(AwsContext c, JsonObject b, string action)
    {
        var arn = SnsWire.Str(b, "ResourceArn") ?? throw Err.Invalid("ResourceArn");
        var (account, region, name) = SnsRules.ParseTopicArn(arn, "ResourceArn");
        if (region != c.Region) throw Err.Invalid("ResourceArn");
        var t = new TopicRef(account, region, name);
        var store = StoreOf(account, region);
        var entity = store.Read(s => s.Get<TopicEntity>("topic", name));
        Grant(c, action, t.Arn, entity?.Policy, account);
        return (t, entity ?? throw new AwsException("ResourceNotFound", "Resource does not exist", 404), store);
    }

    private JsonObject TagResource(AwsContext c, JsonObject b)
    {
        var (t, _, store) = OpenResource(c, b, "TagResource");
        var tags = SnsWire.Tags(b, "Tags");
        if (tags.Count == 0) throw Err.Invalid("Tags");
        store.Write(s =>
        {
            var topic = s.Get<TopicEntity>("topic", t.Name) ?? throw new AwsException("ResourceNotFound", "Resource does not exist", 404);
            var merged = topic.Tags.Where(x => tags.All(n => n.Key != x.Key)).Concat(tags).ToList();
            CheckTags(merged);
            topic.Tags = merged;
            s.Put("topic", t.Name, topic);
        });
        return new JsonObject();
    }

    private JsonObject UntagResource(AwsContext c, JsonObject b)
    {
        var (t, _, store) = OpenResource(c, b, "UntagResource");
        var keys = SnsWire.Strings(b, "TagKeys");
        if (keys.Count == 0) throw Err.Invalid("TagKeys");
        store.Write(s =>
        {
            var topic = s.Get<TopicEntity>("topic", t.Name) ?? throw new AwsException("ResourceNotFound", "Resource does not exist", 404);
            topic.Tags = topic.Tags.Where(x => !keys.Contains(x.Key)).ToList();
            s.Put("topic", t.Name, topic);
        });
        return new JsonObject();
    }

    private JsonObject ListTagsForResource(AwsContext c, JsonObject b)
    {
        var (_, topic, _) = OpenResource(c, b, "ListTagsForResource");
        return new JsonObject { ["Tags"] = new JsonArray(topic.Tags.Select(x => (JsonNode)new JsonObject { ["Key"] = x.Key, ["Value"] = x.Value }).ToArray()) };
    }

    // ----- Permissions -----

    private static readonly string[] PermissionActions =
        ["GetTopicAttributes", "SetTopicAttributes", "AddPermission", "RemovePermission", "DeleteTopic", "Subscribe", "ListSubscriptionsByTopic", "Publish", "Receive"];

    private JsonObject AddPermission(AwsContext c, JsonObject b)
    {
        var (t, topic, store) = Open(c, b, "AddPermission");
        var label = SnsWire.Str(b, "Label") ?? throw Err.Invalid("Label");
        var accounts = SnsWire.Strings(b, "AWSAccountId");
        var actions = SnsWire.Strings(b, "ActionName");
        if (label.Length is 0 or > 256 || label.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))) throw Err.Invalid("Label");
        if (accounts.Count == 0 || accounts.Any(a => a.Length != 12 || !a.All(char.IsAsciiDigit))) throw Err.Invalid("AWSAccountId");
        if (actions.Count == 0 || actions.Any(a => !PermissionActions.Contains(a, StringComparer.Ordinal))) throw Err.Invalid("ActionName");
        store.Write(s =>
        {
            var current = s.Get<TopicEntity>("topic", t.Name) ?? throw Err.NotFound("Topic does not exist");
            var doc = JsonNode.Parse(current.Policy ?? DefaultPolicy(t))!.AsObject();
            var statements = doc["Statement"]!.AsArray();
            if (statements.Any(x => x?["Sid"]?.GetValue<string>() == label)) throw Err.Invalid("Statement already exists");
            statements.Add(new JsonObject
            {
                ["Sid"] = label,
                ["Effect"] = "Allow",
                ["Principal"] = new JsonObject { ["AWS"] = new JsonArray(accounts.Select(a => (JsonNode)JsonValue.Create($"arn:aws:iam::{a}:root")!).ToArray()) },
                ["Action"] = new JsonArray(actions.Select(a => (JsonNode)JsonValue.Create("SNS:" + a)!).ToArray()),
                ["Resource"] = t.Arn,
            });
            current.Attributes["Policy"] = doc.ToJsonString(Wire.Options);
            s.Put("topic", t.Name, current);
        });
        return new JsonObject();
    }

    private JsonObject RemovePermission(AwsContext c, JsonObject b)
    {
        var (t, _, store) = Open(c, b, "RemovePermission");
        var label = SnsWire.Str(b, "Label") ?? throw Err.Invalid("Label");
        store.Write(s =>
        {
            var current = s.Get<TopicEntity>("topic", t.Name) ?? throw Err.NotFound("Topic does not exist");
            var doc = JsonNode.Parse(current.Policy ?? DefaultPolicy(t))!.AsObject();
            var statements = doc["Statement"]!.AsArray();
            var index = statements.ToList().FindIndex(x => x?["Sid"]?.GetValue<string>() == label);
            if (index < 0) throw Err.Invalid("Statement does not exist");
            statements.RemoveAt(index);
            current.Attributes["Policy"] = doc.ToJsonString(Wire.Options);
            s.Put("topic", t.Name, current);
        });
        return new JsonObject();
    }
}
