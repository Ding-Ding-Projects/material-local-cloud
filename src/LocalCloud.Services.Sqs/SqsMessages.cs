using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Sqs;

public sealed partial class SqsService
{
    private const int MaxBatchBytes = 1048576;

    private const string RowColumns = "seq,id,body,md5,attrs,attrs_md5,trace,trace_md5,grp,dedup,sender,sent,visible,receives,first_received,handle,source";

    internal static MessageRow Map(Microsoft.Data.Sqlite.SqliteDataReader r)
    {
        string? Text(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return new MessageRow
        {
            Seq = r.GetInt64(0), Id = r.GetString(1), Body = r.GetString(2), Md5 = r.GetString(3), Attrs = Text(4), AttrsMd5 = Text(5), Trace = Text(6), TraceMd5 = Text(7),
            Group = Text(8), Dedup = Text(9), Sender = r.GetString(10), Sent = r.GetInt64(11), Visible = r.GetInt64(12), Receives = r.GetInt32(13),
            FirstReceived = r.IsDBNull(14) ? null : r.GetInt64(14), Handle = Text(15), Source = Text(16),
        };
    }

    private static long Insert(ServiceStore.Session s, string queue, MessageRow m)
    {
        s.Run("INSERT INTO messages(queue,id,body,md5,attrs,attrs_md5,trace,trace_md5,grp,dedup,sender,sent,visible,receives,first_received,handle,source) VALUES($queue,$id,$body,$md5,$attrs,$attrsmd5,$trace,$tracemd5,$grp,$dedup,$sender,$sent,$visible,$receives,$first,$handle,$source)",
            ("$queue", queue), ("$id", m.Id), ("$body", m.Body), ("$md5", m.Md5), ("$attrs", m.Attrs), ("$attrsmd5", m.AttrsMd5), ("$trace", m.Trace), ("$tracemd5", m.TraceMd5),
            ("$grp", m.Group), ("$dedup", m.Dedup), ("$sender", m.Sender), ("$sent", m.Sent), ("$visible", m.Visible), ("$receives", m.Receives), ("$first", m.FirstReceived),
            ("$handle", m.Handle), ("$source", m.Source));
        return s.Scalar<long>("SELECT last_insert_rowid()");
    }

    private static string Sequence(long seq) => seq.ToString("D18", CultureInfo.InvariantCulture);

    internal static Dictionary<string, MessageAttribute> AttributesOf(MessageRow m) =>
        m.Attrs is null ? new(StringComparer.Ordinal) : JsonSerializer.Deserialize<Dictionary<string, MessageAttribute>>(m.Attrs)!;

    // ----- Validation of one outgoing message -----

    private sealed record Outgoing(string Body, int? Delay, Dictionary<string, MessageAttribute> Attributes, string? Trace, string? Group, string? Dedup, int Size);

    private static bool ValidChars(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var v = rune.Value;
            if (!(v is 0x9 or 0xA or 0xD || v is >= 0x20 and <= 0xD7FF || v is >= 0xE000 and <= 0xFFFD || v >= 0x10000)) return false;
        }
        return true;
    }

