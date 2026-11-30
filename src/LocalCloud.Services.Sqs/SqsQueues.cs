using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Sqs;

public sealed partial class SqsService
{
    private static readonly Dictionary<string, string> Defaults = new(StringComparer.Ordinal)
    {
        ["DelaySeconds"] = "0", ["MaximumMessageSize"] = "1048576", ["MessageRetentionPeriod"] = "345600", ["ReceiveMessageWaitTimeSeconds"] = "0",
        ["VisibilityTimeout"] = "30", ["ContentBasedDeduplication"] = "false", ["DeduplicationScope"] = "queue", ["FifoThroughputLimit"] = "perQueue",
        ["SqsManagedSseEnabled"] = "false", ["Policy"] = "", ["RedrivePolicy"] = "", ["RedriveAllowPolicy"] = "", ["KmsMasterKeyId"] = "",
        ["KmsDataKeyReusePeriodSeconds"] = "300",
    };

    private static string Effective(QueueEntity queue, string name) =>
        name == "FifoQueue" ? (queue.Fifo ? "true" : "false") : queue.Attributes.TryGetValue(name, out var v) ? v : Defaults.GetValueOrDefault(name, "");

    private static void CheckTags(Dictionary<string, string> tags)
    {
        if (tags.Count > 50) throw SqsFault.Invalid("Too many tags. A queue can have at most 50 tags.");
        foreach (var (k, v) in tags)
        {
            if (k.Length is 0 or > 128 || k.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw SqsFault.Invalid($"Tag key {k} is invalid. Keys must be 1 to 128 characters and must not start with aws:.");
            if (v.Length > 256) throw SqsFault.Invalid($"The value of tag {k} is longer than 256 characters.");
        }
    }

    /// <summary>A dead-letter target must exist in the same account and region, have the same queue type and accept the source.</summary>
    private void CheckRedriveTarget(ServiceStore.Session s, QueueRef source, QueueEntity queue)
    {
        if (queue.Redrive is not { } redrive) return;
        var target = FromArn(redrive.Target, "RedrivePolicy");
        if (target.Account != source.Account || target.Region != source.Region || target.Name == source.Name)
            throw SqsFault.AttributeValue("RedrivePolicy", "The dead-letter queue must be another queue in the same account and region.");
        var dead = s.Get<QueueEntity>("queue", target.Name) ?? throw SqsFault.AttributeValue("RedrivePolicy", "Dead-letter target does not exist.");
        if (dead.Fifo != queue.Fifo) throw SqsFault.AttributeValue("RedrivePolicy", "The dead-letter queue must be the same type as the source queue.");
        if (dead.Attributes.TryGetValue("RedriveAllowPolicy", out var allow) && allow.Length > 0)
        {
            var o = JsonNode.Parse(allow)!.AsObject();
            var mode = o["redrivePermission"]!.GetValue<string>();
            var listed = o["sourceQueueArns"] is JsonArray a && a.Any(x => x!.GetValue<string>() == source.Arn);
            if (mode == "denyAll" || mode == "byQueue" && !listed)
                throw SqsFault.AttributeValue("RedrivePolicy", "The dead-letter queue does not allow this source queue to use it.");
        }
    }

    private JsonObject CreateQueue(AwsContext c, JsonObject b)
    {
        var name = SqsWire.Str(b, "QueueName") ?? throw SqsFault.Missing("QueueName");
        if (!ValidName(name)) throw SqsFault.Invalid($"Can only include alphanumeric characters, hyphens, or underscores. 1 to 80 in length (and .fifo for FIFO queues). Got {name}.");
        var requested = SqsWire.StringMap(b, "Attributes");
        var tags = SqsWire.StringMap(b, "tags", "Tags");
        var fifo = name.EndsWith(".fifo", StringComparison.Ordinal);
        if (fifo != (requested.TryGetValue("FifoQueue", out var f) && f == "true"))
            throw SqsFault.Invalid("The name of a FIFO queue must end with .fifo, and a queue with that suffix needs the attribute FifoQueue set to true.");
        var attributes = SqsAttributes.Normalize(requested, fifo, true);
        CheckTags(tags);
        var q = new QueueRef(c.AccountId, c.Region, name);
        Grant(c, "CreateQueue", q, null);
        var now = c.Now;
        _engine.Stores.Get(q.Account, q.Region, "sqs", Schema).Write(s =>
        {
            if (s.Get<QueueEntity>("queue", name) is { } existing)
            {
                foreach (var (k, v) in attributes)
                    if (Effective(existing, k) != v) throw new SqsFault("QueueNameExists", "QueueAlreadyExists", $"A queue already exists with the same name and a different value for attribute {k}.");
                return;
            }
            if (s.Get<DeletedQueue>("deleted", name) is { } gone && now.ToUnixTimeMilliseconds() - gone.AtMs < 60_000)
                throw new SqsFault("QueueDeletedRecently", "AWS.SimpleQueueService.QueueDeletedRecently", "You must wait 60 seconds after deleting a queue before you can create another with the same name.");
            var entity = new QueueEntity { Name = name, Attributes = attributes.Where(p => p.Key != "FifoQueue").ToDictionary(p => p.Key, p => p.Value), Tags = tags, Created = now.ToUnixTimeSeconds(), Modified = now.ToUnixTimeSeconds() };
            if (fifo) entity.Attributes["FifoQueue"] = "true";
            SqsAttributes.CheckCombined(entity);
            CheckRedriveTarget(s, q, entity);
            s.Put("queue", name, entity);
        });
        return new JsonObject { ["QueueUrl"] = Url(q) };
    }

    private sealed record DeletedQueue(long AtMs);

    private JsonObject DeleteQueue(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "DeleteQueue");
        var now = c.Now.ToUnixTimeMilliseconds();
        store.Write(s =>
        {
            s.Delete("queue", q.Name);
            s.Run("DELETE FROM messages WHERE queue=$q", ("$q", q.Name));
            s.Run("DELETE FROM dedup WHERE queue=$q", ("$q", q.Name));
            s.Run("DELETE FROM attempts WHERE queue=$q", ("$q", q.Name));
            s.Put("deleted", q.Name, new DeletedQueue(now));
        });
        _signals.Pulse(q.Key);
        return new JsonObject();
    }

