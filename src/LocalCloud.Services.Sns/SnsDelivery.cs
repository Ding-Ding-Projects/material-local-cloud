using System.Globalization;
using LocalCloud.Core;
using Microsoft.Data.Sqlite;

namespace LocalCloud.Services.Sns;

/// <summary>One stored delivery: a message for one subscription, with its retry state.</summary>
internal sealed class OutboxRow
{
    public long Seq { get; set; }
    public string Id { get; set; } = "";
    public string MessageId { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Sub { get; set; } = "";
    public string Protocol { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public bool Fifo { get; set; }
    public string Payload { get; set; } = "";
    public string? Attrs { get; set; }
    public string? Group { get; set; }
    public string? Dedup { get; set; }
    public string Status { get; set; } = "";
    public int Attempts { get; set; }
    public long NextAt { get; set; }
    public string? Error { get; set; }
    public long Created { get; set; }
}

public sealed partial class SnsService
{
    /// <summary>Attempts before a delivery goes to the dead-letter queue, or fails when none is set.</summary>
    internal const int MaxAttempts = 10;

    private const string OutboxColumns = "seq, id, message_id, topic, sub, protocol, endpoint, fifo, payload, attrs, grp, dedup, status, attempts, next_at, error, created";
    private readonly SemaphoreSlim _pass = new(1, 1);
    private volatile bool _hasWork = true;

    private static OutboxRow MapRow(SqliteDataReader r) => new()
    {
        Seq = r.GetInt64(0), Id = r.GetString(1), MessageId = r.GetString(2), Topic = r.GetString(3), Sub = r.GetString(4), Protocol = r.GetString(5), Endpoint = r.GetString(6),
        Fifo = r.GetInt64(7) != 0, Payload = r.GetString(8), Attrs = r.IsDBNull(9) ? null : r.GetString(9), Group = r.IsDBNull(10) ? null : r.GetString(10),
        Dedup = r.IsDBNull(11) ? null : r.GetString(11), Status = r.GetString(12), Attempts = r.GetInt32(13), NextAt = r.GetInt64(14), Error = r.IsDBNull(15) ? null : r.GetString(15),
        Created = r.GetInt64(16),
    };

    private void WakeDelivery() => _hasWork = true;

    public async Task RunAsync(CancellationToken stop)
    {
        var lastSweep = DateTimeOffset.MinValue;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (_hasWork) await DeliverDueAsync(stop);
                if (DateTimeOffset.UtcNow - lastSweep > TimeSpan.FromSeconds(5))
                {
                    lastSweep = DateTimeOffset.UtcNow;
                    Cleanup();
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

    /// <summary>Runs one delivery pass and the cleanup now. Checks use it after moving the clock.</summary>
    public void Sweep()
    {
        DeliverDueAsync(CancellationToken.None).GetAwaiter().GetResult();
        Cleanup();
    }

    private async Task DeliverDueAsync(CancellationToken stop)
    {
        await _pass.WaitAsync(stop);
        try
        {
            for (var round = 0; round < 50; round++)
            {
                var handled = 0;
                var pending = 0L;
                foreach (var (account, region) in _engine.Stores.Locations("sns"))
                {
                    var store = StoreOf(account, region);
                    var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
                    var due = store.Read(s => s.Query(
                        $"SELECT {OutboxColumns} FROM outbox WHERE status IN ('PENDING','REDRIVE') AND next_at<=$now AND (fifo=0 OR seq=(SELECT MIN(seq) FROM outbox x WHERE x.sub=outbox.sub AND x.status IN ('PENDING','REDRIVE'))) ORDER BY seq LIMIT 100",
                        MapRow, ("$now", now)));
                    foreach (var row in due)
                    {
                        stop.ThrowIfCancellationRequested();
                        await DeliverOneAsync(store, row, account, stop);
                        handled++;
                    }
                    pending += store.Read(s => s.Scalar<long>("SELECT COUNT(*) FROM outbox WHERE status IN ('PENDING','REDRIVE')"));
                }
                _hasWork = pending > 0;
                if (handled == 0) return;
            }
        }
        finally { _pass.Release(); }
    }

    private async Task DeliverOneAsync(ServiceStore store, OutboxRow row, string account, CancellationToken stop)
    {
        var redrive = row.Status == "REDRIVE";
        var target = row.Endpoint;
        var attributes = new Dictionary<string, (string Type, string Value)>(StringComparer.Ordinal);
        if (row.Attrs is { Length: > 2 })
            foreach (var (name, node) in System.Text.Json.Nodes.JsonNode.Parse(row.Attrs)!.AsObject())
                attributes[name] = (node!["Type"]!.GetValue<string>(), node["Value"]!.GetValue<string>());
        if (redrive)
        {
            var sub = store.Read(s => s.Get<SubEntity>("sub", SubKey(row.Sub)));
            if (sub?.Redrive is not { } policy) { Finish(store, row, "FAILED", row.Error, row.Attempts); return; }
            target = System.Text.Json.Nodes.JsonNode.Parse(policy)!["deadLetterTargetArn"]!.GetValue<string>();
            attributes["ERROR_CODE"] = ("String", "DeliveryFailed");
            attributes["ERROR_MESSAGE"] = ("String", (row.Error ?? "The delivery failed.")[..Math.Min(256, (row.Error ?? "The delivery failed.").Length)]);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await _engine.Targets.SendAsync(new TargetDispatcher.Delivery
            {
                TargetArn = target, SourceArn = row.Topic, SourceService = "sns", Payload = row.Payload, MessageGroupId = row.Group, DeduplicationId = row.Dedup,
                Attributes = attributes, Caller = Principal.Service("sns", account),
            }, timeout.Token);
            Finish(store, row, redrive ? "DLQ" : "DONE", null, row.Attempts + 1);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            var attempts = row.Attempts + 1;
            var error = e.Message.Length > 500 ? e.Message[..500] : e.Message;
            if (attempts >= MaxAttempts)
            {
                var hasRedrive = !redrive && store.Read(s => s.Get<SubEntity>("sub", SubKey(row.Sub)))?.Redrive is not null;
                if (hasRedrive)
                {
                    store.Write(s => s.Run("UPDATE outbox SET status='REDRIVE', attempts=0, next_at=$n, error=$e WHERE seq=$s", ("$n", _engine.Clock.Now.ToUnixTimeMilliseconds()), ("$e", error), ("$s", row.Seq)));
                    return;
                }
                Finish(store, row, "FAILED", error, attempts);
                return;
            }
            var delay = Math.Min(Math.Pow(2, attempts - 1), 60) * 1000;
            store.Write(s => s.Run("UPDATE outbox SET attempts=$a, next_at=$n, error=$e WHERE seq=$s",
                ("$a", attempts), ("$n", _engine.Clock.Now.ToUnixTimeMilliseconds() + (long)delay), ("$e", error), ("$s", row.Seq)));
        }
    }

    private void Finish(ServiceStore store, OutboxRow row, string status, string? error, int attempts) =>
        store.Write(s => s.Run("UPDATE outbox SET status=$st, attempts=$a, error=$e, done=$d WHERE seq=$s",
            ("$st", status), ("$a", attempts), ("$e", error), ("$d", _engine.Clock.Now.ToUnixTimeMilliseconds()), ("$s", row.Seq)));

    private static string SubKey(string subscriptionArn)
    {
        var parts = subscriptionArn.Split(':');
        return parts[5] + ":" + parts[6];
    }

    /// <summary>Removes old finished deliveries and expired deduplication records so storage stays bounded.</summary>
    private void Cleanup()
    {
        foreach (var (account, region) in _engine.Stores.Locations("sns"))
            StoreOf(account, region).Write(s =>
            {
                var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
                s.Run("DELETE FROM outbox WHERE status NOT IN ('PENDING','REDRIVE') AND done<=$cut", ("$cut", now - 86_400_000L));
                s.Run("DELETE FROM outbox WHERE status NOT IN ('PENDING','REDRIVE') AND seq <= COALESCE((SELECT seq FROM outbox WHERE status NOT IN ('PENDING','REDRIVE') ORDER BY seq DESC LIMIT 1 OFFSET 10000), 0)");
                s.Run("DELETE FROM dedup WHERE until<=$now", ("$now", now));
            });
    }

    /// <summary>The recent deliveries of a topic with their state, for tools that show delivery status.</summary>
    internal IReadOnlyList<OutboxRow> Deliveries(string account, string region, string topicArn, int limit = 200) =>
        StoreOf(account, region).Read(s => s.Query($"SELECT {OutboxColumns} FROM outbox WHERE topic=$t ORDER BY seq DESC LIMIT $l", MapRow, ("$t", topicArn), ("$l", limit)));
}
