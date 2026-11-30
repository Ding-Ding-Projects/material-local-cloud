using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed partial class DynamoDbService
{
    private const int MaxBatchGetKeys = 100;
    private const int MaxBatchWrites = 25;
    private const int MaxBatchResponseBytes = 16 * 1024 * 1024;

    private static AwsException Duplicates() => AwsException.Invalid("Provided list of item keys contains duplicates");

    private static string Identity(RowKey key) => Convert.ToHexString(key.Hash) + ":" + Convert.ToHexString(key.Range);

    private Dictionary<string, TableDef> LoadTables(AwsContext c, IEnumerable<string> names) =>
        StoreOf(c).Read(s => names.Distinct().ToDictionary(n => n, n => Load(s, TableNameOf(n)), StringComparer.Ordinal));

    private JsonNode BatchGetItem(AwsContext c)
    {
        var requests = c.Json.Object("RequestItems") ?? throw AwsException.Invalid("RequestItems is required.");
        if (requests.Count == 0) throw AwsException.Invalid("1 validation error detected: Value '{}' at 'requestItems' failed to satisfy constraint: Map value must satisfy constraint: [Member must have length greater than or equal to 1, Member must not be null]");
        var tables = LoadTables(c, requests.Select(p => p.Key));
        var tally = new CapacityTally(c.Json.Text("ReturnConsumedCapacity"));
        var total = 0;
        var plan = new List<(string Name, TableDef Table, List<RowKey> Keys, List<PathNode>? Projection, bool Consistent)>();
        foreach (var (name, node) in requests)
        {
            var spec = node as JsonObject ?? throw new AwsException("SerializationException", "Unexpected field type");
            var table = tables[name];
            var keys = (spec.Array("Keys") ?? throw AwsException.Invalid("Keys is required.")).Select(k => RowKey.OfKey(table, DValue.ItemFromJson((JsonObject)k!))).ToList();
            if (keys.Count == 0) throw AwsException.Invalid("1 validation error detected: Value '[]' at 'requestItems.keys' failed to satisfy constraint: Member must have length greater than or equal to 1");
            if (keys.Select(Identity).Distinct().Count() != keys.Count) throw Duplicates();
            total += keys.Count;
            var ctx = ContextOf(spec);
            var projection = ProjectionOf(spec, ctx);
            ctx.CheckUnused();
            var conditions = keys.Select(k => ("dynamodb:LeadingKeys", k.HashText)).Concat((projection ?? []).Select(p => ("dynamodb:Attributes", p.Root.ToString()))).ToList();
            if (c.Json.Text("ReturnConsumedCapacity") is { } rc) conditions.Add(("dynamodb:ReturnConsumedCapacity", rc));
            c.Authorize("dynamodb:BatchGetItem", table.Arn(c.Region, c.AccountId), conditions: conditions);
            plan.Add((name, table, keys, projection, spec.Flag("ConsistentRead") ?? false));
        }
        if (total > MaxBatchGetKeys) throw AwsException.Invalid($"1 validation error detected: Value at 'requestItems' failed to satisfy constraint: Too many items requested for the BatchGetItem call");
        var responses = new JsonObject();
        var unprocessed = new JsonObject();
        long bytes = 0;
        StoreOf(c).Read(s =>
        {
            foreach (var (name, table, keys, projection, consistent) in plan)
            {
                var items = new JsonArray();
                var leftover = new List<RowKey>();
                var units = 0.0;
                foreach (var key in keys)
                {
                    if (bytes >= MaxBatchResponseBytes) { leftover.Add(key); continue; }
                    var item = ItemStore.Read(s, table, key);
                    var size = item is null ? 0 : DValue.ItemSize(item);
                    units += CapacityTally.ReadUnits(size, consistent, false);
                    if (item is null) continue;
                    bytes += size;
                    items.Add(DValue.ItemToJson(projection is null ? item : ExprEval.Project(item, projection)));
                }
                responses[name] = items;
                tally.AddRead(name, units);
                if (leftover.Count > 0)
                {
                    var spec = (JsonObject)requests[name]!;
                    var copy = (JsonObject)spec.DeepClone();
                    var wanted = leftover.Select(Identity).ToHashSet();
                    copy["Keys"] = new JsonArray(spec.Array("Keys")!.Where(k => wanted.Contains(Identity(RowKey.OfKey(table, DValue.ItemFromJson((JsonObject)k!))))).Select(k => k!.DeepClone()).ToArray());
                    unprocessed[name] = copy;
                }
            }
            return 0;
        });
        var response = new JsonObject { ["Responses"] = responses, ["UnprocessedKeys"] = unprocessed };
        if (tally.All() is { } capacity) response["ConsumedCapacity"] = capacity;
        return response;
    }

    private JsonNode BatchWriteItem(AwsContext c)
    {
        var requests = c.Json.Object("RequestItems") ?? throw AwsException.Invalid("RequestItems is required.");
        if (requests.Count == 0) throw AwsException.Invalid("1 validation error detected: Value '{}' at 'requestItems' failed to satisfy constraint: Map value must satisfy constraint: [Member must have length less than or equal to 25, Member must have length greater than or equal to 1, Member must not be null]");
        var tables = LoadTables(c, requests.Select(p => p.Key));
        var count = requests.Sum(p => (p.Value as JsonArray)?.Count ?? 0);
        if (count > MaxBatchWrites) throw AwsException.Invalid("Too many items requested for the BatchWriteItem call");
        var prepared = new List<PreparedWrite>();
        foreach (var (name, node) in requests)
        {
            var list = node as JsonArray ?? throw new AwsException("SerializationException", "Unexpected field type");
            if (list.Count == 0) throw AwsException.Invalid("1 validation error detected: Value '[]' at 'requestItems' failed to satisfy constraint: Map value must satisfy constraint: [Member must have length less than or equal to 25, Member must have length greater than or equal to 1, Member must not be null]");
            var seen = new HashSet<string>();
            foreach (var entry in list)
            {
                var o = entry as JsonObject ?? throw new AwsException("SerializationException", "Unexpected field type");
                if (o.Count != 1) throw AwsException.Invalid("Supplied AttributeValue has more than one datatypes set, must contain exactly one of the supported datatypes");
                var table = tables[name];
                var put = o.Object("PutRequest");
                var delete = o.Object("DeleteRequest");
                if (put is null && delete is null) throw AwsException.Invalid("Unknown request type; each write request needs exactly one of PutRequest or DeleteRequest");
                var one = put is not null ? PrepareWrite(c, put, "Put", table, "BatchWriteItem") : PrepareWrite(c, delete!, "Delete", table, "BatchWriteItem");
                if (!seen.Add(Identity(one.Key))) throw Duplicates();
                prepared.Add(one);
            }
        }
        var tally = new CapacityTally(c.Json.Text("ReturnConsumedCapacity"));
        var write = new WriteContext(c.Now, c.Region);
        StoreOf(c).Write(s =>
        {
            foreach (var p in prepared)
            {
                var outcome = Execute(s, p, write);
                tally.AddWrite(p.Table.Name, outcome.TableUnits, outcome.IndexUnits, p.Table);
            }
            return 0;
        });
        var response = new JsonObject { ["UnprocessedItems"] = new JsonObject() };
        if (tally.All() is { } capacity) response["ConsumedCapacity"] = capacity;
        return response;
    }
}
