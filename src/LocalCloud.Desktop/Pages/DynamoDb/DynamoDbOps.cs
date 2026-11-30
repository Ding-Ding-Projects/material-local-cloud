using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.DynamoDb;

public sealed record TableInfo(string Name, string Status, long Items, string Partition, string? Sort);

/// <summary>Table and item calls against the engine. No drawing in here.</summary>
public sealed class DynamoDbOps(EngineClient client)
{
    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("dynamodb", "DynamoDB_20120810." + action, body);

    public async Task<List<TableInfo>> ListAsync()
    {
        var names = await Call("ListTables", new JsonObject());
        var result = new List<TableInfo>();
        foreach (var name in (names["TableNames"] as JsonArray ?? []).Select(x => x?.ToString()).OfType<string>().Order(StringComparer.Ordinal)) result.Add(await DescribeAsync(name));
        return result;
    }

    public async Task<TableInfo> DescribeAsync(string name)
    {
        var table = (await Call("DescribeTable", new JsonObject { ["TableName"] = name }))["Table"] as JsonObject ?? new JsonObject();
        var keys = (table["KeySchema"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        string? Find(string type) => keys.FirstOrDefault(k => k["KeyType"]?.ToString() == type)?["AttributeName"]?.ToString();
        return new TableInfo(name, table["TableStatus"]?.ToString() ?? "", table["ItemCount"]?.GetValue<long>() ?? 0, Find("HASH") ?? "", Find("RANGE"));
    }

    /// <summary>Creates an on-demand table. Key types are S, N or B.</summary>
    public Task CreateAsync(string name, string partition, string partitionType, string? sort, string sortType)
    {
        var keys = new JsonArray(new JsonObject { ["AttributeName"] = partition, ["KeyType"] = "HASH" });
        var attributes = new JsonArray(new JsonObject { ["AttributeName"] = partition, ["AttributeType"] = partitionType });
        if (!string.IsNullOrWhiteSpace(sort))
        {
            keys.Add(new JsonObject { ["AttributeName"] = sort, ["KeyType"] = "RANGE" });
            attributes.Add(new JsonObject { ["AttributeName"] = sort, ["AttributeType"] = sortType });
        }
        return Call("CreateTable", new JsonObject { ["TableName"] = name, ["KeySchema"] = keys, ["AttributeDefinitions"] = attributes, ["BillingMode"] = "PAY_PER_REQUEST" });
    }

    public Task DeleteAsync(string name) => Call("DeleteTable", new JsonObject { ["TableName"] = name });

    public async Task<List<JsonObject>> ScanAsync(string table, int limit = 100)
    {
        var response = await Call("Scan", new JsonObject { ["TableName"] = table, ["Limit"] = limit });
        return (response["Items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
    }

    /// <summary>Writes an item given in DynamoDB JSON, for example {"id":{"S":"1"}}.</summary>
    public Task PutAsync(string table, JsonObject item) => Call("PutItem", new JsonObject { ["TableName"] = table, ["Item"] = item });

    public Task DeleteItemAsync(string table, JsonObject key) => Call("DeleteItem", new JsonObject { ["TableName"] = table, ["Key"] = key });

    /// <summary>The primary key of an item, taken from the table's key schema.</summary>
    public static JsonObject KeyOf(TableInfo table, JsonObject item)
    {
        var key = new JsonObject { [table.Partition] = item[table.Partition]?.DeepClone() };
        if (table.Sort is { } s) key[s] = item[s]?.DeepClone();
        return key;
    }

    /// <summary>A short display value for one attribute in DynamoDB JSON.</summary>
    public static string Display(JsonNode? attribute)
    {
        if (attribute is not JsonObject o || o.Count == 0) return "";
        var (type, value) = o.First();
        return type is "S" or "N" or "BOOL" or "NULL" ? value?.ToString() ?? "" : o.ToJsonString();
    }
}