    private static string Token(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    private static string? FromToken(string? token)
    {
        if (token is null) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(token)); }
        catch (FormatException) { throw SqsFault.Invalid("The NextToken is invalid."); }
    }

    private JsonObject ListQueues(AwsContext c, JsonObject b)
    {
        Grant(c, "ListQueues", new QueueRef(c.AccountId, c.Region, "*"), null);
        var prefix = SqsWire.Str(b, "QueueNamePrefix") ?? "";
        var max = SqsWire.Int(b, "MaxResults");
        if (max is not null and (< 1 or > 1000)) throw SqsFault.Invalid($"Value {max} for parameter MaxResults is invalid. Reason: MaxResults must be an integer between 1 and 1000.");
        var after = FromToken(SqsWire.Str(b, "NextToken"));
        var names = StoreOf(c.AccountId, c.Region).Read(s => s.List<QueueEntity>("queue").Select(q => q.Name).ToList())
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && (after is null || string.CompareOrdinal(n, after) > 0)).Order(StringComparer.Ordinal).ToList();
        var limit = max ?? 1000;
        var page = names.Take(limit).ToList();
        var result = new JsonObject();
        if (page.Count > 0) result["QueueUrls"] = new JsonArray(page.Select(n => (JsonNode)JsonValue.Create(Url(new QueueRef(c.AccountId, c.Region, n)))!).ToArray());
        if (max is not null && names.Count > limit) result["NextToken"] = Token(page[^1]);
        return result;
    }

    private JsonObject GetQueueUrl(AwsContext c, JsonObject b)
    {
        var name = SqsWire.Str(b, "QueueName") ?? throw SqsFault.Missing("QueueName");
        var owner = SqsWire.Str(b, "QueueOwnerAWSAccountId") ?? c.AccountId;
        if (owner.Length != 12 || !owner.All(char.IsAsciiDigit)) throw SqsFault.Invalid($"Value {owner} for parameter QueueOwnerAWSAccountId is invalid. Reason: Must be a valid account id.");
        if (!ValidName(name)) throw SqsFault.NoQueue();
        var q = new QueueRef(owner, c.Region, name);
        var entity = StoreOf(owner, c.Region).Read(s => s.Get<QueueEntity>("queue", name));
        Grant(c, "GetQueueUrl", q, entity);
        return entity is null ? throw SqsFault.NoQueue() : new JsonObject { ["QueueUrl"] = Url(q) };
    }

    private JsonObject GetQueueAttributes(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "GetQueueAttributes");
        var names = SqsWire.Strings(b, "AttributeNames");
        foreach (var n in names) if (n != "All" && !SqsAttributes.AllNames.Contains(n)) throw SqsFault.AttributeName(n);
        var now = c.Now.ToUnixTimeMilliseconds();
        var result = new JsonObject();
        store.Read(s =>
        {
            var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            var all = names.Contains("All");
            var cut = now - queue.Retention * 1000L;
            long Count(string where) => s.Scalar<long>($"SELECT COUNT(*) FROM messages WHERE queue=$q AND sent>$cut AND {where}", ("$q", q.Name), ("$cut", cut), ("$now", now));
            void Put(string name, Func<string?> value)
            {
                if (!all && !names.Contains(name)) return;
                if (value() is { } text) result[name] = text;
            }
            Put("ApproximateNumberOfMessages", () => Count("visible<=$now").ToString(CultureInfo.InvariantCulture));
            Put("ApproximateNumberOfMessagesNotVisible", () => Count("visible>$now AND receives>0").ToString(CultureInfo.InvariantCulture));
            Put("ApproximateNumberOfMessagesDelayed", () => Count("visible>$now AND receives=0").ToString(CultureInfo.InvariantCulture));
            Put("CreatedTimestamp", () => queue.Created.ToString(CultureInfo.InvariantCulture));
            Put("LastModifiedTimestamp", () => queue.Modified.ToString(CultureInfo.InvariantCulture));
            Put("QueueArn", () => q.Arn);
            foreach (var name in new[] { "VisibilityTimeout", "MaximumMessageSize", "MessageRetentionPeriod", "DelaySeconds", "ReceiveMessageWaitTimeSeconds" })
                Put(name, () => Effective(queue, name));
            foreach (var name in new[] { "Policy", "RedrivePolicy", "RedriveAllowPolicy", "KmsMasterKeyId" })
                Put(name, () => Effective(queue, name) is { Length: > 0 } v ? v : null);
            Put("SqsManagedSseEnabled", () => Effective(queue, "SqsManagedSseEnabled"));
            Put("KmsDataKeyReusePeriodSeconds", () => queue.Attributes.ContainsKey("KmsMasterKeyId") ? Effective(queue, "KmsDataKeyReusePeriodSeconds") : null);
            foreach (var name in new[] { "FifoQueue", "ContentBasedDeduplication", "DeduplicationScope", "FifoThroughputLimit" })
                Put(name, () => queue.Fifo ? Effective(queue, name) : null);
            return 0;
        });
        return result.Count == 0 ? new JsonObject() : new JsonObject { ["Attributes"] = result };
    }

    private JsonObject SetQueueAttributes(AwsContext c, JsonObject b)
    {
        var (q, queue, store) = Open(c, b, "SetQueueAttributes");
        var attributes = SqsAttributes.Normalize(SqsWire.StringMap(b, "Attributes"), queue.Fifo, false);
        if (attributes.Count == 0) throw SqsFault.Missing("Attribute");
        var now = c.Now;
        store.Write(s =>
        {
            var current = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            foreach (var (k, v) in attributes)
            {
                if (v.Length == 0 && k is "Policy" or "RedrivePolicy" or "RedriveAllowPolicy" or "KmsMasterKeyId") current.Attributes.Remove(k);
                else current.Attributes[k] = v;
            }
            SqsAttributes.CheckCombined(current);
            if (attributes.ContainsKey("RedrivePolicy")) CheckRedriveTarget(s, q, current);
            current.Modified = now.ToUnixTimeSeconds();
            s.Put("queue", q.Name, current);
        });
        // A shorter retention or visibility can make waiting messages available.
        _signals.Pulse(q.Key);
        return new JsonObject();
    }

    private JsonObject PurgeQueue(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "PurgeQueue");
        var now = c.Now.ToUnixTimeMilliseconds();
        store.Write(s =>
        {
            var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            if (queue.LastPurgeMs > 0 && now - queue.LastPurgeMs < 60_000)
                throw new SqsFault("PurgeQueueInProgress", "AWS.SimpleQueueService.PurgeQueueInProgress", "Only one PurgeQueue operation on this queue is allowed every 60 seconds.", 400, 403);
            s.Run("DELETE FROM messages WHERE queue=$q", ("$q", q.Name));
            s.Run("DELETE FROM attempts WHERE queue=$q", ("$q", q.Name));
            queue.LastPurgeMs = now;
            s.Put("queue", q.Name, queue);
        });
        return new JsonObject();
    }

    // ----- Permissions -----

    private static readonly HashSet<string> PermissionActions = new(StringComparer.Ordinal)
    {
        "*", "SendMessage", "ReceiveMessage", "DeleteMessage", "ChangeMessageVisibility", "GetQueueAttributes", "GetQueueUrl", "ListDeadLetterSourceQueues", "PurgeQueue",
    };

    private JsonObject AddPermission(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "AddPermission");
        var label = SqsWire.Str(b, "Label") ?? throw SqsFault.Missing("Label");
        if (label.Length is 0 or > 80 || !label.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) throw SqsFault.Invalid($"Value {label} for parameter Label is invalid. Reason: Can only include alphanumeric characters, hyphens, or underscores. 1 to 80 in length.");
        var accounts = SqsWire.Strings(b, "AWSAccountIds");
        var actions = SqsWire.Strings(b, "Actions");
        if (accounts.Count == 0) throw SqsFault.Missing("AWSAccountId");
        if (actions.Count == 0) throw SqsFault.Missing("ActionName");
        foreach (var a in accounts) if (a.Length != 12 || !a.All(char.IsAsciiDigit)) throw SqsFault.Invalid($"Value {a} for parameter AWSAccountId is invalid. Reason: Must be a valid account id.");
        foreach (var a in actions) if (!PermissionActions.Contains(a)) throw SqsFault.Invalid($"Value {a} for parameter ActionName is invalid. Reason: Please refer to the appropriate WSDL for a list of valid actions.");
        var now = c.Now;
        store.Write(s =>
        {
            var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            var policy = queue.Policy is { } text ? JsonNode.Parse(text)!.AsObject() : new JsonObject { ["Version"] = "2012-10-17", ["Id"] = q.Arn + "/SQSDefaultPolicy", ["Statement"] = new JsonArray() };
            var statements = policy["Statement"] as JsonArray ?? [];
            if (statements.Any(x => x?["Sid"]?.GetValue<string>() == label)) throw SqsFault.Invalid($"Value {label} for parameter Label is invalid. Reason: Already exists.");
            statements.Add(new JsonObject
            {
                ["Sid"] = label, ["Effect"] = "Allow",
                ["Principal"] = new JsonObject { ["AWS"] = new JsonArray(accounts.Select(a => (JsonNode)JsonValue.Create($"arn:aws:iam::{a}:root")!).ToArray()) },
                ["Action"] = new JsonArray(actions.Select(a => (JsonNode)JsonValue.Create(a == "*" ? "sqs:*" : "sqs:" + a)!).ToArray()),
                ["Resource"] = q.Arn,
            });
            policy["Statement"] = statements;
            queue.Attributes["Policy"] = policy.ToJsonString();
            queue.Modified = now.ToUnixTimeSeconds();
            s.Put("queue", q.Name, queue);
        });
        return new JsonObject();
    }

    private JsonObject RemovePermission(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "RemovePermission");
        var label = SqsWire.Str(b, "Label") ?? throw SqsFault.Missing("Label");
        var now = c.Now;
        store.Write(s =>
        {
            var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            var policy = queue.Policy is { } text ? JsonNode.Parse(text)!.AsObject() : null;
            var statements = policy?["Statement"] as JsonArray;
            var match = statements?.FirstOrDefault(x => x?["Sid"]?.GetValue<string>() == label);
            if (match is null) throw SqsFault.Invalid($"Value {label} for parameter Label is invalid. Reason: can't find label.");
            statements!.Remove(match);
            if (statements.Count == 0) queue.Attributes.Remove("Policy");
            else queue.Attributes["Policy"] = policy!.ToJsonString();
            queue.Modified = now.ToUnixTimeSeconds();
            s.Put("queue", q.Name, queue);
        });
        return new JsonObject();
    }

    // ----- Tags -----

    private JsonObject TagQueue(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "TagQueue");
        var tags = SqsWire.StringMap(b, "Tags", "tags");
        if (tags.Count == 0) throw SqsFault.Missing("Tag");
        store.Write(s =>
        {
            var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            foreach (var (k, v) in tags) queue.Tags[k] = v;
            CheckTags(queue.Tags);
            s.Put("queue", q.Name, queue);
        });
        return new JsonObject();
    }

    private JsonObject UntagQueue(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "UntagQueue");
        var keys = SqsWire.Strings(b, "TagKeys");
        if (keys.Count == 0) throw SqsFault.Missing("TagKey");
        store.Write(s =>
        {
            var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            foreach (var k in keys) queue.Tags.Remove(k);
            s.Put("queue", q.Name, queue);
        });
        return new JsonObject();
    }

    private JsonObject ListQueueTags(AwsContext c, JsonObject b)
    {
        var (_, queue, _) = Open(c, b, "ListQueueTags");
        return queue.Tags.Count == 0 ? new JsonObject() : new JsonObject { ["Tags"] = new JsonObject(queue.Tags.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))) };
    }
}
