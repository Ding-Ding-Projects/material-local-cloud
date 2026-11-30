using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;
using Microsoft.Data.Sqlite;

namespace LocalCloud.Services.DynamoDb;

/// <summary>Where and when a write happens, for stream records.</summary>
internal sealed record WriteContext(DateTimeOffset Now, string Region, bool ByTtl = false);

/// <summary>Rows of one table and of its indexes. Every call runs inside the caller's session, so one request is one transaction.</summary>
internal static class ItemStore
{
    public static TableDef? Load(ServiceStore.Session s, string name) => s.Get<TableDef>("table", name);
    public static void Save(ServiceStore.Session s, TableDef table) => s.Put("table", table.Name, table);

    public static void CreateTables(ServiceStore.Session s, TableDef t)
    {
        s.Run($"CREATE TABLE {t.ItemsTable}(hk BLOB NOT NULL, rk BLOB NOT NULL, item BLOB NOT NULL, PRIMARY KEY(hk,rk)) WITHOUT ROWID");
        s.Run($"CREATE TABLE {t.StreamTable}(seq INTEGER PRIMARY KEY AUTOINCREMENT, label TEXT NOT NULL, at INTEGER NOT NULL, rec TEXT NOT NULL)");
    }

    public static void CreateIndexTable(ServiceStore.Session s, TableDef t, IndexDef i) =>
        s.Run($"CREATE TABLE {t.IndexTable(i)}(hk BLOB NOT NULL, rk BLOB NOT NULL, thk BLOB NOT NULL, trk BLOB NOT NULL, item BLOB NOT NULL, PRIMARY KEY(hk,rk,thk,trk)) WITHOUT ROWID");

    public static void DropTables(ServiceStore.Session s, TableDef t)
    {
        foreach (var i in t.AllIndexes) s.Run($"DROP TABLE IF EXISTS {t.IndexTable(i)}");
        s.Run($"DROP TABLE IF EXISTS {t.ItemsTable}");
        s.Run($"DROP TABLE IF EXISTS {t.StreamTable}");
    }

    private static byte[] Serialize(IReadOnlyDictionary<string, DValue> item) => Encoding.UTF8.GetBytes(DValue.ItemToJson(item).ToJsonString());
    public static Dictionary<string, DValue> Deserialize(byte[] bytes) => DValue.ItemFromJson((JsonObject)JsonNode.Parse(bytes)!);

    public static Dictionary<string, DValue>? Read(ServiceStore.Session s, TableDef t, RowKey k)
    {
        var bytes = s.Scalar<byte[]>($"SELECT item FROM {t.ItemsTable} WHERE hk=$h AND rk=$r", ("$h", k.Hash), ("$r", k.Range));
        return bytes is null ? null : Deserialize(bytes);
    }

    /// <summary>Stores an item, keeps every index in step and records the stream event, all in the caller's transaction.</summary>
    public static void Put(ServiceStore.Session s, TableDef t, RowKey k, IReadOnlyDictionary<string, DValue>? old, Dictionary<string, DValue> item, WriteContext write)
    {
        s.Run($"INSERT INTO {t.ItemsTable}(hk,rk,item) VALUES($h,$r,$i) ON CONFLICT(hk,rk) DO UPDATE SET item=excluded.item", ("$h", k.Hash), ("$r", k.Range), ("$i", Serialize(item)));
        foreach (var index in t.AllIndexes)
        {
            RemoveIndexRow(s, t, index, k, old);
            if (IndexKey(t, index, item) is { } ik)
                s.Run($"INSERT OR REPLACE INTO {t.IndexTable(index)}(hk,rk,thk,trk,item) VALUES($h,$r,$th,$tr,$i)", ("$h", ik.Hash), ("$r", ik.Range), ("$th", k.Hash), ("$tr", k.Range), ("$i", Serialize(Projected(t, index, item))));
        }
        if (old is null || !SameItem(old, item)) Emit(s, t, old is null ? "INSERT" : "MODIFY", item, old, item, write);
    }