    private static Dictionary<string, MessageAttribute> ParseAttributes(JsonObject? node)
    {
        var result = new Dictionary<string, MessageAttribute>(StringComparer.Ordinal);
        if (node is null) return result;
        if (node.Count > 10) throw SqsFault.Invalid("Number of message attributes [" + node.Count + "] exceeds the allowed maximum [10].");
        foreach (var (name, value) in node)
        {
            if (name.Length is 0 or > 256 || !name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' or '.') || name.StartsWith('.') || name.EndsWith('.') || name.Contains("..", StringComparison.Ordinal)
                || name.StartsWith("AWS.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Amazon.", StringComparison.OrdinalIgnoreCase))
                throw SqsFault.Invalid($"Invalid message attribute name '{name}'.");
            if (value is not JsonObject o) throw SqsFault.Invalid($"Message attribute {name} must be an object.");
            var type = SqsWire.Str(o, "DataType") ?? throw SqsFault.Invalid($"The message attribute '{name}' must contain a non-empty message attribute type.");
            var root = type.Split('.')[0];
            if (root is not ("String" or "Number" or "Binary") || type.Length > 256 || type.Split('.').Length > 2) throw SqsFault.Invalid($"The type of message attribute '{name}' is invalid. Must be String, Number or Binary with an optional custom label.");
            var text = SqsWire.Str(o, "StringValue");
            var binary = SqsWire.Str(o, "BinaryValue");
            if (root == "Binary")
            {
                if (binary is null || text is not null) throw SqsFault.Invalid($"The message attribute '{name}' with type 'Binary' must use field 'Binary'.");
                try { if (Convert.FromBase64String(binary).Length == 0) throw SqsFault.Invalid($"Message attribute '{name}' must contain a non-empty value."); }
                catch (FormatException) { throw SqsFault.Invalid($"The binary value of message attribute '{name}' is not valid base64."); }
            }
            else
            {
                if (text is null || binary is not null) throw SqsFault.Invalid($"The message attribute '{name}' with type '{root}' must use field 'String'.");
                if (text.Length == 0) throw SqsFault.Invalid($"Message attribute '{name}' must contain a non-empty value.");
                if (!ValidChars(text)) throw new SqsFault("InvalidMessageContents", "InvalidMessageContents", $"Message attribute '{name}' has characters that are not allowed.");
                if (root == "Number" && !decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) throw SqsFault.Invalid($"Could not cast message attribute '{name}' value to number.");
            }
            result[name] = new MessageAttribute(type, text, binary);
        }
        return result;
    }

    private static Outgoing Prepare(QueueEntity queue, JsonObject m)
    {
        var body = SqsWire.Str(m, "MessageBody");
        if (string.IsNullOrEmpty(body)) throw SqsFault.Missing("MessageBody");
        if (!ValidChars(body)) throw new SqsFault("InvalidMessageContents", "InvalidMessageContents", "Invalid characters found. Valid unicode characters are #x9 | #xA | #xD | #x20 to #xD7FF | #xE000 to #xFFFD | #x10000 to #x10FFFF");
        var attributes = ParseAttributes(m["MessageAttributes"] as JsonObject);
        string? trace = null;
        if (m["MessageSystemAttributes"] is JsonObject system)
            foreach (var (name, value) in system)
            {
                if (name != "AWSTraceHeader") throw SqsFault.AttributeName(name);
                var o = value as JsonObject ?? throw SqsFault.Invalid("A system attribute must be an object.");
                if (SqsWire.Str(o, "DataType") != "String" || SqsWire.Str(o, "StringValue") is not { Length: > 0 and <= 256 } text)
                    throw SqsFault.Invalid("The message system attribute AWSTraceHeader must be a String of at most 256 characters.");
                trace = text;
            }
        var delay = SqsWire.Int(m, "DelaySeconds");
        if (delay is not null and (< 0 or > 900)) throw SqsFault.Invalid($"Value {delay} for parameter DelaySeconds is invalid. Reason: DelaySeconds must be >= 0 and <= 900.");
        var group = SqsWire.Str(m, "MessageGroupId");
        var dedup = SqsWire.Str(m, "MessageDeduplicationId");
        if (queue.Fifo)
        {
            if (delay is not null) throw SqsFault.Invalid($"Value {delay} for parameter DelaySeconds is invalid. Reason: The request include parameter that is not valid for this queue type.");
            if (string.IsNullOrEmpty(group)) throw SqsFault.Missing("MessageGroupId");
            if (group.Length > 128 || !group.All(ch => ch is > ' ' and <= '~')) throw SqsFault.Invalid($"Value {group} for parameter MessageGroupId is invalid. Reason: MessageGroupId can contain up to 128 printable ASCII characters.");
            if (string.IsNullOrEmpty(dedup))
            {
                if (!queue.Flag("ContentBasedDeduplication")) throw SqsFault.Invalid("The queue should either have ContentBasedDeduplication enabled or MessageDeduplicationId provided explicitly.");
                dedup = SqsHashes.ContentDedup(body);
            }
            else if (dedup.Length > 128 || !dedup.All(ch => ch is > ' ' and <= '~')) throw SqsFault.Invalid($"Value {dedup} for parameter MessageDeduplicationId is invalid. Reason: MessageDeduplicationId can contain up to 128 printable ASCII characters.");
        }
        else
        {
            if (!string.IsNullOrEmpty(dedup)) throw SqsFault.Invalid("Value for parameter MessageDeduplicationId is invalid. Reason: The request include parameter that is not valid for this queue type.");
            if (group is { Length: > 128 }) throw SqsFault.Invalid("MessageGroupId can contain up to 128 characters.");
            group = string.IsNullOrEmpty(group) ? null : group;
            dedup = null;
        }
        var size = Encoding.UTF8.GetByteCount(body) + attributes.Sum(p => p.Value.Size(p.Key));
        if (size > queue.MaxSize) throw SqsFault.Invalid($"One or more parameters are invalid. Reason: Message must be shorter than {queue.MaxSize} bytes.");
        return new Outgoing(body, delay, attributes, trace, group, dedup, size);
    }

