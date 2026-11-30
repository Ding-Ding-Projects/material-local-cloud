using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.Sns;

public sealed partial class SnsService
{
    private sealed record Outgoing(string Message, string? Subject, bool Structured, SortedDictionary<string, MessageAttr> Attributes, string? Group, string? Dedup);

    [GeneratedRegex(@"^[\x21-\x7e]{1,128}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,80}$")]
    private static partial Regex EntryId();

    private Outgoing Prepare(TopicEntity topic, JsonObject m)
    {
        var message = SnsWire.Str(m, "Message");
        if (string.IsNullOrEmpty(message)) throw Err.Invalid("Empty message");
        var subject = SnsRules.Subject(SnsWire.Str(m, "Subject"));
        var structure = SnsWire.Str(m, "MessageStructure");
        if (structure is not null && structure != "json") throw Err.Invalid("MessageStructure");
        if (structure == "json")
        {
            try
            {
                if (JsonNode.Parse(message) is not JsonObject o || SnsWire.Str(o, "default") is null) throw Err.Invalid("Message Structure - No default entry in JSON message body");
                if (o.Any(p => p.Value is not JsonValue v || !v.TryGetValue<string>(out _))) throw Err.Invalid("Message Structure - JSON message body failed to parse");
            }
            catch (System.Text.Json.JsonException) { throw Err.Invalid("Message Structure - JSON message body failed to parse"); }
        }
        var attributes = SnsRules.Attributes(SnsWire.MessageAttrs(m));
        if (SnsRules.Size(message, attributes) > SnsRules.MaxMessageBytes) throw Err.Invalid("Message too long");
        var group = SnsWire.Str(m, "MessageGroupId");
        var dedup = SnsWire.Str(m, "MessageDeduplicationId");
        if (topic.Fifo)
        {
            if (group is null) throw Err.InvalidValue("The request must contain the parameter MessageGroupId.");
            if (!IdPattern().IsMatch(group)) throw Err.Invalid("MessageGroupId");
            if (dedup is null)
            {
                if (!topic.ContentDedup) throw Err.InvalidValue("The topic should either have ContentBasedDeduplication enabled or MessageDeduplicationId provided explicitly");
                dedup = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(message)));
            }
            else if (!IdPattern().IsMatch(dedup)) throw Err.Invalid("MessageDeduplicationId");
        }
        else if (group is not null || dedup is not null) throw Err.Invalid("MessageGroupId: The MessageGroupId and MessageDeduplicationId parameters are only supported for FIFO topics.");
        return new Outgoing(message, subject.Length == 0 ? null : subject, structure == "json", attributes, group, dedup);
    }

    private JsonObject Publish(AwsContext c, JsonObject b)
    {
        if (SnsWire.Str(b, "PhoneNumber") is not null) throw Err.Invalid("PhoneNumber: Text messages are not delivered by this local engine.");
        if (SnsWire.Str(b, "TopicArn") is null && SnsWire.Str(b, "TargetArn") is { } target) b["TopicArn"] = target;
        var (t, topic, store) = Open(c, b, "Publish");
        var (id, sequence) = PublishCore(t, topic, store, Prepare(topic, b));
        var result = new JsonObject { ["MessageId"] = id };
        if (sequence is not null) result["SequenceNumber"] = sequence;
        return result;
    }

    private JsonObject PublishBatch(AwsContext c, JsonObject b)
    {
        var (t, topic, store) = Open(c, b, "Publish");
        var entries = b["PublishBatchRequestEntries"] as JsonArray ?? [];
        if (entries.Count == 0) throw new AwsException("EmptyBatchRequest", "The batch request doesn't contain any entries.");
        if (entries.Count > 10) throw new AwsException("TooManyEntriesInBatchRequest", "The batch request contains more entries than permissible.");
        var ids = entries.Select(e => e is JsonObject o ? SnsWire.Str(o, "Id") : null).ToList();
        if (ids.Any(i => i is null || !EntryId().IsMatch(i))) throw new AwsException("InvalidBatchEntryId", "The Id of a batch entry in a batch request doesn't abide by the specification.");
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Count) throw new AwsException("BatchEntryIdsNotDistinct", "Two or more batch entries in the request have the same Id.");
        var total = entries.Sum(e => EntrySize(e!.AsObject()));
        if (total > SnsRules.MaxMessageBytes) throw new AwsException("BatchRequestTooLong", "The length of all the messages put together is more than the limit.");
        var successful = new JsonArray();
        var failed = new JsonArray();
        foreach (var node in entries)
        {
            var entry = node!.AsObject();
            var id = SnsWire.Str(entry, "Id")!;
            try
            {
                var (messageId, sequence) = PublishCore(t, topic, store, Prepare(topic, entry));
                var ok = new JsonObject { ["Id"] = id, ["MessageId"] = messageId };
                if (sequence is not null) ok["SequenceNumber"] = sequence;
                successful.Add(ok);
            }
            catch (AwsException e)
            {
                failed.Add(new JsonObject { ["Id"] = id, ["Code"] = e.Code, ["Message"] = e.Message, ["SenderFault"] = "true" });
            }
        }
        return new JsonObject { ["Successful"] = successful, ["Failed"] = failed };
    }

    private static long EntrySize(JsonObject entry)
    {
        try { return SnsRules.Size(SnsWire.Str(entry, "Message") ?? "", SnsWire.MessageAttrs(entry)); }
        catch (AwsException) { return 0; }
    }

    /// <summary>Accepts a message from another service. The topic policy decides for a service principal.</summary>
    private Task<string?> PublishFromTarget(TargetDispatcher.Delivery d, CancellationToken cancel)
    {
        TopicRef t;
        try
        {
            var (account, region, name) = SnsRules.ParseTopicArn(d.TargetArn, "TargetArn");
            t = new TopicRef(account, region, name);
        }
        catch (AwsException e) { throw new AwsException("InvalidParameterValue", e.Message); }
        var store = StoreOf(t.Account, t.Region);
        var topic = store.Read(s => s.Get<TopicEntity>("topic", t.Name)) ?? throw Err.NotFound("Topic does not exist");
        var mode = _engine.Options.IamMode;
        if (mode != IamMode.Off)
        {
            var sourceAccount = d.SourceArn.Split(':') is { Length: 6 } p && p[4].Length > 0 ? p[4] : d.Caller?.AccountId ?? t.Account;
            var principal = d.Caller ?? Principal.Service(d.SourceService, sourceAccount);
            var context = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["aws:SourceArn"] = [d.SourceArn], ["aws:SourceAccount"] = [sourceAccount],
                ["aws:CurrentTime"] = [_engine.Clock.Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)],
            };
            var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest
            {
                Principal = principal, Action = "sns:Publish", Resource = t.Arn, ResourceAccount = t.Account,
                ResourcePolicy = topic.Policy is { } text ? Policy.Parse("topic", text) : null, Context = context,
            });
            if (!decision.Allowed && mode == IamMode.Enforce)
                throw new AwsException("AuthorizationError", $"{principal.Arn} is not authorized to perform: sns:Publish on resource: {t.Arn}", 403);
        }
        var attributes = SnsRules.Attributes(d.Attributes.ToDictionary(p => p.Key, p => new MessageAttr(p.Value.Type, p.Value.Value), StringComparer.Ordinal));
        string? group = null, dedup = null;
        if (topic.Fifo)
        {
            group = d.MessageGroupId ?? throw Err.InvalidValue("A FIFO topic needs a message group id.");
            dedup = d.DeduplicationId ?? (topic.ContentDedup ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(d.Payload))) : throw Err.InvalidValue("A FIFO topic needs a deduplication id."));
        }
        if (SnsRules.Size(d.Payload, attributes) > SnsRules.MaxMessageBytes) throw Err.Invalid("Message too long");
        var (id, _) = PublishCore(t, topic, store, new Outgoing(d.Payload, null, false, attributes, group, dedup));
        return Task.FromResult<string?>(id);
    }

    // ----- Fan-out -----

    private (string MessageId, string? Sequence) PublishCore(TopicRef t, TopicEntity topic, ServiceStore store, Outgoing m)
    {
        var now = _engine.Clock.Now;
        var nowMs = now.ToUnixTimeMilliseconds();
        var result = store.Write<(string, string?, bool)>(s =>
        {
            string? sequence = null;
            var messageId = Guid.NewGuid().ToString();
            if (topic.Fifo)
            {
                var hit = s.Query("SELECT message_id, sequence FROM dedup WHERE topic=$t AND key=$k AND until>$now", r => (r.GetString(0), r.GetString(1)),
                    ("$t", t.Name), ("$k", m.Dedup!), ("$now", nowMs)).FirstOrDefault();
                if (hit.Item1 is not null) return (hit.Item1, hit.Item2, false);
                s.Run("INSERT INTO sequences(topic, last) VALUES($t, 1) ON CONFLICT(topic) DO UPDATE SET last = last + 1", ("$t", t.Name));
                var n = s.Scalar<long>("SELECT last FROM sequences WHERE topic=$t", ("$t", t.Name));
                sequence = (10000000000000000000UL + (ulong)n * 1000UL).ToString(CultureInfo.InvariantCulture);
                s.Run("INSERT OR REPLACE INTO dedup(topic, key, message_id, sequence, until) VALUES($t, $k, $m, $q, $u)",
                    ("$t", t.Name), ("$k", m.Dedup!), ("$m", messageId), ("$q", sequence), ("$u", nowMs + 300_000));
            }
            var timestamp = Wire.Iso(now);
            foreach (var sub in s.List<SubEntity>("sub", t.Name + ":").Where(x => x.Confirmed))
            {
                var text = Pick(m, sub.Protocol);
                if (!Matches(sub, m, text)) continue;
                Enqueue(s, t.Arn, sub, Render(t, topic, sub, m, text, messageId, sequence, timestamp), sub.Raw ? RawAttributes(m) : "{}", m.Group, m.Dedup, messageId, nowMs);
            }
            return (messageId, sequence, true);
        });
        if (result.Item3) WakeDelivery();
        return (result.Item1, result.Item2);
    }

    private static string Pick(Outgoing m, string protocol)
    {
        if (!m.Structured) return m.Message;
        var o = JsonNode.Parse(m.Message)!.AsObject();
        return SnsWire.Str(o, protocol) ?? SnsWire.Str(o, "default")!;
    }

    private static bool Matches(SubEntity sub, Outgoing m, string text)
    {
        if (sub.Filter is not { } policyText) return true;
        var policy = JsonNode.Parse(policyText)!.AsObject();
        return sub.BodyScope ? SnsFilter.MatchesBody(policy, text) : SnsFilter.MatchesAttributes(policy, m.Attributes);
    }

    private static string RawAttributes(Outgoing m) =>
        new JsonObject(m.Attributes.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, new JsonObject { ["Type"] = p.Value.Type, ["Value"] = p.Value.Value }))).ToJsonString(Wire.Options);

    private string Render(TopicRef t, TopicEntity topic, SubEntity sub, Outgoing m, string text, string messageId, string? sequence, string timestamp)
    {
        if (sub.Raw) return text;
        var signatureVersion = topic.Signature;
        var envelope = new JsonObject { ["Type"] = "Notification", ["MessageId"] = messageId };
        if (sequence is not null) envelope["SequenceNumber"] = sequence;
        envelope["TopicArn"] = t.Arn;
        if (m.Subject is not null) envelope["Subject"] = m.Subject;
        envelope["Message"] = text;
        envelope["Timestamp"] = timestamp;
        envelope["SignatureVersion"] = signatureVersion;
        envelope["Signature"] = Sign(text, messageId, m.Subject, timestamp, t.Arn, signatureVersion);
        envelope["SigningCertURL"] = $"{_engine.Options.BaseUrl}/SimpleNotificationService-local.pem";
        envelope["UnsubscribeURL"] = $"{_engine.Options.BaseUrl}/?Action=Unsubscribe&SubscriptionArn={sub.Arn}";
        if (m.Attributes.Count > 0)
            envelope["MessageAttributes"] = new JsonObject(m.Attributes.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, new JsonObject { ["Type"] = p.Value.Type, ["Value"] = p.Value.Value })));
        if (sub.Protocol != "lambda") return envelope.ToJsonString(Wire.Options);
        var record = new JsonObject
        {
            ["EventSource"] = "aws:sns", ["EventVersion"] = "1.0", ["EventSubscriptionArn"] = sub.Arn,
            ["Sns"] = new JsonObject
            {
                ["Type"] = "Notification", ["MessageId"] = messageId, ["TopicArn"] = t.Arn, ["Subject"] = m.Subject, ["Message"] = text, ["Timestamp"] = timestamp,
                ["SignatureVersion"] = signatureVersion, ["Signature"] = envelope["Signature"]!.DeepClone(), ["SigningCertUrl"] = envelope["SigningCertURL"]!.DeepClone(),
                ["UnsubscribeUrl"] = envelope["UnsubscribeURL"]!.DeepClone(),
                ["MessageAttributes"] = new JsonObject(m.Attributes.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, new JsonObject { ["Type"] = p.Value.Type, ["Value"] = p.Value.Value }))),
            },
        };
        return new JsonObject { ["Records"] = new JsonArray(record) }.ToJsonString(Wire.Options);
    }

    private static void Enqueue(ServiceStore.Session s, string topicArn, SubEntity sub, string payload, string attributes, string? group, string? dedup, string messageId, long now) =>
        s.Run("INSERT INTO outbox(id, message_id, topic, sub, protocol, endpoint, fifo, payload, attrs, grp, dedup, status, attempts, next_at, created) VALUES($i, $m, $t, $s, $p, $e, $f, $pl, $a, $g, $d, 'PENDING', 0, $n, $n)",
            ("$i", Guid.NewGuid().ToString()), ("$m", messageId), ("$t", topicArn), ("$s", sub.Arn), ("$p", sub.Protocol), ("$e", sub.Endpoint), ("$f", group is null ? 0 : 1),
            ("$pl", payload), ("$a", attributes), ("$g", group), ("$d", dedup), ("$n", now));

    // ----- Signing -----

    private readonly Lazy<RSA> _signingKey;

    /// <summary>The public half of the local signing key. Signatures come from this local key, never from a real certificate.</summary>
    public string SigningPublicKeyPem() => _signingKey.Value.ExportSubjectPublicKeyInfoPem();

    private RSA LoadSigningKey()
    {
        var file = Path.Combine(_engine.Options.DataFolder, "sns-signing.key");
        var rsa = RSA.Create(2048);
        if (File.Exists(file))
        {
            rsa.ImportPkcs8PrivateKey(_engine.Keys.Open(File.ReadAllText(file), "sns-signing"), out _);
            return rsa;
        }
        Directory.CreateDirectory(_engine.Options.DataFolder);
        var temp = file + "." + Guid.NewGuid().ToString("N");
        File.WriteAllText(temp, _engine.Keys.Seal(rsa.ExportPkcs8PrivateKey(), "sns-signing"));
        try { File.Move(temp, file); }
        catch (IOException) when (File.Exists(file))
        {
            File.Delete(temp);
            rsa.ImportPkcs8PrivateKey(_engine.Keys.Open(File.ReadAllText(file), "sns-signing"), out _);
        }
        return rsa;
    }

    internal static string StringToSign(string message, string messageId, string? subject, string timestamp, string topicArn)
    {
        var sb = new StringBuilder();
        sb.Append("Message\n").Append(message).Append('\n').Append("MessageId\n").Append(messageId).Append('\n');
        if (subject is not null) sb.Append("Subject\n").Append(subject).Append('\n');
        sb.Append("Timestamp\n").Append(timestamp).Append('\n').Append("TopicArn\n").Append(topicArn).Append('\n').Append("Type\nNotification\n");
        return sb.ToString();
    }

    private string Sign(string message, string messageId, string? subject, string timestamp, string topicArn, string version)
    {
        var data = Encoding.UTF8.GetBytes(StringToSign(message, messageId, subject, timestamp, topicArn));
        var hash = version == "2" ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1;
        lock (_signingKey) return Convert.ToBase64String(_signingKey.Value.SignData(data, hash, RSASignaturePadding.Pkcs1));
    }
}