    public static void Remove(ServiceStore.Session s, TableDef t, RowKey k, IReadOnlyDictionary<string, DValue> old, WriteContext write)
    {
        s.Run($"DELETE FROM {t.ItemsTable} WHERE hk=$h AND rk=$r", ("$h", k.Hash), ("$r", k.Range));
        foreach (var index in t.AllIndexes) RemoveIndexRow(s, t, index, k, old);
        Emit(s, t, "REMOVE", old, old, null, write);
    }

    private static bool SameItem(IReadOnlyDictionary<string, DValue> a, IReadOnlyDictionary<string, DValue> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var o) && p.Value.ValueEquals(o));

    private static void RemoveIndexRow(ServiceStore.Session s, TableDef t, IndexDef index, RowKey k, IReadOnlyDictionary<string, DValue>? old)
    {
        if (old is null || IndexKey(t, index, old, false) is not { } ik) return;
        s.Run($"DELETE FROM {t.IndexTable(index)} WHERE hk=$h AND rk=$r AND thk=$th AND trk=$tr", ("$h", ik.Hash), ("$r", ik.Range), ("$th", k.Hash), ("$tr", k.Range));
    }

    /// <summary>The key bytes of an item in an index, or null when the item lacks a key attribute and so is not in the index.</summary>
    public static (byte[] Hash, byte[] Range)? IndexKey(TableDef t, IndexDef index, IReadOnlyDictionary<string, DValue> item, bool validate = true)
    {
        var hashName = index.Keys[0].Name;
        if (!item.TryGetValue(hashName, out var hash)) return null;
        DValue? range = null;
        if (index.Keys.Count > 1 && !item.TryGetValue(index.Keys[1].Name, out range)) return null;
        if (validate)
            foreach (var (key, value) in index.Keys.Zip(new[] { hash, range }.Where(v => v is not null)))
            {
                var expected = t.KeyType(key.Name);
                if (value!.Type != expected)
                    throw AwsException.Invalid($"One or more parameter values were invalid: Type mismatch for Index Key {key.Name} Expected: {expected} Actual: {value.Type} IndexName: {index.Name}");
                if (value.Type == DT.S && value.Str.Length == 0 || value.Type == DT.B && value.Bin.Length == 0)
                    throw AwsException.Invalid($"One or more parameter values were invalid: A value specified for a secondary index key is not supported. The AttributeValue for a key attribute cannot contain an empty {(value.Type == DT.S ? "string" : "binary")} value. IndexName: {index.Name}, IndexKey: {key.Name}");
            }
        return (KeyCodec.Encode(hash), range is null ? [] : KeyCodec.Encode(range));
    }

    public static Dictionary<string, DValue> Projected(TableDef t, IndexDef index, IReadOnlyDictionary<string, DValue> item)
    {
        if (index.ProjectionType == "ALL") return DValue.CloneItem(item);
        var keep = t.Keys.Select(k => k.Name).Concat(index.Keys.Select(k => k.Name)).ToHashSet(StringComparer.Ordinal);
        if (index.ProjectionType == "INCLUDE") keep.UnionWith(index.NonKeyAttributes);
        return item.Where(p => keep.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);
    }

    /// <summary>Adds every existing item to an index that was just created.</summary>
    public static int Backfill(ServiceStore.Session s, TableDef t, IndexDef index, int batch = 1000)
    {
        var count = 0;
        byte[] h = [], r = [];
        var first = true;
        while (true)
        {
            var rows = s.Query($"SELECT hk, rk, item FROM {t.ItemsTable} WHERE {(first ? "1=1" : "(hk,rk) > ($h,$r)")} ORDER BY hk, rk LIMIT {batch}",
                x => (Hash: x.GetFieldValue<byte[]>(0), Range: x.GetFieldValue<byte[]>(1), Item: Deserialize(x.GetFieldValue<byte[]>(2))), ("$h", h), ("$r", r));
            if (rows.Count == 0) return count;
            foreach (var row in rows)
            {
                // Items whose index keys have the wrong type are left out instead of failing the whole build.
                try
                {
                    if (IndexKey(t, index, row.Item) is { } ik)
                        s.Run($"INSERT OR REPLACE INTO {t.IndexTable(index)}(hk,rk,thk,trk,item) VALUES($h,$r,$th,$tr,$i)", ("$h", ik.Hash), ("$r", ik.Range), ("$th", row.Hash), ("$tr", row.Range), ("$i", Serialize(Projected(t, index, row.Item))));
                }
                catch (AwsException) { }
                count++;
            }
            (h, r) = (rows[^1].Hash, rows[^1].Range);
            first = false;
        }
    }

    // ----- streams -----

    private static void Emit(ServiceStore.Session s, TableDef t, string eventName, IReadOnlyDictionary<string, DValue> keySource,
        IReadOnlyDictionary<string, DValue>? old, IReadOnlyDictionary<string, DValue>? item, WriteContext write)
    {
        if (t.ActiveStream is not { } stream) return;
        var keys = t.Keys.ToDictionary(k => k.Name, k => keySource[k.Name], StringComparer.Ordinal);
        var detail = new JsonObject
        {
            ["ApproximateCreationDateTime"] = Wire.Epoch(write.Now),
            ["Keys"] = DValue.ItemToJson(keys),
        };
        var view = stream.ViewType;
        if (item is not null && view is "NEW_IMAGE" or "NEW_AND_OLD_IMAGES") detail["NewImage"] = DValue.ItemToJson(item);
        if (old is not null && view is "OLD_IMAGE" or "NEW_AND_OLD_IMAGES") detail["OldImage"] = DValue.ItemToJson(old);
        detail["SizeBytes"] = DValue.ItemSize(keys) + (item is null ? 0 : DValue.ItemSize(item)) + (old is null ? 0 : DValue.ItemSize(old));
        detail["StreamViewType"] = view;
        var record = new JsonObject
        {
            ["eventID"] = Guid.NewGuid().ToString("N"),
            ["eventName"] = eventName,
            ["eventVersion"] = "1.1",
            ["eventSource"] = "aws:dynamodb",
            ["awsRegion"] = write.Region,
            ["dynamodb"] = detail,
        };
        if (write.ByTtl) record["userIdentity"] = new JsonObject { ["Type"] = "Service", ["PrincipalId"] = "dynamodb.amazonaws.com" };
        s.Run($"INSERT INTO {t.StreamTable}(label,at,rec) VALUES($l,$a,$r)", ("$l", stream.Label), ("$a", write.Now.ToUnixTimeMilliseconds()), ("$r", record.ToJsonString()));
    }

    public static string Sequence(long seq) => seq.ToString("D21");

    /// <summary>Records of one stream after a sequence number, with the sequence number and source ARN filled in.</summary>
    public static List<(long Seq, JsonObject Record)> ReadStream(ServiceStore.Session s, TableDef t, StreamHistory stream, long after, int limit, string arn)
    {
        return s.Query($"SELECT seq, rec FROM {t.StreamTable} WHERE label=$l AND seq>$a ORDER BY seq LIMIT {limit}", r =>
        {
            var seq = r.GetInt64(0);
            var rec = (JsonObject)JsonNode.Parse(r.GetString(1))!;
            ((JsonObject)rec["dynamodb"]!)["SequenceNumber"] = Sequence(seq);
            rec["eventSourceARN"] = arn;
            return (seq, rec);
        }, ("$l", stream.Label), ("$a", after));
    }

    public static long LastStreamSequence(ServiceStore.Session s, TableDef t, StreamHistory stream) =>
        s.Scalar<long?>($"SELECT MAX(seq) FROM {t.StreamTable} WHERE label=$l", ("$l", stream.Label)) ?? 0;
}