    private static JsonObject SendResult(string id, string bodyMd5, string? attrsMd5, string? traceMd5, long? seq)
    {
        var o = new JsonObject { ["MD5OfMessageBody"] = bodyMd5, ["MessageId"] = id };
        if (attrsMd5 is not null) o["MD5OfMessageAttributes"] = attrsMd5;
        if (traceMd5 is not null) o["MD5OfMessageSystemAttributes"] = traceMd5;
        if (seq is not null) o["SequenceNumber"] = Sequence(seq.Value);
        return o;
    }

    private static string Sender(AwsContext c) => c.Principal.IsAnonymous ? "ANONYMOUS" : c.Principal.UserId;

    /// <summary>Stores one prepared message in a single transaction, applying FIFO deduplication.</summary>
    private JsonObject Enqueue(ServiceStore store, QueueRef q, Outgoing m, string sender, long now, string? source = null)
    {
        var attrsMd5 = m.Attributes.Count > 0 ? SqsHashes.AttributesMd5(m.Attributes) : null;
        var traceMd5 = m.Trace is null ? null : SqsHashes.AttributesMd5(new Dictionary<string, MessageAttribute> { ["AWSTraceHeader"] = new("String", m.Trace, null) });
        var bodyMd5 = SqsHashes.Md5(m.Body);
        var result = store.Write(s =>
        {
            var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
            string? key = null;
            if (queue.Fifo)
            {
                key = queue.Get("DeduplicationScope", "queue") == "messageGroup" ? m.Group + "\0" + m.Dedup : m.Dedup;
                s.Run("DELETE FROM dedup WHERE queue=$q AND until<=$now", ("$q", q.Name), ("$now", now));
                var seen = s.Query("SELECT id,seq FROM dedup WHERE queue=$q AND key=$k", r => (r.GetString(0), r.GetInt64(1)), ("$q", q.Name), ("$k", key)).FirstOrDefault();
                if (seen != default) return SendResult(seen.Item1, bodyMd5, attrsMd5, traceMd5, seen.Item2);
            }
            var row = new MessageRow
            {
                Id = Guid.NewGuid().ToString(), Body = m.Body, Md5 = bodyMd5,
                Attrs = m.Attributes.Count > 0 ? JsonSerializer.Serialize(m.Attributes) : null, AttrsMd5 = attrsMd5, Trace = m.Trace, TraceMd5 = traceMd5,
                Group = m.Group, Dedup = m.Dedup, Sender = sender, Sent = now, Source = source,
                Visible = now + (queue.Fifo ? queue.Delay : m.Delay ?? queue.Delay) * 1000L,
            };
            var seq = Insert(s, q.Name, row);
            if (key is not null) s.Run("INSERT INTO dedup VALUES($q,$k,$id,$seq,$until)", ("$q", q.Name), ("$k", key), ("$id", row.Id), ("$seq", seq), ("$until", now + 300_000));
            return SendResult(row.Id, bodyMd5, attrsMd5, traceMd5, queue.Fifo ? seq : null);
        });
        _signals.Pulse(q.Key);
        return result;
    }

    private JsonObject SendMessage(AwsContext c, JsonObject b)
    {
        var (q, queue, store) = Open(c, b, "SendMessage");
        return Enqueue(store, q, Prepare(queue, b), Sender(c), c.Now.ToUnixTimeMilliseconds());
    }

    // ----- Batches -----

