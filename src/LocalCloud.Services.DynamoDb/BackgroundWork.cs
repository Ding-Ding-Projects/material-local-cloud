using System.Diagnostics;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed partial class DynamoDbService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan TtlInterval = TimeSpan.FromSeconds(1);
    private const int TtlBatch = 500;
    private int _clockMoved;

    /// <summary>Index backfill, time-to-live expiry and stream trimming. Time comes from the engine clock.</summary>
    public async Task RunAsync(CancellationToken stop)
    {
        using var wake = new SemaphoreSlim(0);
        void Moved() { Interlocked.Exchange(ref _clockMoved, 1); try { wake.Release(); } catch (ObjectDisposedException) { } }
        _engine.Clock.Moved += Moved;
        var ttl = Stopwatch.StartNew();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var runTtl = ttl.Elapsed >= TtlInterval || Interlocked.Exchange(ref _clockMoved, 0) == 1;
                    if (runTtl) ttl.Restart();
                    Pass(runTtl);
                }
                catch (Exception e) when (e is not OperationCanceledException && !stop.IsCancellationRequested)
                {
                    _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "dynamodb", "background", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, []));
                }
                try { await wake.WaitAsync(Tick, stop); }
                catch (OperationCanceledException) { break; }
            }
        }
        finally { _engine.Clock.Moved -= Moved; }
    }

    /// <summary>One sweep over every table that exists. Public for tests that move the clock and want the result at once.</summary>
    internal void Pass(bool runTtl = true)
    {
        foreach (var (account, region) in _engine.Stores.Locations("dynamodb"))
        {
            var store = StoreFor(account, region);
            foreach (var table in store.Read(s => s.List<TableDef>("table")))
            {
                if (table.Gsis.Any(g => g.Backfilling)) Backfill(store, table.Name);
                if (runTtl && table.TtlEnabled && table.TtlAttribute is not null) Expire(store, table, region);
                if (runTtl && table.Streams.Count > 0) Trim(store, table);
            }
        }
    }

    private static void Backfill(ServiceStore store, string name) => store.Write(s =>
    {
        if (ItemStore.Load(s, name) is not { } t) return;
        foreach (var index in t.Gsis.Where(g => g.Backfilling))
        {
            ItemStore.Backfill(s, t, index);
            index.Backfilling = false;
            index.Status = "ACTIVE";
        }
        ItemStore.Save(s, t);
    });

    private void Expire(ServiceStore store, TableDef table, string region)
    {
        var now = _engine.Clock.Now;
        var seconds = now.ToUnixTimeSeconds();
        var due = new List<RowKey>();
        byte[] h = [], r = [];
        var first = true;
        while (due.Count < TtlBatch)
        {
            var rows = store.Read(s => s.Query($"SELECT hk, rk, item FROM {table.ItemsTable} WHERE {(first ? "1=1" : "(hk,rk) > ($h,$r)")} ORDER BY hk, rk LIMIT 500",
                x => (Hash: x.GetFieldValue<byte[]>(0), Range: x.GetFieldValue<byte[]>(1), Item: x.GetFieldValue<byte[]>(2)), ("$h", h), ("$r", r)));
            if (rows.Count == 0) break;
            foreach (var row in rows)
                if (Expired(ItemStore.Deserialize(row.Item), table.TtlAttribute!, seconds)) due.Add(new RowKey(row.Hash, row.Range, "", DValue.S("")));
            (h, r) = (rows[^1].Hash, rows[^1].Range);
            first = false;
            if (rows.Count < 500) break;
        }
        if (due.Count == 0) return;
        var write = new WriteContext(now, region, true);
        store.Write(s =>
        {
            if (ItemStore.Load(s, table.Name) is not { } current || !current.TtlEnabled) return;
            foreach (var key in due.Take(TtlBatch))
                if (ItemStore.Read(s, current, key) is { } item && Expired(item, current.TtlAttribute!, seconds))
                    ItemStore.Remove(s, current, key, item, write);
        });
    }

    internal static bool Expired(IReadOnlyDictionary<string, DValue> item, string attribute, long seconds) =>
        item.TryGetValue(attribute, out var v) && v.Type == DT.N && v.Num <= DNumber.From(seconds) && v.Num.Sign > 0;

    private void Trim(ServiceStore store, TableDef table)
    {
        var cutoff = _engine.Clock.Now - StreamRetention;
        store.Write(s =>
        {
            if (ItemStore.Load(s, table.Name) is not { } current) return;
            var newest = s.Scalar<long?>($"SELECT MAX(seq) FROM {current.StreamTable} WHERE at<$c", ("$c", cutoff.ToUnixTimeMilliseconds()));
            if (newest is null) return;
            s.Run($"DELETE FROM {current.StreamTable} WHERE at<$c", ("$c", cutoff.ToUnixTimeMilliseconds()));
            foreach (var h in current.Streams) h.TrimmedThrough = Math.Max(h.TrimmedThrough, newest.Value);
            ItemStore.Save(s, current);
        });
    }
}
