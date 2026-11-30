using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Sqs;

public sealed partial class SqsService
{
    private volatile bool _movesActive = true;

    private JsonObject ListDeadLetterSourceQueues(AwsContext c, JsonObject b)
    {
        var (q, _, store) = Open(c, b, "ListDeadLetterSourceQueues");
        var max = SqsWire.Int(b, "MaxResults");
        if (max is not null and (< 1 or > 1000)) throw SqsFault.Invalid($"Value {max} for parameter MaxResults is invalid. Reason: MaxResults must be an integer between 1 and 1000.");
        var after = FromToken(SqsWire.Str(b, "NextToken"));
        var names = store.Read(s => s.List<QueueEntity>("queue")).Where(x => x.Redrive?.Target == q.Arn).Select(x => x.Name)
            .Where(n => after is null || string.CompareOrdinal(n, after) > 0).Order(StringComparer.Ordinal).ToList();
        var page = names.Take(max ?? 1000).ToList();
        var result = new JsonObject { ["queueUrls"] = new JsonArray(page.Select(n => (JsonNode)JsonValue.Create(Url(new QueueRef(q.Account, q.Region, n)))!).ToArray()) };
        if (max is not null && names.Count > page.Count) result["NextToken"] = Token(page[^1]);
        return result;
    }

    private (QueueRef Ref, QueueEntity? Queue, ServiceStore Store) ByArn(AwsContext c, string arn, string field, string action)
    {
        var q = FromArn(arn, field);
        if (q.Region != c.Region) throw SqsFault.Invalid($"Value {arn} for parameter {field} is invalid. Reason: The queue must be in region {c.Region}.");
        var store = StoreOf(q.Account, q.Region);
        var entity = store.Read(s => s.Get<QueueEntity>("queue", q.Name));
        Grant(c, action, q, entity);
        return (q, entity, store);
    }

    private JsonObject StartMessageMoveTask(AwsContext c, JsonObject b)
    {
        var (src, source, store) = ByArn(c, SqsWire.Str(b, "SourceArn") ?? throw SqsFault.Missing("SourceArn"), "SourceArn", "StartMessageMoveTask");
        if (source is null) throw SqsFault.NotFound("The resource that you specified for the SourceArn parameter doesn't exist.");
        var rate = SqsWire.Int(b, "MaxNumberOfMessagesPerSecond");
        if (rate is not null and (< 1 or > 500)) throw SqsFault.Invalid($"Value {rate} for parameter MaxNumberOfMessagesPerSecond is invalid. Reason: Must be between 1 and 500.");
        string? destination = null;
        if (SqsWire.Str(b, "DestinationArn") is { } destArn)
        {
            var (dest, target, _) = ByArn(c, destArn, "DestinationArn", "SendMessage");
            if (target is null) throw SqsFault.NotFound("The resource that you specified for the DestinationArn parameter doesn't exist.");
            if (target.Fifo != source.Fifo) throw SqsFault.Invalid("The source and destination queues must be the same type.");
            destination = dest.Arn;
        }
        var now = c.Now.ToUnixTimeMilliseconds();
        var handle = Convert.ToBase64String(Guid.NewGuid().ToByteArray()).TrimEnd('=').Replace('/', '_').Replace('+', '-');
        store.Write(s =>
        {
            if (!s.List<QueueEntity>("queue").Any(x => x.Redrive?.Target == src.Arn))
                throw SqsFault.Invalid("Source queue must be configured as a Dead Letter Queue.");
            if (s.Scalar<long>("SELECT COUNT(*) FROM moves WHERE source=$s AND status='RUNNING'", ("$s", src.Arn)) > 0)
                throw SqsFault.Invalid("There is already a task running. Only one active task is allowed for a source queue arn at a given time.");
            var cut = now - source.Retention * 1000L;
            var total = s.Scalar<long>("SELECT COUNT(*) FROM messages WHERE queue=$q AND sent>$cut", ("$q", src.Name), ("$cut", cut));
            s.Run("INSERT INTO moves VALUES($h,$s,$d,$r,'RUNNING',0,$t,NULL,$n)", ("$h", handle), ("$s", src.Arn), ("$d", destination), ("$r", rate), ("$t", total), ("$n", now));
        });
        _movesActive = true;
        return new JsonObject { ["TaskHandle"] = handle };
    }

