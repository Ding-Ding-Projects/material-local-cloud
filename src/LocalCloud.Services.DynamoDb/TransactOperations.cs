using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed partial class DynamoDbService
{
    private const int MaxTransactItems = 100;
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(10);

    private sealed record TokenRecord(string Hash, DateTimeOffset At);

    private static AwsException SameItemTwice() => AwsException.Invalid("Transaction request cannot include multiple operations on one item");

    private JsonNode TransactGetItems(AwsContext c)
    {
        var items = c.Json.Array("TransactItems") ?? throw AwsException.Invalid("TransactItems is required.");
        if (items.Count is 0 or > MaxTransactItems) throw AwsException.Invalid($"1 validation error detected: Value at 'transactItems' failed to satisfy constraint: Member must have length less than or equal to {MaxTransactItems}");
        var tables = LoadTables(c, items.Select(i => ((i as JsonObject)?.Object("Get") ?? throw AwsException.Invalid("Each TransactItem needs a Get.")).Required("TableName")));
        var seen = new HashSet<string>();
        var plan = new List<(TableDef Table, RowKey Key, List<PathNode>? Projection)>();
        foreach (var node in items)
        {
            var get = ((JsonObject)node!).Object("Get")!;
            var table = tables[get.Required("TableName")];
            var key = RowKey.OfKey(table, DValue.ItemFromJson(get.Object("Key") ?? throw AwsException.Invalid("Key is required.")));
            if (!seen.Add(table.Name + "/" + Identity(key))) throw SameItemTwice();
            var ctx = ContextOf(get);
            var projection = ProjectionOf(get, ctx);
            ctx.CheckUnused();
            var conditions = Conditions(key, projection?.Select(p => p.Root), "TransactGetItems", c.Json, false);
            c.Authorize("dynamodb:GetItem", table.Arn(c.Region, c.AccountId), conditions: conditions);
            plan.Add((table, key, projection));
        }
        var tally = new CapacityTally(c.Json.Text("ReturnConsumedCapacity"));
        var responses = StoreOf(c).Read(s => plan.Select(p =>
        {
            var item = ItemStore.Read(s, p.Table, p.Key);
            tally.AddRead(p.Table.Name, CapacityTally.ReadUnits(item is null ? 0 : DValue.ItemSize(item), true, true));
            return (JsonNode?)(item is null ? new JsonObject() : new JsonObject { ["Item"] = DValue.ItemToJson(p.Projection is null ? item : ExprEval.Project(item, p.Projection)) });
        }).ToArray());
        var response = new JsonObject { ["Responses"] = new JsonArray(responses) };
        if (tally.All() is { } capacity) response["ConsumedCapacity"] = capacity;
        return response;
    }

    private JsonNode TransactWriteItems(AwsContext c)
    {
        var req = c.Json;
        var items = req.Array("TransactItems") ?? throw AwsException.Invalid("TransactItems is required.");
        if (items.Count is 0 or > MaxTransactItems) throw AwsException.Invalid($"1 validation error detected: Value at 'transactItems' failed to satisfy constraint: Member must have length less than or equal to {MaxTransactItems}");
        var token = req.Text("ClientRequestToken");
        if (token is { Length: > 36 }) throw AwsException.Invalid("1 validation error detected: Value at 'clientRequestToken' failed to satisfy constraint: Member must have length less than or equal to 36");
        if (token is { Length: 0 }) throw AwsException.Invalid("1 validation error detected: Value '' at 'clientRequestToken' failed to satisfy constraint: Member must have length greater than or equal to 1");

        var kinds = new[] { "Put", "Update", "Delete", "ConditionCheck" };
        var operations = items.Select(i =>
        {
            var o = i as JsonObject ?? throw new AwsException("SerializationException", "Unexpected field type");
            var kind = kinds.Where(o.ContainsKey).ToList();
            if (kind.Count != 1 || o.Count != 1) throw AwsException.Invalid("TransactItems can only contain one of Check, Put, Update or Delete");
            return (Kind: kind[0], Body: o.Object(kind[0]) ?? throw new AwsException("SerializationException", "Unexpected field type"));
        }).ToList();
        var tables = LoadTables(c, operations.Select(o => o.Body.Required("TableName")));
        var prepared = new List<PreparedWrite>();
        var seen = new HashSet<string>();
        foreach (var (kind, body) in operations)
        {
            var table = tables[body.Required("TableName")];
            var one = PrepareWrite(c, body, kind, table, "TransactWriteItems");
            if (!seen.Add(table.Name + "/" + Identity(one.Key))) throw SameItemTwice();
            prepared.Add(one);
        }
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(items.ToJsonString())));
        var write = new WriteContext(c.Now, c.Region);
        var tally = new CapacityTally(req.Text("ReturnConsumedCapacity"));
        var replay = false;
        StoreOf(c).Write(s =>
        {
            if (token is not null)
            {
                var existing = s.Get<TokenRecord>("txtoken", token);
                if (existing is not null && c.Now - existing.At < TokenLifetime)
                {
                    if (existing.Hash != hash) throw new AwsException("IdempotentParameterMismatchException", "The provided client request token is already used with different parameters.");
                    replay = true;
                    return 0;
                }
            }
            var outcomes = new List<(Outcome Outcome, AwsException? Error)>();
            foreach (var p in prepared)
            {
                try { outcomes.Add((Execute(s, p, write), null)); }
                catch (AwsException e) when (e.Code == "ValidationException") { outcomes.Add((new Outcome(), e)); }
            }
            if (outcomes.Any(o => o.Outcome.ConditionFailed || o.Error is not null))
            {
                var reasons = new JsonArray();
                var codes = new List<string>();
                for (var i = 0; i < prepared.Count; i++)
                {
                    var (outcome, error) = outcomes[i];
                    if (error is not null) { reasons.Add(new JsonObject { ["Code"] = "ValidationError", ["Message"] = error.Message }); codes.Add("ValidationError"); }
                    else if (outcome.ConditionFailed)
                    {
                        var reason = new JsonObject { ["Code"] = "ConditionalCheckFailed", ["Message"] = "The conditional request failed" };
                        if (prepared[i].ReturnItemOnFail && outcome.Old is not null) reason["Item"] = DValue.ItemToJson(outcome.Old);
                        reasons.Add(reason);
                        codes.Add("ConditionalCheckFailed");
                    }
                    else { reasons.Add(new JsonObject { ["Code"] = "None" }); codes.Add("None"); }
                }
                var cancelled = new AwsException("TransactionCanceledException", $"Transaction cancelled, please refer cancellation reasons for specific reasons [{string.Join(", ", codes)}]");
                cancelled.JsonDetails["CancellationReasons"] = reasons;
                throw cancelled;
            }
            for (var i = 0; i < prepared.Count; i++)
            {
                var o = outcomes[i].Outcome;
                if (prepared[i].Operation == "ConditionCheck") { tally.AddWrite(prepared[i].Table.Name, 2 * CapacityTally.WriteUnits(o.Old is null ? 0 : DValue.ItemSize(o.Old), false) / 2, null, prepared[i].Table); continue; }
                tally.AddWrite(prepared[i].Table.Name, o.TableUnits * 2, o.IndexUnits.ToDictionary(p => p.Key, p => p.Value * 2), prepared[i].Table);
            }
            if (token is not null) s.Put("txtoken", token, new TokenRecord(hash, c.Now));
            return 0;
        });
        _ = replay;
        var response = new JsonObject();
        if (tally.All() is { } capacity) response["ConsumedCapacity"] = capacity;
        return response;
    }
}