    private static JsonArray BatchEntries(JsonObject b)
    {
        var entries = b["Entries"] as JsonArray ?? [];
        if (entries.Count == 0) throw new SqsFault("EmptyBatchRequest", "AWS.SimpleQueueService.EmptyBatchRequest", "There should be at least one entry in the batch request.");
        if (entries.Count > 10) throw new SqsFault("TooManyEntriesInBatchRequest", "AWS.SimpleQueueService.TooManyEntriesInBatchRequest", "Maximum number of entries per request are 10.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var id = entry is JsonObject o ? SqsWire.Str(o, "Id") : null;
            if (id is null || id.Length is 0 or > 80 || !id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_'))
                throw new SqsFault("InvalidBatchEntryId", "AWS.SimpleQueueService.InvalidBatchEntryId", "A batch entry id can only contain alphanumeric characters, hyphens and underscores. It can be at most 80 letters long.");
            if (!ids.Add(id)) throw new SqsFault("BatchEntryIdsNotDistinct", "AWS.SimpleQueueService.BatchEntryIdsNotDistinct", $"Id {id} repeated.");
        }
        return entries;
    }

    private static JsonObject Failure(string id, SqsFault f) => new() { ["Id"] = id, ["SenderFault"] = true, ["Code"] = f.QueryCode, ["Message"] = f.Message };

    private static JsonObject Batch(JsonObject b, Func<JsonObject, JsonObject> each)
    {
        var successful = new JsonArray();
        var failed = new JsonArray();
        foreach (var entry in BatchEntries(b))
        {
            var o = entry!.AsObject();
            var id = SqsWire.Str(o, "Id")!;
            try
            {
                var r = each(o);
                r["Id"] = id;
                successful.Add(r);
            }
            catch (SqsFault f) { failed.Add(Failure(id, f)); }
        }
        return new JsonObject { ["Successful"] = successful, ["Failed"] = failed };
    }

    private JsonObject SendMessageBatch(AwsContext c, JsonObject b)
    {
        var (q, queue, store) = Open(c, b, "SendMessage");
        var successful = new JsonArray();
        var failed = new JsonArray();
        var prepared = new List<(string Id, Outgoing Message)>();
        foreach (var entry in BatchEntries(b))
        {
            var o = entry!.AsObject();
            var id = SqsWire.Str(o, "Id")!;
            try { prepared.Add((id, Prepare(queue, o))); }
            catch (SqsFault f) { failed.Add(Failure(id, f)); }
        }
        if (prepared.Sum(p => p.Message.Size) > MaxBatchBytes)
            throw new SqsFault("BatchRequestTooLong", "AWS.SimpleQueueService.BatchRequestTooLong", $"Batch requests cannot be longer than {MaxBatchBytes} bytes.");
        var now = c.Now.ToUnixTimeMilliseconds();
        foreach (var (id, message) in prepared)
        {
            var r = Enqueue(store, q, message, Sender(c), now);
            r["Id"] = id;
            successful.Add(r);
        }
        return new JsonObject { ["Successful"] = successful, ["Failed"] = failed };
    }

    // ----- Receiving -----

    private static string NewHandle(string queue) => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{queue}|{Guid.NewGuid():N}|{Guid.NewGuid():N}"));

    private static void CheckHandle(string handle, string queue)
    {
        try
        {
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(handle)).Split('|');
            if (parts.Length == 3 && parts[0] == queue && handle.Length <= 1024) return;
        }
        catch (FormatException) { }
        throw new SqsFault("ReceiptHandleIsInvalid", "ReceiptHandleIsInvalid", "The input receipt handle is invalid.");
    }

    private sealed class ReceiveOutcome
    {
        public List<MessageRow> Rows { get; } = [];
        public long? NextVisible { get; set; }
        public List<string> Pulses { get; } = [];
    }

