using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed partial class DynamoDbService
{
    private const int MaxPageBytes = 1024 * 1024;
    private const int Chunk = 256;

    private sealed record Row(byte[] Hash, byte[] Range, byte[] TableHash, byte[] TableRange, byte[] Blob);

    private JsonNode Query(AwsContext c) => Read(c, false);
    private JsonNode Scan(AwsContext c) => Read(c, true);

    private static void PathsOf(Node node, List<PathNode> into)
    {
        switch (node)
        {
            case PathNode p: into.Add(p); break;
            case FuncNode f: foreach (var a in f.Args) PathsOf(a, into); break;
            case CmpNode x: PathsOf(x.Left, into); PathsOf(x.Right, into); break;
            case BetweenNode b: PathsOf(b.Value, into); PathsOf(b.Low, into); PathsOf(b.High, into); break;
            case InNode i: PathsOf(i.Value, into); foreach (var o in i.Options) PathsOf(o, into); break;
            case LogicNode l: PathsOf(l.Left, into); PathsOf(l.Right, into); break;
            case NotNode n: PathsOf(n.Inner, into); break;
            case ArithNode a: PathsOf(a.Left, into); PathsOf(a.Right, into); break;
        }
    }

    private static ulong Fnv(byte[] bytes)
    {
        var h = 14695981039346656037UL;
        foreach (var b in bytes) { h ^= b; h *= 1099511628211UL; }
        return h;
    }

    private JsonNode Read(AwsContext c, bool scan)
    {
        var req = c.Json;
        RejectLegacy(req, LegacyReadParameters);
        var name = TableNameOf(req.Text("TableName"));
        var table = StoreOf(c).Read(s => Load(s, name));
        var indexName = req.Text("IndexName");
        IndexDef? index = null;
        if (indexName is not null)
        {
            index = table.FindIndex(indexName) ?? throw AwsException.Invalid($"The table does not have the specified index: {indexName}");
            if (index.Status != "ACTIVE") throw AwsException.Invalid($"The index {indexName} is not ready; it is still being created.");
        }
        var consistent = req.Flag("ConsistentRead") ?? false;
        if (consistent && index is { Local: false }) throw AwsException.Invalid("Consistent reads are not supported on global secondary indexes");
        var limit = req.Number("Limit");
        if (limit is < 1) throw AwsException.Invalid($"1 validation error detected: Value '{limit}' at 'limit' failed to satisfy constraint: Member must have value greater than or equal to 1");

        var ctx = ContextOf(req);
        var projection = ProjectionOf(req, ctx);
        var select = req.Text("Select");
        if (select is not (null or "ALL_ATTRIBUTES" or "ALL_PROJECTED_ATTRIBUTES" or "SPECIFIC_ATTRIBUTES" or "COUNT"))
            throw AwsException.Invalid($"1 validation error detected: Value '{select}' at 'select' failed to satisfy constraint: Member must satisfy enum value set: [SPECIFIC_ATTRIBUTES, COUNT, ALL_ATTRIBUTES, ALL_PROJECTED_ATTRIBUTES]");
        if (select == "ALL_PROJECTED_ATTRIBUTES" && index is null) throw AwsException.Invalid("ALL_PROJECTED_ATTRIBUTES can be used only when Querying using an IndexName");
        if (select == "SPECIFIC_ATTRIBUTES" && projection is null) throw AwsException.Invalid("1 validation error detected: SPECIFIC_ATTRIBUTES requires either ProjectionExpression or AttributesToGet");
        if (projection is not null && select is "ALL_ATTRIBUTES" or "ALL_PROJECTED_ATTRIBUTES" or "COUNT")
            throw AwsException.Invalid($"Cannot specify the AttributesToGet when choosing to get {select}");
        if (select == "ALL_ATTRIBUTES" && index is { Local: false, ProjectionType: not "ALL" })
            throw AwsException.Invalid($"One or more parameter values were invalid: Select type ALL_ATTRIBUTES is not supported for global secondary index {index.Name} because its projection type is not ALL");
        var filter = req.Text("FilterExpression") is { } f ? ExpressionParser.Condition(f, ctx, "FilterExpression") : null;

        // The names the key of the read is made of: the table keys, plus the index keys when an index is used.
        var keyNames = (index?.Keys.Select(k => k.Name) ?? []).Concat(table.Keys.Select(k => k.Name)).Distinct().ToList();
        string hashName = index?.Keys[0].Name ?? table.HashName;
        string? rangeName = index is not null ? (index.Keys.Count > 1 ? index.Keys[1].Name : null) : table.RangeName;

        KeyCondition? key = null;
        if (!scan)
        {
            var text = req.Text("KeyConditionExpression") ?? throw AwsException.Invalid("Either the KeyConditions or KeyConditionExpression parameter must be specified in the request.");
            var node = ExpressionParser.Condition(text, ctx, "KeyConditionExpression");
            key = KeyCondition.Analyze(node, hashName, table.KeyType(hashName), rangeName, rangeName is null ? null : table.KeyType(rangeName));
            if (filter is not null)
            {
                var paths = new List<PathNode>();
                PathsOf(filter, paths);
                var offending = paths.FirstOrDefault(p => p.Parts.Count == 1 && (p.Root == hashName || p.Root == rangeName));
                if (offending is not null) throw AwsException.Invalid($"Filter Expression can only contain non-primary key attributes: Primary key attribute: {offending.Root}");
            }
        }
        var segment = req.Number("Segment");
        var total = req.Number("TotalSegments");
        if (scan)
        {
            if ((segment is null) != (total is null)) throw AwsException.Invalid("The TotalSegments and Segment parameters must be used together");
            if (total is < 1 or > 1_000_000) throw AwsException.Invalid($"1 validation error detected: Value '{total}' at 'totalSegments' failed to satisfy constraint: Member must have value between 1 and 1000000");
            if (segment < 0 || segment >= total) throw AwsException.Invalid($"The Segment parameter is zero-based and must be less than parameter TotalSegments: Segment: {segment} Total segments: {total}");
        }
        ctx.CheckUnused();

        var start = req.Object("ExclusiveStartKey");
        var tally = new CapacityTally(req.Text("ReturnConsumedCapacity"));
        var resource = index is null ? table.Arn(c.Region, c.AccountId) : table.IndexArn(c.Region, c.AccountId, index.Name);
        var conditions = new List<(string, string)>();
        if (key is not null) conditions.Add(("dynamodb:LeadingKeys", RowKey.TextOf(key.Hash)));
        foreach (var p in projection ?? []) conditions.Add(("dynamodb:Attributes", p.Root));
        if (select is not null) conditions.Add(("dynamodb:Select", select));
        if (req.Text("ReturnConsumedCapacity") is { } rc) conditions.Add(("dynamodb:ReturnConsumedCapacity", rc));
        c.Authorize(scan ? "dynamodb:Scan" : "dynamodb:Query", resource, conditions: conditions);

        var forward = !scan && (req.Flag("ScanIndexForward") ?? true);
        var cursor = start is null ? null : CursorOf(table, index, DValue.ItemFromJson(start), key);
        var store = StoreOf(c);
        var needsTable = index is { Local: true } && (select == "ALL_ATTRIBUTES" || projection is not null);

        var items = new List<JsonNode?>();
        long evaluated = 0, bytes = 0, returned = 0;
        Dictionary<string, DValue>? last = null;
        var stopped = false;
        foreach (var row in Rows(store, table, index, key, forward, cursor, scan, segment, total))
        {
            var item = ItemStore.Deserialize(row.Blob);
            if (needsTable)
                item = store.Read(s => ItemStore.Read(s, table, new RowKey(row.TableHash, row.TableRange, "", DValue.S("")))) ?? item;
            evaluated++;
            bytes += DValue.ItemSize(item);
            last = item;
            if (filter is null || ExprEval.Test(filter, item))
            {
                returned++;
                if (select != "COUNT") items.Add(DValue.ItemToJson(projection is null ? item : ExprEval.Project(item, projection)));
            }
            if (evaluated == limit || bytes >= MaxPageBytes) { stopped = true; break; }
        }
        var response = new JsonObject();
        if (select != "COUNT") response["Items"] = new JsonArray(items.ToArray());
        response["Count"] = returned;
        response["ScannedCount"] = evaluated;
        if (stopped && last is not null)
            response["LastEvaluatedKey"] = DValue.ItemToJson(keyNames.Where(last.ContainsKey).ToDictionary(n => n, n => last[n], StringComparer.Ordinal));
        tally.AddRead(name, CapacityTally.ReadUnits(bytes, consistent, false), table, indexName);
        if (tally.Single(name) is { } capacity) response["ConsumedCapacity"] = capacity;
        return response;
    }

    /// <summary>The position after an ExclusiveStartKey: sort key bytes and table key bytes.</summary>
    private static Row CursorOf(TableDef table, IndexDef? index, Dictionary<string, DValue> start, KeyCondition? condition)
    {
        var expected = (index?.Keys.Select(k => k.Name) ?? []).Concat(table.Keys.Select(k => k.Name)).Distinct().ToList();
        var invalid = AwsException.Invalid("The provided starting key is invalid");
        if (start.Count != expected.Count) throw invalid;
        foreach (var n in expected)
            if (!start.TryGetValue(n, out var v) || v.Type != table.KeyType(n)) throw invalid;
        var tableKey = RowKey.Of(table, start);
        var hash = tableKey.Hash;
        var range = tableKey.Range;
        if (index is not null)
        {
            hash = KeyCodec.Encode(start[index.Keys[0].Name]);
            range = index.Keys.Count > 1 ? KeyCodec.Encode(start[index.Keys[1].Name]) : [];
        }
        if (condition is not null && !hash.AsSpan().SequenceEqual(KeyCodec.Encode(condition.Hash))) throw AwsException.Invalid("The provided starting key does not match the partition key of the query");
        return new Row(hash, range, tableKey.Hash, tableKey.Range, []);
    }

    private IEnumerable<Row> Rows(ServiceStore store, TableDef table, IndexDef? index, KeyCondition? key, bool forward, Row? after, bool scan, long? segment, long? total)
    {
        var from = index is null ? table.ItemsTable : table.IndexTable(index);
        var columns = index is null ? "hk, rk, hk, rk, item" : "hk, rk, thk, trk, item";
        var where = new List<string>();
        var values = new List<(string, object?)>();
        if (key is not null)
        {
            where.Add("hk=$qh");
            values.Add(("$qh", KeyCodec.Encode(key.Hash)));
            var (low, lowInclusive, high, highInclusive) = key.Bounds();
            if (low is not null) { where.Add(lowInclusive ? "rk>=$lo" : "rk>$lo"); values.Add(("$lo", low)); }
            if (high is not null) { where.Add(highInclusive ? "rk<=$hi" : "rk<$hi"); values.Add(("$hi", high)); }
        }
        var order = scan
            ? (index is null ? "hk, rk" : "hk, rk, thk, trk")
            : forward ? (index is null ? "rk" : "rk, thk, trk") : (index is null ? "rk DESC" : "rk DESC, thk DESC, trk DESC");
        var op = forward ? ">" : "<";
        var position = after;
        while (true)
        {
            var clauses = new List<string>(where);
            var parameters = new List<(string, object?)>(values);
            if (position is not null)
            {
                if (scan) clauses.Add(index is null ? "(hk,rk) > ($ch,$cr)" : "(hk,rk,thk,trk) > ($ch,$cr,$cth,$ctr)");
                else clauses.Add(index is null ? $"rk {op} $cr" : $"(rk,thk,trk) {op} ($cr,$cth,$ctr)");
                parameters.Add(("$ch", position.Hash)); parameters.Add(("$cr", position.Range));
                parameters.Add(("$cth", position.TableHash)); parameters.Add(("$ctr", position.TableRange));
            }
            var sql = $"SELECT {columns} FROM {from}{(clauses.Count > 0 ? " WHERE " + string.Join(" AND ", clauses) : "")} ORDER BY {order} LIMIT {Chunk}";
            var rows = store.Read(s => s.Query(sql, r => new Row(r.GetFieldValue<byte[]>(0), r.GetFieldValue<byte[]>(1), r.GetFieldValue<byte[]>(2), r.GetFieldValue<byte[]>(3), r.GetFieldValue<byte[]>(4)), [.. parameters]));
            foreach (var row in rows)
            {
                if (scan && total is not null && (long)(Fnv(row.TableHash.Concat(row.TableRange).ToArray()) % (ulong)total) != segment) continue;
                yield return row;
            }
            if (rows.Count < Chunk) yield break;
            position = rows[^1];
        }
    }
}
