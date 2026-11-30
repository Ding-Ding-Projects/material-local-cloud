using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed partial class DynamoDbService
{
    public const int MaxItemBytes = 400 * 1024;

    /// <summary>A write that was parsed, validated and authorized and is ready to run inside a transaction.</summary>
    private sealed class PreparedWrite
    {
        public required string Operation { get; init; }
        public required TableDef Table { get; init; }
        public RowKey Key { get; init; }
        public Dictionary<string, DValue>? Item { get; init; }
        public Node? Condition { get; init; }
        public UpdateExpr? Update { get; init; }
        public string ReturnValues { get; init; } = "NONE";
        public bool ReturnItemOnFail { get; init; }
        public IReadOnlyList<PathNode> UpdatedPaths { get; init; } = [];
    }

    private sealed class Outcome
    {
        public Dictionary<string, DValue>? Old { get; set; }
        public Dictionary<string, DValue>? New { get; set; }
        public bool ConditionFailed { get; set; }
        public double TableUnits { get; set; }
        public Dictionary<string, double> IndexUnits { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DValue>? Returned { get; set; }
    }

    private static readonly string[] LegacyWriteParameters = ["Expected", "ConditionalOperator", "AttributeUpdates"];

    internal static void RejectLegacy(JsonObject req, IEnumerable<string> names)
    {
        foreach (var name in names)
            if (req.ContainsKey(name))
                throw AwsException.Invalid($"The legacy parameter {name} is not built in Material Local Cloud. Use expressions instead.");
    }

    private static ExprContext ContextOf(JsonObject req) => new(req.Object("ExpressionAttributeNames"), req.Object("ExpressionAttributeValues"));

    private static Dictionary<string, DValue> ReadItem(JsonObject req, string name)
    {
        var item = DValue.ItemFromJson(req.Object(name) ?? throw AwsException.Invalid($"{name} is required."));
        return item;
    }

    private static string CheckReturnValues(JsonObject req, bool update)
    {
        var mode = req.Text("ReturnValues") ?? "NONE";
        var allowed = update ? new[] { "NONE", "ALL_OLD", "UPDATED_OLD", "ALL_NEW", "UPDATED_NEW" } : new[] { "NONE", "ALL_OLD" };
        if (!allowed.Contains(mode))
        {
            if (!update && mode is "ALL_NEW" or "UPDATED_OLD" or "UPDATED_NEW") throw Param("ReturnValues can only be ALL_OLD or NONE");
            throw AwsException.Invalid($"1 validation error detected: Value '{mode}' at 'returnValues' failed to satisfy constraint: Member must satisfy enum value set: [ALL_NEW, UPDATED_OLD, ALL_OLD, NONE, UPDATED_NEW]");
        }
        return mode;
    }

    private static bool CheckReturnOnFail(JsonObject req)
    {
        var mode = req.Text("ReturnValuesOnConditionCheckFailure") ?? "NONE";
        if (mode is not ("ALL_OLD" or "NONE")) throw AwsException.Invalid($"1 validation error detected: Value '{mode}' at 'returnValuesOnConditionCheckFailure' failed to satisfy constraint: Member must satisfy enum value set: [ALL_OLD, NONE]");
        return mode == "ALL_OLD";
    }

    private static List<(string, string)> Conditions(RowKey? key, IEnumerable<string>? attributes, string? enclosing, JsonObject req, bool returnsValues)
    {
        var list = new List<(string, string)>();
        if (key is { } k) list.Add(("dynamodb:LeadingKeys", k.HashText));
        foreach (var a in attributes?.Distinct() ?? []) list.Add(("dynamodb:Attributes", a));
        if (enclosing is not null) list.Add(("dynamodb:EnclosingOperation", enclosing));
        if (returnsValues && req.Text("ReturnValues") is { } rv) list.Add(("dynamodb:ReturnValues", rv));
        if (req.Text("ReturnConsumedCapacity") is { } rc) list.Add(("dynamodb:ReturnConsumedCapacity", rc));
        return list;
    }

    private PreparedWrite PrepareWrite(AwsContext c, JsonObject req, string operation, TableDef table, string? enclosing)
    {
        RejectLegacy(req, LegacyWriteParameters);
        var ctx = ContextOf(req);
        var condition = req.Text("ConditionExpression") is { } text ? ExpressionParser.Condition(text, ctx, "ConditionExpression") : null;
        PreparedWrite prepared;
        var action = "dynamodb:" + (operation == "ConditionCheck" ? "ConditionCheckItem" : operation);
        switch (operation)
        {
            case "Put":
            {
                var item = ReadItem(req, "Item");
                var key = RowKey.Of(table, item);
                if (DValue.ItemSize(item) > MaxItemBytes) throw Param("Item size has exceeded the maximum allowed size");
                foreach (var index in table.AllIndexes) ItemStore.IndexKey(table, index, item);
                prepared = new PreparedWrite { Operation = operation, Table = table, Key = key, Item = item, Condition = condition, ReturnValues = CheckReturnValues(req, false), ReturnItemOnFail = CheckReturnOnFail(req) };
                ctx.CheckUnused();
                c.Authorize(action, table.Arn(c.Region, c.AccountId), conditions: Conditions(key, item.Keys, enclosing, req, true));
                return prepared;
            }
            case "Update":
            {
                var key = RowKey.OfKey(table, DValue.ItemFromJson(req.Object("Key") ?? throw AwsException.Invalid("Key is required.")));
                var keyMap = DValue.ItemFromJson(req.Object("Key")!);
                var update = req.Text("UpdateExpression") is { } u ? ExpressionParser.Update(u, ctx) : throw AwsException.Invalid("UpdateExpression is required when no legacy parameters are used.");
                foreach (var a in update.Actions)
                    if (table.KeyNames().Contains(a.Path.Root))
                        throw Param($"Cannot update attribute {a.Path.Root}. This attribute is part of the key");
                prepared = new PreparedWrite
                {
                    Operation = operation, Table = table, Key = key, Item = keyMap, Condition = condition, Update = update, ReturnValues = CheckReturnValues(req, true), ReturnItemOnFail = CheckReturnOnFail(req),
                    UpdatedPaths = update.Actions.Select(a => a.Path).ToList(),
                };
                ctx.CheckUnused();
                c.Authorize(action, table.Arn(c.Region, c.AccountId), conditions: Conditions(key, update.Actions.Select(a => a.Path.Root), enclosing, req, true));
                return prepared;
            }
            default:
            {
                var key = RowKey.OfKey(table, DValue.ItemFromJson(req.Object("Key") ?? throw AwsException.Invalid("Key is required.")));
                if (operation == "ConditionCheck" && condition is null) throw AwsException.Invalid("ConditionExpression is required for a ConditionCheck.");
                prepared = new PreparedWrite { Operation = operation, Table = table, Key = key, Condition = condition, ReturnValues = operation == "Delete" ? CheckReturnValues(req, false) : "NONE", ReturnItemOnFail = CheckReturnOnFail(req) };
                ctx.CheckUnused();
                c.Authorize(action, table.Arn(c.Region, c.AccountId), conditions: Conditions(key, null, enclosing, req, operation == "Delete"));
                return prepared;
            }
        }
    }

    private static readonly Dictionary<string, DValue> EmptyItem = new(StringComparer.Ordinal);

    /// <summary>Runs one prepared write inside the caller's transaction. A failed condition changes nothing and is reported in the outcome.</summary>
    private Outcome Execute(ServiceStore.Session s, PreparedWrite p, WriteContext write)
    {
        var table = ItemStore.Load(s, p.Table.Name) ?? throw NotFound($"Requested resource not found: Table: {p.Table.Name} not found");
        var outcome = new Outcome { Old = ItemStore.Read(s, table, p.Key) };
        if (p.Condition is not null && !ExprEval.Test(p.Condition, outcome.Old ?? EmptyItem))
        {
            outcome.ConditionFailed = true;
            return outcome;
        }
        switch (p.Operation)
        {
            case "Put":
                outcome.New = p.Item;
                ItemStore.Put(s, table, p.Key, outcome.Old, p.Item!, write);
                break;
            case "Update":
            {
                var basis = outcome.Old ?? DValue.CloneItem(p.Item!);
                var updated = UpdateEngine.Apply(p.Update!, basis, table.KeyNames());
                if (DValue.ItemSize(updated) > MaxItemBytes) throw Param("Item size to update has exceeded the maximum allowed size");
                foreach (var index in table.AllIndexes) ItemStore.IndexKey(table, index, updated);
                outcome.New = updated;
                ItemStore.Put(s, table, p.Key, outcome.Old, updated, write);
                break;
            }
            case "Delete":
                if (outcome.Old is not null) ItemStore.Remove(s, table, p.Key, outcome.Old, write);
                break;
        }
        if (p.Operation is "Put" or "Update" or "Delete")
        {
            var oldSize = outcome.Old is null ? 0 : DValue.ItemSize(outcome.Old);
            var newSize = outcome.New is null ? 0 : DValue.ItemSize(outcome.New);
            outcome.TableUnits = CapacityTally.WriteUnits(Math.Max(oldSize, newSize), false);
            foreach (var index in table.AllIndexes)
            {
                var before = outcome.Old is not null && ItemStore.IndexKey(table, index, outcome.Old, false) is not null ? DValue.ItemSize(ItemStore.Projected(table, index, outcome.Old)) : -1;
                var after = outcome.New is not null && ItemStore.IndexKey(table, index, outcome.New, false) is not null ? DValue.ItemSize(ItemStore.Projected(table, index, outcome.New)) : -1;
                if (before >= 0 || after >= 0) outcome.IndexUnits[index.Name] = CapacityTally.WriteUnits(Math.Max(before, after), false);
            }
        }
        outcome.Returned = Returned(p, outcome);
        return outcome;
    }

    private static Dictionary<string, DValue>? Returned(PreparedWrite p, Outcome o)
    {
        switch (p.ReturnValues)
        {
            case "ALL_OLD": return o.Old;
            case "ALL_NEW": return o.New;
            case "UPDATED_OLD": return o.Old is null ? null : ExprEval.Project(o.Old, p.UpdatedPaths);
            case "UPDATED_NEW": return o.New is null ? null : ExprEval.Project(o.New, p.UpdatedPaths);
            default: return null;
        }
    }

    private static AwsException ConditionFailed(PreparedWrite p, Outcome o)
    {
        var e = new AwsException("ConditionalCheckFailedException", "The conditional request failed");
        if (p.ReturnItemOnFail && o.Old is not null) e.JsonDetails["Item"] = DValue.ItemToJson(o.Old);
        return e;
    }

    private JsonNode SingleWrite(AwsContext c, string operation)
    {
        var req = c.Json;
        var name = TableNameOf(req.Text("TableName"));
        var table = StoreOf(c).Read(s => Load(s, name));
        var prepared = PrepareWrite(c, req, operation, table, null);
        var tally = new CapacityTally(req.Text("ReturnConsumedCapacity"));
        var metrics = req.Text("ReturnItemCollectionMetrics") ?? "NONE";
        if (metrics is not ("NONE" or "SIZE")) throw AwsException.Invalid($"1 validation error detected: Value '{metrics}' at 'returnItemCollectionMetrics' failed to satisfy constraint: Member must satisfy enum value set: [SIZE, NONE]");
        var write = new WriteContext(c.Now, c.Region);
        var outcome = StoreOf(c).Write(s => Execute(s, prepared, write));
        if (outcome.ConditionFailed) throw ConditionFailed(prepared, outcome);
        var response = new JsonObject();
        if (outcome.Returned is { } returned) response["Attributes"] = DValue.ItemToJson(returned);
        tally.AddWrite(name, outcome.TableUnits, outcome.IndexUnits, prepared.Table);
        if (tally.Single(name) is { } capacity) response["ConsumedCapacity"] = capacity;
        if (metrics == "SIZE" && prepared.Table.Lsis.Count > 0)
            response["ItemCollectionMetrics"] = new JsonObject
            {
                ["ItemCollectionKey"] = new JsonObject { [prepared.Table.HashName] = prepared.Key.HashValue.ToJson() },
                ["SizeEstimateRangeGB"] = new JsonArray(0.0, 1.0),
            };
        return response;
    }

    private JsonNode PutItem(AwsContext c) => SingleWrite(c, "Put");
    private JsonNode UpdateItem(AwsContext c) => SingleWrite(c, "Update");
    private JsonNode DeleteItem(AwsContext c) => SingleWrite(c, "Delete");

    // ----- reads -----

    private static readonly string[] LegacyReadParameters = ["KeyConditions", "QueryFilter", "ScanFilter", "ConditionalOperator"];

    /// <summary>The projection of a read request from ProjectionExpression or the legacy AttributesToGet.</summary>
    private static List<PathNode>? ProjectionOf(JsonObject req, ExprContext ctx)
    {
        var expression = req.Text("ProjectionExpression");
        var legacy = req.Array("AttributesToGet");
        if (expression is not null && legacy is not null)
            throw AwsException.Invalid("Can not use both expression and non-expression parameters in the same request: Non-expression parameters: {AttributesToGet} Expression parameters: {ProjectionExpression}");
        if (expression is not null) return ExpressionParser.Projection(expression, ctx);
        if (legacy is not null)
        {
            if (legacy.Count == 0) throw AwsException.Invalid("1 validation error detected: Value '[]' at 'attributesToGet' failed to satisfy constraint: Member must have length greater than or equal to 1");
            return legacy.Select(n => new PathNode([new PathPart(n?.GetValue<string>() ?? "", 0)])).ToList();
        }
        return null;
    }

    private JsonNode GetItem(AwsContext c)
    {
        var req = c.Json;
        var name = TableNameOf(req.Text("TableName"));
        var table = StoreOf(c).Read(s => Load(s, name));
        var key = RowKey.OfKey(table, DValue.ItemFromJson(req.Object("Key") ?? throw AwsException.Invalid("Key is required.")));
        var ctx = ContextOf(req);
        var projection = ProjectionOf(req, ctx);
        ctx.CheckUnused();
        var tally = new CapacityTally(req.Text("ReturnConsumedCapacity"));
        var consistent = req.Flag("ConsistentRead") ?? false;
        c.Authorize("dynamodb:GetItem", table.Arn(c.Region, c.AccountId), conditions: Conditions(key, projection?.Select(p => p.Root), null, req, false));
        var item = StoreOf(c).Read(s => ItemStore.Read(s, table, key));
        var response = new JsonObject();
        if (item is not null) response["Item"] = DValue.ItemToJson(projection is null ? item : ExprEval.Project(item, projection));
        tally.AddRead(name, CapacityTally.ReadUnits(item is null ? 0 : DValue.ItemSize(item), consistent, false));
        if (tally.Single(name) is { } capacity) response["ConsumedCapacity"] = capacity;
        return response;
    }
}