    private sealed record MoveRow(string Handle, string Source, string? Destination, int? Rate, string Status, long Moved, long Total, string? Reason, long Started);

    private static MoveRow MapMove(Microsoft.Data.Sqlite.SqliteDataReader r) =>
        new(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetInt32(3), r.GetString(4), r.GetInt64(5), r.GetInt64(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetInt64(8));

    private const string MoveColumns = "handle,source,destination,rate,status,moved,total,reason,started";

    private JsonObject ListMessageMoveTasks(AwsContext c, JsonObject b)
    {
        var (src, _, store) = ByArn(c, SqsWire.Str(b, "SourceArn") ?? throw SqsFault.Missing("SourceArn"), "SourceArn", "ListMessageMoveTasks");
        var max = SqsWire.Int(b, "MaxResults") ?? 1;
        if (max is < 1 or > 10) throw SqsFault.Invalid($"Value {max} for parameter MaxResults is invalid. Reason: Must be between 1 and 10.");
        var rows = store.Read(s => s.Query($"SELECT {MoveColumns} FROM moves WHERE source=$s ORDER BY started DESC, rowid DESC LIMIT $l", MapMove, ("$s", src.Arn), ("$l", max)));
        var results = new JsonArray();
        foreach (var m in rows)
        {
            var o = new JsonObject();
            if (m.Status is "RUNNING" or "CANCELLING") o["TaskHandle"] = m.Handle;
            o["Status"] = m.Status;
            o["SourceArn"] = m.Source;
            if (m.Destination is not null) o["DestinationArn"] = m.Destination;
            if (m.Rate is not null) o["MaxNumberOfMessagesPerSecond"] = m.Rate;
            o["ApproximateNumberOfMessagesMoved"] = m.Moved;
            o["ApproximateNumberOfMessagesToMove"] = m.Total;
            if (m.Reason is not null) o["FailureReason"] = m.Reason;
            o["StartedTimestamp"] = m.Started;
            results.Add(o);
        }
        return results.Count == 0 ? new JsonObject() : new JsonObject { ["Results"] = results };
    }

    private JsonObject CancelMessageMoveTask(AwsContext c, JsonObject b)
    {
        var handle = SqsWire.Str(b, "TaskHandle") ?? throw SqsFault.Missing("TaskHandle");
        var store = StoreOf(c.AccountId, c.Region);
        var task = store.Read(s => s.Query($"SELECT {MoveColumns} FROM moves WHERE handle=$h", MapMove, ("$h", handle)).FirstOrDefault())
            ?? throw SqsFault.NotFound("The task handle doesn't exist.");
        var source = FromArn(task.Source, "SourceArn");
        Grant(c, "CancelMessageMoveTask", source, store.Read(s => s.Get<QueueEntity>("queue", source.Name)));
        var moved = store.Write(s =>
        {
            var current = s.Query($"SELECT {MoveColumns} FROM moves WHERE handle=$h", MapMove, ("$h", handle)).First();
            if (current.Status != "RUNNING") throw SqsFault.Invalid("The task is not in the RUNNING state.");
            s.Run("UPDATE moves SET status='CANCELLED' WHERE handle=$h", ("$h", handle));
            return current.Moved;
        });
        return new JsonObject { ["ApproximateNumberOfMessagesMoved"] = moved };
    }

    // ----- Background work: message moves and expiry -----

    public async Task RunAsync(CancellationToken stop)
    {
        var lastSweep = DateTimeOffset.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (_movesActive) Tick();
                if (DateTimeOffset.UtcNow - lastSweep > TimeSpan.FromSeconds(5))
                {
                    lastSweep = DateTimeOffset.UtcNow;
                    Sweep();
                }
            }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
            {
                // A failing pass must not stop the loop; the next pass retries from the stored state.
            }
            try { await Task.Delay(100, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void Tick()
    {
        var any = false;
        foreach (var (account, region) in _engine.Stores.Locations("sqs"))
        {
            var store = StoreOf(account, region);
            var running = store.Read(s => s.Query($"SELECT {MoveColumns} FROM moves WHERE status='RUNNING'", MapMove));
            foreach (var task in running)
            {
                any = true;
                var pulses = new List<string>();
                store.Write(s => Advance(s, task.Handle, account, region, pulses));
                foreach (var key in pulses) _signals.Pulse(key);
            }
        }
        if (!any) _movesActive = false;
    }

    private void Advance(ServiceStore.Session s, string handle, string account, string region, List<string> pulses)
    {
        var task = s.Query($"SELECT {MoveColumns} FROM moves WHERE handle=$h", MapMove, ("$h", handle)).FirstOrDefault();
        if (task is null || task.Status != "RUNNING") return;
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        var source = FromArn(task.Source, "SourceArn");
        var queue = s.Get<QueueEntity>("queue", source.Name);
        long moved = 0;
        void Finish(string status, string? reason = null) =>
            s.Run("UPDATE moves SET status=$st, reason=$r, moved=$m WHERE handle=$h", ("$st", status), ("$r", reason), ("$m", task.Moved + moved), ("$h", handle));
        if (queue is null) { Finish("FAILED", "The source queue no longer exists."); return; }
        var allowed = task.Rate is { } rate ? (long)Math.Ceiling(rate * (now - task.Started) / 1000d) - task.Moved : 1000;
        if (allowed <= 0) return;
        var cut = now - queue.Retention * 1000L;
        var rows = s.Query($"SELECT {RowColumns} FROM messages WHERE queue=$q AND visible<=$now AND sent>$cut ORDER BY seq LIMIT $l", Map, ("$q", source.Name), ("$now", now), ("$cut", cut), ("$l", Math.Min(allowed, 1000)));
        foreach (var row in rows)
        {
            var target = task.Destination ?? row.Source;
            if (target is null) { Finish("FAILED", "A message does not record the queue it came from."); return; }
            var dest = FromArn(target, "DestinationArn");
            if (dest.Account != account || dest.Region != region || s.Get<QueueEntity>("queue", dest.Name) is not { } destination)
            {
                Finish("FAILED", $"The destination queue {target} does not exist.");
                return;
            }
            s.Run("DELETE FROM messages WHERE seq=$s", ("$s", row.Seq));
            row.Sent = now;
            row.Visible = now;
            row.Receives = 0;
            row.FirstReceived = null;
            row.Handle = null;
            row.Source = null;
            if (!destination.Fifo) row.Dedup = null;
            Insert(s, dest.Name, row);
            pulses.Add(dest.Key);
            moved++;
        }
        if (rows.Count == 0 || s.Scalar<long>("SELECT COUNT(*) FROM messages WHERE queue=$q AND visible<=$now AND sent>$cut", ("$q", source.Name), ("$now", now), ("$cut", cut)) == 0) Finish("COMPLETED");
        else s.Run("UPDATE moves SET moved=$m WHERE handle=$h", ("$m", task.Moved + moved), ("$h", handle));
    }

    /// <summary>Removes expired messages and deduplication records so storage does not grow without bound.</summary>
    private void Sweep()
    {
        foreach (var (account, region) in _engine.Stores.Locations("sqs"))
            StoreOf(account, region).Write(s =>
            {
                var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
                foreach (var queue in s.List<QueueEntity>("queue"))
                    s.Run("DELETE FROM messages WHERE queue=$q AND sent<=$cut", ("$q", queue.Name), ("$cut", now - queue.Retention * 1000L));
                s.Run("DELETE FROM dedup WHERE until<=$now", ("$now", now));
                s.Run("DELETE FROM attempts WHERE until<=$now", ("$now", now));
            });
    }
}