    /// <summary>Takes up to <paramref name="max"/> visible messages in one transaction, so no two receivers get the same message.</summary>
    private ReceiveOutcome ReceiveRows(ServiceStore.Session s, QueueRef q, int max, int? visibilityOverride, string? attempt, long now)
    {
        var outcome = new ReceiveOutcome();
        var queue = s.Get<QueueEntity>("queue", q.Name) ?? throw SqsFault.NoQueue();
        var cut = now - queue.Retention * 1000L;
        if (attempt is not null)
        {
            s.Run("DELETE FROM attempts WHERE queue=$q AND until<=$now", ("$q", q.Name), ("$now", now));
            if (s.Query("SELECT handles FROM attempts WHERE queue=$q AND attempt=$a", r => r.GetString(0), ("$q", q.Name), ("$a", attempt)).FirstOrDefault() is { } stored)
            {
                foreach (var handle in JsonSerializer.Deserialize<List<string>>(stored)!)
                    outcome.Rows.AddRange(s.Query($"SELECT {RowColumns} FROM messages WHERE queue=$q AND handle=$h AND sent>$cut", Map, ("$q", q.Name), ("$h", handle), ("$cut", cut)));
                if (outcome.Rows.Count > 0) return outcome;
            }
        }

        var locked = new HashSet<string>(StringComparer.Ordinal);
        if (queue.Fifo)
            foreach (var g in s.Query("SELECT DISTINCT grp FROM messages WHERE queue=$q AND visible>$now AND receives>0 AND sent>$cut AND grp IS NOT NULL", r => r.GetString(0), ("$q", q.Name), ("$now", now), ("$cut", cut)))
                locked.Add(g);
        var visibility = (visibilityOverride ?? queue.Visibility) * 1000L;
        var redrive = queue.Redrive;
        QueueEntity? dead = null;
        QueueRef? deadRef = null;
        if (redrive is { } rd && FromArn(rd.Target, "RedrivePolicy") is { } target && target.Account == q.Account && target.Region == q.Region)
        {
            dead = s.Get<QueueEntity>("queue", target.Name);
            deadRef = target;
        }

        long after = 0;
        for (var round = 0; round < 20 && outcome.Rows.Count < max; round++)
        {
            var batch = s.Query($"SELECT {RowColumns} FROM messages WHERE queue=$q AND visible<=$now AND sent>$cut AND seq>$after ORDER BY seq LIMIT 100", Map,
                ("$q", q.Name), ("$now", now), ("$cut", cut), ("$after", after));
            if (batch.Count == 0) break;
            foreach (var row in batch)
            {
                after = row.Seq;
                if (outcome.Rows.Count >= max) break;
                if (queue.Fifo && row.Group is { } group && locked.Contains(group)) continue;
                if (redrive is { } rd2 && dead is not null && deadRef is not null && row.Receives >= rd2.MaxReceives)
                {
                    row.Visible = now;
                    row.Receives = 0;
                    row.FirstReceived = null;
                    row.Handle = null;
                    row.Source = q.Arn;
                    s.Run("DELETE FROM messages WHERE seq=$s", ("$s", row.Seq));
                    Insert(s, deadRef.Name, row);
                    outcome.Pulses.Add(deadRef.Key);
                    continue;
                }
                row.Receives++;
                row.FirstReceived ??= now;
                row.Visible = now + visibility;
                row.Handle = NewHandle(q.Name);
                s.Run("UPDATE messages SET receives=$r, first_received=$f, visible=$v, handle=$h WHERE seq=$s", ("$r", row.Receives), ("$f", row.FirstReceived), ("$v", row.Visible), ("$h", row.Handle), ("$s", row.Seq));
                outcome.Rows.Add(row);
                if (queue.Fifo && row.Group is { } taken) locked.Remove(taken);
            }
            if (batch.Count < 100) break;
        }
        if (attempt is not null && outcome.Rows.Count > 0)
            s.Run("INSERT OR REPLACE INTO attempts VALUES($q,$a,$u,$h)", ("$q", q.Name), ("$a", attempt), ("$u", now + 300_000), ("$h", JsonSerializer.Serialize(outcome.Rows.Select(r => r.Handle).ToList())));
        if (outcome.Rows.Count == 0)
            outcome.NextVisible = s.Scalar<long?>("SELECT MIN(visible) FROM messages WHERE queue=$q AND visible>$now AND sent>$cut", ("$q", q.Name), ("$now", now), ("$cut", cut));
        return outcome;
    }

    /// <summary>Receives with optional long polling. Waiting uses the queue signal, never a polling loop.</summary>
    internal async Task<List<MessageRow>> PollAsync(QueueRef q, int max, TimeSpan wait, int? visibilityOverride, string? attempt, CancellationToken cancel)
    {
        var store = StoreOf(q.Account, q.Region);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            var wake = _signals.Wait(q.Key);
            var outcome = store.Write(s => ReceiveRows(s, q, max, visibilityOverride, attempt, _engine.Clock.Now.ToUnixTimeMilliseconds()));
            foreach (var key in outcome.Pulses) _signals.Pulse(key);
            if (outcome.Rows.Count > 0 || wait <= TimeSpan.Zero) return outcome.Rows;
            var left = wait - timer.Elapsed;
            if (left <= TimeSpan.Zero) return outcome.Rows;
            if (outcome.NextVisible is { } next) left = TimeSpan.FromMilliseconds(Math.Min(left.TotalMilliseconds, Math.Max(1, next - _engine.Clock.Now.ToUnixTimeMilliseconds() + 5)));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            await Task.WhenAny(wake, Task.Delay(left, stop.Token));
            await stop.CancelAsync();
            cancel.ThrowIfCancellationRequested();
        }
    }

    private static bool NameSelected(string name, List<string> selectors) =>
        selectors.Any(x => x is "All" or ".*" || x == name || x.EndsWith(".*", StringComparison.Ordinal) && name.StartsWith(x[..^1], StringComparison.Ordinal));

    private JsonObject MessageJson(QueueRef q, MessageRow m, List<string> systemNames, List<string> attributeNames)
    {
        var o = new JsonObject { ["MessageId"] = m.Id, ["ReceiptHandle"] = m.Handle, ["MD5OfBody"] = m.Md5, ["Body"] = m.Body };
        var system = new JsonObject();
        void Put(string name, string? value)
        {
            if (value is not null && (systemNames.Contains("All") || systemNames.Contains(name))) system[name] = value;
        }
        Put("SenderId", m.Sender);
        Put("SentTimestamp", m.Sent.ToString(CultureInfo.InvariantCulture));
        Put("ApproximateReceiveCount", m.Receives.ToString(CultureInfo.InvariantCulture));
        Put("ApproximateFirstReceiveTimestamp", m.FirstReceived?.ToString(CultureInfo.InvariantCulture));
        Put("SequenceNumber", StoreOfFifo(q, m));
        Put("MessageDeduplicationId", m.Dedup);
        Put("MessageGroupId", m.Group);
        Put("AWSTraceHeader", m.Trace);
        Put("DeadLetterQueueSourceArn", m.Source);
        if (system.Count > 0) o["Attributes"] = system;
        var attributes = AttributesOf(m).Where(p => NameSelected(p.Key, attributeNames)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        if (attributes.Count > 0)
        {
            o["MD5OfMessageAttributes"] = SqsHashes.AttributesMd5(attributes);
            var map = new JsonObject();
            foreach (var (name, a) in attributes.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var v = new JsonObject { ["DataType"] = a.Type };
                if (a.IsBinary) v["BinaryValue"] = a.Binary; else v["StringValue"] = a.String;
                map[name] = v;
            }
            o["MessageAttributes"] = map;
        }
        return o;
    }

    private static string? StoreOfFifo(QueueRef q, MessageRow m) => m.Group is not null && m.Dedup is not null ? Sequence(m.Seq) : null;

    private async Task<JsonObject> ReceiveMessage(AwsContext c, JsonObject b)
    {
        var (q, queue, _) = Open(c, b, "ReceiveMessage");
        var max = SqsWire.Int(b, "MaxNumberOfMessages") ?? 1;
        if (max is < 1 or > 10) throw SqsFault.Invalid($"Value {max} for parameter MaxNumberOfMessages is invalid. Reason: Must be between 1 and 10, if provided.");
        var wait = SqsWire.Int(b, "WaitTimeSeconds") ?? queue.WaitSeconds;
        if (wait is < 0 or > 20) throw SqsFault.Invalid($"Value {wait} for parameter WaitTimeSeconds is invalid. Reason: Must be >= 0 and <= 20, if provided.");
        var visibility = SqsWire.Int(b, "VisibilityTimeout");
        if (visibility is not null and (< 0 or > 43200)) throw SqsFault.Invalid($"Value {visibility} for parameter VisibilityTimeout is invalid. Reason: Must be between 0 and 43200, if provided.");
        var attempt = SqsWire.Str(b, "ReceiveRequestAttemptId");
        if (attempt is not null)
        {
            if (!queue.Fifo) throw SqsFault.Invalid("The parameter ReceiveRequestAttemptId is only valid for FIFO queues.");
            if (attempt.Length is 0 or > 128 || !attempt.All(ch => ch is > ' ' and <= '~')) throw SqsFault.Invalid($"Value {attempt} for parameter ReceiveRequestAttemptId is invalid. Reason: It can contain up to 128 printable ASCII characters.");
        }
        var systemNames = SqsWire.Strings(b, "MessageSystemAttributeNames").Concat(SqsWire.Strings(b, "AttributeNames")).ToList();
        foreach (var n in systemNames)
            if (n != "All" && n is not ("SenderId" or "SentTimestamp" or "ApproximateReceiveCount" or "ApproximateFirstReceiveTimestamp" or "SequenceNumber" or "MessageDeduplicationId" or "MessageGroupId" or "AWSTraceHeader" or "DeadLetterQueueSourceArn"))
                throw SqsFault.AttributeName(n);
        var attributeNames = SqsWire.Strings(b, "MessageAttributeNames");
        var rows = await PollAsync(q, max, TimeSpan.FromSeconds(wait), visibility, attempt, c.Cancel);
        var result = new JsonObject();
        if (rows.Count > 0) result["Messages"] = new JsonArray(rows.Select(r => (JsonNode)MessageJson(q, r, systemNames, attributeNames)).ToArray());
        return result;
    }

    // ----- Deleting and extending -----

    private static bool Delete(ServiceStore.Session s, string queue, string handle)
    {
        CheckHandle(handle, queue);
        return s.Run("DELETE FROM messages WHERE queue=$q AND handle=$h", ("$q", queue), ("$h", handle)) > 0;
    }

    private JsonObject DeleteMessage(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "DeleteMessage");
        var handle = SqsWire.Str(b, "ReceiptHandle") ?? throw SqsFault.Missing("ReceiptHandle");
        store.Write(s => Delete(s, q.Name, handle));
        return new JsonObject();
    }

    private JsonObject DeleteMessageBatch(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "DeleteMessage");
        return Batch(b, e =>
        {
            var handle = SqsWire.Str(e, "ReceiptHandle") ?? throw SqsFault.Missing("ReceiptHandle");
            store.Write(s => Delete(s, q.Name, handle));
            return new JsonObject();
        });
    }

    private static void Extend(ServiceStore.Session s, QueueRef q, string handle, int? seconds, long now, List<string> pulses)
    {
        CheckHandle(handle, q.Name);
        if (seconds is null) throw SqsFault.Missing("VisibilityTimeout");
        if (seconds is < 0 or > 43200) throw SqsFault.Invalid($"Value {seconds} for parameter VisibilityTimeout is invalid. Reason: Must be between 0 and 43200, if provided.");
        var row = s.Query($"SELECT {RowColumns} FROM messages WHERE queue=$q AND handle=$h", Map, ("$q", q.Name), ("$h", handle)).FirstOrDefault();
        if (row is null || row.Visible <= now)
            throw new SqsFault("MessageNotInflight", "AWS.SimpleQueueService.MessageNotInflight", "Message does not exist or is not available for visibility timeout change.");
        if (now + seconds.Value * 1000L - (row.FirstReceived ?? now) > 43_200_000)
            throw SqsFault.Invalid($"Value {seconds} for parameter VisibilityTimeout is invalid. Reason: Total VisibilityTimeout for the message is beyond the limit [43200 seconds].");
        s.Run("UPDATE messages SET visible=$v WHERE seq=$s", ("$v", now + seconds.Value * 1000L), ("$s", row.Seq));
        if (seconds == 0) pulses.Add(q.Key);
    }

    private JsonObject ChangeMessageVisibility(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "ChangeMessageVisibility");
        var handle = SqsWire.Str(b, "ReceiptHandle") ?? throw SqsFault.Missing("ReceiptHandle");
        var seconds = SqsWire.Int(b, "VisibilityTimeout");
        var now = c.Now.ToUnixTimeMilliseconds();
        var pulses = new List<string>();
        store.Write(s => Extend(s, q, handle, seconds, now, pulses));
        foreach (var p in pulses) _signals.Pulse(p);
        return new JsonObject();
    }

    private JsonObject ChangeMessageVisibilityBatch(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "ChangeMessageVisibility");
        var now = c.Now.ToUnixTimeMilliseconds();
        var pulses = new List<string>();
        var result = Batch(b, e =>
        {
            var handle = SqsWire.Str(e, "ReceiptHandle") ?? throw SqsFault.Missing("ReceiptHandle");
            var seconds = SqsWire.Int(e, "VisibilityTimeout");
            store.Write(s => Extend(s, q, handle, seconds, now, pulses));
            return new JsonObject();
        });
        foreach (var p in pulses) _signals.Pulse(p);
        return result;
    }
}
