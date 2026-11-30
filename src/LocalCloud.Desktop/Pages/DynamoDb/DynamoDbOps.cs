using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.DynamoDb;

public sealed record IndexInfo(string Name, bool Global, string Partition, string? Sort, string Projection, string Status, long Items);

/// <summary>A table as DescribeTable reports it.</summary>
public sealed record TableInfo(string Name, JsonObject Raw)
{
    private JsonObject? Key(string type) => (Raw["KeySchema"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(k => k["KeyType"]?.ToString() == type);
    public string Status => Raw["TableStatus"]?.ToString() ?? "";
    public long Items => long.TryParse(Raw["ItemCount"]?.ToString(), out var n) ? n : 0;
    public long Size => long.TryParse(Raw["TableSizeBytes"]?.ToString(), out var n) ? n : 0;
    public string Partition => Key("HASH")?["AttributeName"]?.ToString() ?? "";
    public string? Sort => Key("RANGE")?["AttributeName"]?.ToString();
    public string Arn => Raw["TableArn"]?.ToString() ?? "";
    public string Billing => Raw["BillingModeSummary"]?["BillingMode"]?.ToString() ?? (Raw["ProvisionedThroughput"]?["ReadCapacityUnits"]?.ToString() is { } r && r != "0" ? "PROVISIONED" : "PAY_PER_REQUEST");
    public int Read => int.TryParse(Raw["ProvisionedThroughput"]?["ReadCapacityUnits"]?.ToString(), out var n) ? n : 0;
    public int Write => int.TryParse(Raw["ProvisionedThroughput"]?["WriteCapacityUnits"]?.ToString(), out var n) ? n : 0;
    public bool DeletionProtection => Raw["DeletionProtectionEnabled"]?.ToString() == "true";
    public bool StreamEnabled => Raw["StreamSpecification"]?["StreamEnabled"]?.ToString() == "true";
    public string StreamView => Raw["StreamSpecification"]?["StreamViewType"]?.ToString() ?? "";
    public string StreamArn => Raw["LatestStreamArn"]?.ToString() ?? "";
    public DateTimeOffset Created => double.TryParse(Raw["CreationDateTime"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds((long)s) : default;

    public string TypeOf(string attribute) =>
        (Raw["AttributeDefinitions"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(a => a["AttributeName"]?.ToString() == attribute)?["AttributeType"]?.ToString() ?? "S";

    public IReadOnlyList<IndexInfo> Indexes
    {
        get
        {
            var list = new List<IndexInfo>();
            foreach (var (member, global) in new[] { ("GlobalSecondaryIndexes", true), ("LocalSecondaryIndexes", false) })
                foreach (var i in (Raw[member] as JsonArray ?? []).OfType<JsonObject>())
                {
                    var keys = (i["KeySchema"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                    string? Find(string t) => keys.FirstOrDefault(k => k["KeyType"]?.ToString() == t)?["AttributeName"]?.ToString();
                    list.Add(new IndexInfo(i["IndexName"]?.ToString() ?? "", global, Find("HASH") ?? "", Find("RANGE"), i["Projection"]?["ProjectionType"]?.ToString() ?? "ALL", i["IndexStatus"]?.ToString() ?? "ACTIVE", long.TryParse(i["ItemCount"]?.ToString(), out var n) ? n : 0));
                }
            return list;
        }
    }

    public override string ToString() => Raw.ToJsonString();
}

public sealed record IndexSpec(string Name, bool Global, string Partition, string PartitionType, string? Sort, string SortType, string Projection);
public sealed record TableSpec(string Name, string Partition, string PartitionType, string? Sort, string SortType, string Billing, int Read, int Write, bool DeletionProtection, string? StreamView, IReadOnlyList<IndexSpec> Indexes);

public enum QueryMode { Query, Scan }
public sealed record SortCondition(string Attribute, string Type, string Operator, string Value, string Value2);
public sealed record FilterCondition(string Attribute, string Type, string Operator, string Value, string Value2);
public sealed record QuerySpec(QueryMode Mode, string? Index, string? PartitionAttribute, string PartitionType, string PartitionValue, SortCondition? Sort, IReadOnlyList<FilterCondition> Filters, int Limit, bool Consistent, JsonObject? StartKey);
public sealed record BuiltQuery(string? KeyCondition, string? Filter, JsonObject Names, JsonObject Values);
public sealed record ItemPage(List<JsonObject> Items, JsonObject? LastKey, int Count, int Scanned, double Units);

/// <summary>Expression building and value conversion. Pure functions, so the checks need no engine for them.</summary>
public static class DynamoExpr
{
    public static readonly string[] SortOperators = ["=", "<", "<=", ">", ">=", "begins_with", "between"];
    public static readonly string[] FilterOperators = ["=", "<>", "<", "<=", ">", ">=", "begins_with", "contains", "between", "attribute_exists", "attribute_not_exists"];
    public static readonly string[] ScalarTypes = ["S", "N", "BOOL", "NULL"];
    public static readonly string[] AllTypes = ["S", "N", "B", "BOOL", "NULL", "SS", "NS", "L", "M"];
    private static readonly Regex Number = new(@"^-?\d+(\.\d+)?([eE][+-]?\d+)?$", RegexOptions.Compiled);
    private static readonly Regex TableName = new(@"^[A-Za-z0-9_.-]{3,255}$", RegexOptions.Compiled);
    public static bool ValidTableName(string name) => TableName.IsMatch(name);

    /// <summary>A typed DynamoDB value from text: S, N, BOOL or NULL. Throws <see cref="FormatException"/> when the text does not fit the type.</summary>
    public static JsonNode Scalar(string type, string text) => type switch
    {
        "N" => Number.IsMatch(text.Trim()) ? new JsonObject { ["N"] = text.Trim() } : throw new FormatException("N: " + text),
        "BOOL" => text.Trim().ToLowerInvariant() is "true" or "false" ? new JsonObject { ["BOOL"] = text.Trim().ToLowerInvariant() == "true" } : throw new FormatException("BOOL: " + text),
        "NULL" => new JsonObject { ["NULL"] = true },
        "B" => ValidBase64(text) ? new JsonObject { ["B"] = text.Trim() } : throw new FormatException("B: " + text),
        _ => new JsonObject { ["S"] = text },
    };

    private static bool ValidBase64(string text)
    {
        try { _ = Convert.FromBase64String(text.Trim()); return true; } catch (FormatException) { return false; }
    }

    public static BuiltQuery Build(QuerySpec spec)
    {
        var names = new JsonObject(); var values = new JsonObject();
        string? key = null;
        if (spec.Mode == QueryMode.Query)
        {
            if (string.IsNullOrEmpty(spec.PartitionAttribute)) throw new FormatException("partition");
            names["#p"] = spec.PartitionAttribute; values[":p"] = Scalar(spec.PartitionType, spec.PartitionValue);
            key = "#p = :p";
            if (spec.Sort is { } s && s.Attribute.Length > 0 && s.Value.Length > 0)
            {
                names["#s"] = s.Attribute;
                values[":s0"] = Scalar(s.Type, s.Value);
                if (s.Operator == "between") { values[":s1"] = Scalar(s.Type, s.Value2); key += " AND #s BETWEEN :s0 AND :s1"; }
                else if (s.Operator == "begins_with") key += " AND begins_with(#s, :s0)";
                else key += $" AND #s {s.Operator} :s0";
            }
        }
        var parts = new List<string>();
        for (var i = 0; i < spec.Filters.Count; i++)
        {
            var f = spec.Filters[i];
            if (f.Attribute.Trim().Length == 0) continue;
            var n = "#f" + i; var v = ":f" + i;
            names[n] = f.Attribute.Trim();
            switch (f.Operator)
            {
                case "attribute_exists": parts.Add($"attribute_exists({n})"); break;
                case "attribute_not_exists": parts.Add($"attribute_not_exists({n})"); break;
                case "begins_with": values[v] = Scalar(f.Type, f.Value); parts.Add($"begins_with({n}, {v})"); break;
                case "contains": values[v] = Scalar(f.Type, f.Value); parts.Add($"contains({n}, {v})"); break;
                case "between": values[v + "a"] = Scalar(f.Type, f.Value); values[v + "b"] = Scalar(f.Type, f.Value2); parts.Add($"{n} BETWEEN {v}a AND {v}b"); break;
                default: values[v] = Scalar(f.Type, f.Value); parts.Add($"{n} {f.Operator} {v}"); break;
            }
        }
        return new BuiltQuery(key, parts.Count == 0 ? null : string.Join(" AND ", parts), names, values);
    }

    // ---- value conversion -----------------------------------------------------------------------------------

    /// <summary>A short display value for one attribute in DynamoDB JSON.</summary>
    public static string Display(JsonNode? attribute)
    {
        if (attribute is not JsonObject o || o.Count == 0) return "";
        var (type, value) = o.First();
        return type switch
        {
            "S" or "N" or "BOOL" or "B" => value?.ToString() ?? "",
            "NULL" => "null",
            "L" => $"[{(value as JsonArray)?.Count ?? 0}]",
            "M" => $"{{{(value as JsonObject)?.Count ?? 0}}}",
            _ => string.Join(", ", (value as JsonArray ?? []).Select(x => x?.ToString())),
        };
    }

    public static string TypeOf(JsonNode? attribute) => attribute is JsonObject o && o.Count > 0 ? o.First().Key : "";

    /// <summary>DynamoDB JSON to plain JSON: sets become arrays and binary stays base64 text.</summary>
    public static JsonNode? ToPlain(JsonNode? node)
    {
        if (node is not JsonObject o) return null;
        if (o.Count != 1) return new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, ToPlain(p.Value))));
        var (type, value) = o.First();
        return type switch
        {
            "S" or "B" => JsonValue.Create(value?.ToString()),
            "N" => JsonNode.Parse(value?.ToString() ?? "0"),
            "BOOL" => JsonValue.Create(value?.GetValue<bool>() ?? false),
            "NULL" => null,
            "SS" or "NS" or "BS" => new JsonArray((value as JsonArray ?? []).Select(x => type == "NS" ? JsonNode.Parse(x?.ToString() ?? "0") : JsonValue.Create(x?.ToString())).ToArray()),
            "L" => new JsonArray((value as JsonArray ?? []).Select(x => ToPlain(x)).ToArray()),
            "M" => new JsonObject((value as JsonObject ?? []).Select(p => KeyValuePair.Create(p.Key, ToPlain(p.Value)))),
            _ => null,
        };
    }

    public static JsonObject ItemToPlain(JsonObject item) => new(item.Select(p => KeyValuePair.Create(p.Key, ToPlain(p.Value))));

    /// <summary>Plain JSON to DynamoDB JSON: strings, numbers, booleans, null, arrays as lists and objects as maps.</summary>
    public static JsonObject FromPlain(JsonNode? node) => node switch
    {
        null => new JsonObject { ["NULL"] = true },
        JsonArray a => new JsonObject { ["L"] = new JsonArray(a.Select(x => (JsonNode?)FromPlain(x)).ToArray()) },
        JsonObject o => new JsonObject { ["M"] = new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)FromPlain(p.Value)))) },
        JsonValue v when v.TryGetValue<bool>(out var b) => new JsonObject { ["BOOL"] = b },
        JsonValue v when v.TryGetValue<string>(out var s) => new JsonObject { ["S"] = s },
        JsonValue v => new JsonObject { ["N"] = v.ToJsonString() },
        _ => new JsonObject { ["NULL"] = true },
    };

    public static JsonObject ItemFromPlain(JsonObject plain) => new(plain.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)FromPlain(p.Value))));

    /// <summary>The text shown in a form row for a typed value: the scalar itself, a comma list for sets, or the typed JSON for a list or map.</summary>
    public static string ToRowText(JsonNode? attribute)
    {
        if (attribute is not JsonObject o || o.Count == 0) return "";
        var (type, value) = o.First();
        return type switch
        {
            "S" or "N" or "B" => value?.ToString() ?? "",
            "BOOL" => value?.ToString().ToLowerInvariant() ?? "false",
            "NULL" => "",
            "SS" or "NS" or "BS" => string.Join(", ", (value as JsonArray ?? []).Select(x => x?.ToString())),
            _ => value?.ToJsonString() ?? "",
        };
    }

    /// <summary>A typed value from a form row. Throws <see cref="FormatException"/> for text that does not fit the type.</summary>
    public static JsonNode FromRow(string type, string text)
    {
        switch (type)
        {
            case "SS": return new JsonObject { ["SS"] = new JsonArray(Split(text).Select(x => (JsonNode?)x).ToArray()) };
            case "NS":
                var numbers = Split(text);
                if (numbers.Any(x => !Number.IsMatch(x))) throw new FormatException("NS: " + text);
                return new JsonObject { ["NS"] = new JsonArray(numbers.Select(x => (JsonNode?)x).ToArray()) };
            case "L":
            case "M":
                JsonNode? inner;
                try { inner = JsonNode.Parse(text.Trim().Length == 0 ? (type == "L" ? "[]" : "{}") : text); }
                catch (System.Text.Json.JsonException) { throw new FormatException(type + ": " + text); }
                if (type == "L" ? inner is not JsonArray : inner is not JsonObject) throw new FormatException(type + ": " + text);
                return new JsonObject { [type] = inner };
            default: return Scalar(type, text);
        }
    }

    private static List<string> Split(string text) => text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}

/// <summary>Table, index, item and stream calls against the engine. No drawing in here.</summary>
public sealed class DynamoDbOps(EngineClient client)
{
    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("dynamodb", "DynamoDB_20120810." + action, body);
    private Task<JsonObject> Streams(string action, JsonObject body) => client.JsonAsync("dynamodb", "DynamoDBStreams_20120810." + action, body);

    public async Task<List<TableInfo>> ListAsync()
    {
        var names = new List<string>();
        string? start = null;
        do
        {
            var request = new JsonObject { ["Limit"] = 100 };
            if (start is not null) request["ExclusiveStartTableName"] = start;
            var page = await Call("ListTables", request);
            names.AddRange((page["TableNames"] as JsonArray ?? []).Select(x => x?.ToString()).OfType<string>());
            start = page["LastEvaluatedTableName"]?.ToString();
        } while (!string.IsNullOrEmpty(start));
        var result = new List<TableInfo>();
        foreach (var name in names.Order(StringComparer.Ordinal))
        {
            try { result.Add(await DescribeAsync(name)); }
            catch (EngineException e) when (e.Code.Contains("ResourceNotFound", StringComparison.Ordinal)) { }
        }
        return result;
    }

    public async Task<TableInfo> DescribeAsync(string name) => new(name, (await Call("DescribeTable", new JsonObject { ["TableName"] = name }))["Table"] as JsonObject ?? new JsonObject());

    public Task CreateAsync(TableSpec spec, IEnumerable<(string Key, string Value)>? tags = null)
    {
        var keys = new JsonArray(new JsonObject { ["AttributeName"] = spec.Partition, ["KeyType"] = "HASH" });
        var attributes = new Dictionary<string, string> { [spec.Partition] = spec.PartitionType };
        if (!string.IsNullOrWhiteSpace(spec.Sort)) { keys.Add(new JsonObject { ["AttributeName"] = spec.Sort, ["KeyType"] = "RANGE" }); attributes[spec.Sort] = spec.SortType; }
        var request = new JsonObject { ["TableName"] = spec.Name, ["KeySchema"] = keys, ["BillingMode"] = spec.Billing };
        if (spec.Billing == "PROVISIONED") request["ProvisionedThroughput"] = new JsonObject { ["ReadCapacityUnits"] = spec.Read, ["WriteCapacityUnits"] = spec.Write };
        if (spec.DeletionProtection) request["DeletionProtectionEnabled"] = true;
        if (spec.StreamView is { Length: > 0 } view) request["StreamSpecification"] = new JsonObject { ["StreamEnabled"] = true, ["StreamViewType"] = view };
        var gsis = new JsonArray(); var lsis = new JsonArray();
        foreach (var i in spec.Indexes)
        {
            var schema = new JsonArray(new JsonObject { ["AttributeName"] = i.Partition, ["KeyType"] = "HASH" });
            attributes[i.Partition] = i.PartitionType;
            if (!string.IsNullOrWhiteSpace(i.Sort)) { schema.Add(new JsonObject { ["AttributeName"] = i.Sort, ["KeyType"] = "RANGE" }); attributes[i.Sort] = i.SortType; }
            var index = new JsonObject { ["IndexName"] = i.Name, ["KeySchema"] = schema, ["Projection"] = new JsonObject { ["ProjectionType"] = i.Projection } };
            if (i.Global) { if (spec.Billing == "PROVISIONED") index["ProvisionedThroughput"] = new JsonObject { ["ReadCapacityUnits"] = spec.Read, ["WriteCapacityUnits"] = spec.Write }; gsis.Add(index); }
            else lsis.Add(index);
        }
        if (gsis.Count > 0) request["GlobalSecondaryIndexes"] = gsis;
        if (lsis.Count > 0) request["LocalSecondaryIndexes"] = lsis;
        request["AttributeDefinitions"] = new JsonArray(attributes.Select(a => (JsonNode?)new JsonObject { ["AttributeName"] = a.Key, ["AttributeType"] = a.Value }).ToArray());
        var tagList = (tags ?? []).Where(t => t.Key.Trim().Length > 0).ToList();
        if (tagList.Count > 0) request["Tags"] = new JsonArray(tagList.Select(t => (JsonNode?)new JsonObject { ["Key"] = t.Key.Trim(), ["Value"] = t.Value }).ToArray());
        return Call("CreateTable", request);
    }

    public Task DeleteAsync(string name) => Call("DeleteTable", new JsonObject { ["TableName"] = name });

    public Task UpdateSettingsAsync(TableInfo current, string billing, int read, int write, bool deletionProtection, string? streamView)
    {
        var request = new JsonObject { ["TableName"] = current.Name, ["BillingMode"] = billing, ["DeletionProtectionEnabled"] = deletionProtection };
        if (billing == "PROVISIONED") request["ProvisionedThroughput"] = new JsonObject { ["ReadCapacityUnits"] = read, ["WriteCapacityUnits"] = write };
        // Only a real change to the stream is sent; the engine refuses to disable a stream that is not there.
        if ((current.StreamEnabled ? current.StreamView : "") != (streamView ?? ""))
            request["StreamSpecification"] = string.IsNullOrEmpty(streamView) ? new JsonObject { ["StreamEnabled"] = false } : new JsonObject { ["StreamEnabled"] = true, ["StreamViewType"] = streamView };
        return Call("UpdateTable", request);
    }

    public Task AddIndexAsync(TableInfo table, IndexSpec index)
    {
        var schema = new JsonArray(new JsonObject { ["AttributeName"] = index.Partition, ["KeyType"] = "HASH" });
        var attributes = new JsonArray(new JsonObject { ["AttributeName"] = index.Partition, ["AttributeType"] = index.PartitionType });
        if (!string.IsNullOrWhiteSpace(index.Sort)) { schema.Add(new JsonObject { ["AttributeName"] = index.Sort, ["KeyType"] = "RANGE" }); attributes.Add(new JsonObject { ["AttributeName"] = index.Sort, ["AttributeType"] = index.SortType }); }
        var create = new JsonObject { ["IndexName"] = index.Name, ["KeySchema"] = schema, ["Projection"] = new JsonObject { ["ProjectionType"] = index.Projection } };
        if (table.Billing == "PROVISIONED") create["ProvisionedThroughput"] = new JsonObject { ["ReadCapacityUnits"] = Math.Max(1, table.Read), ["WriteCapacityUnits"] = Math.Max(1, table.Write) };
        return Call("UpdateTable", new JsonObject { ["TableName"] = table.Name, ["AttributeDefinitions"] = attributes, ["GlobalSecondaryIndexUpdates"] = new JsonArray(new JsonObject { ["Create"] = create }) });
    }

    public Task DeleteIndexAsync(string table, string index) =>
        Call("UpdateTable", new JsonObject { ["TableName"] = table, ["GlobalSecondaryIndexUpdates"] = new JsonArray(new JsonObject { ["Delete"] = new JsonObject { ["IndexName"] = index } }) });

    public async Task<(string Status, string? Attribute)> TtlAsync(string table)
    {
        var d = (await Call("DescribeTimeToLive", new JsonObject { ["TableName"] = table }))["TimeToLiveDescription"] as JsonObject;
        return (d?["TimeToLiveStatus"]?.ToString() ?? "DISABLED", d?["AttributeName"]?.ToString());
    }

    public Task SetTtlAsync(string table, string attribute, bool enabled) =>
        Call("UpdateTimeToLive", new JsonObject { ["TableName"] = table, ["TimeToLiveSpecification"] = new JsonObject { ["Enabled"] = enabled, ["AttributeName"] = attribute } });

    public async Task<Dictionary<string, string>> TagsAsync(string arn)
    {
        var response = await Call("ListTagsOfResource", new JsonObject { ["ResourceArn"] = arn });
        return (response["Tags"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(t => t["Key"]?.ToString() ?? "", t => t["Value"]?.ToString() ?? "", StringComparer.Ordinal);
    }

    public async Task SetTagsAsync(string arn, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var current = await TagsAsync(arn);
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Keys.Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0) await Call("UntagResource", new JsonObject { ["ResourceArn"] = arn, ["TagKeys"] = new JsonArray(remove.Select(k => (JsonNode?)k).ToArray()) });
        if (keep.Count > 0) await Call("TagResource", new JsonObject { ["ResourceArn"] = arn, ["Tags"] = new JsonArray(keep.Select(t => (JsonNode?)new JsonObject { ["Key"] = t.Key, ["Value"] = t.Value }).ToArray()) });
    }

    // ---- items ----------------------------------------------------------------------------------------------

    public async Task<ItemPage> RunAsync(string table, QuerySpec spec)
    {
        var built = DynamoExpr.Build(spec);
        var request = new JsonObject { ["TableName"] = table, ["Limit"] = spec.Limit, ["ReturnConsumedCapacity"] = "TOTAL" };
        if (spec.Index is { Length: > 0 } index) request["IndexName"] = index;
        if (spec.Consistent) request["ConsistentRead"] = true;
        if (built.KeyCondition is not null) request["KeyConditionExpression"] = built.KeyCondition;
        if (built.Filter is not null) request["FilterExpression"] = built.Filter;
        if (built.Names.Count > 0) request["ExpressionAttributeNames"] = built.Names;
        if (built.Values.Count > 0) request["ExpressionAttributeValues"] = built.Values;
        if (spec.StartKey is not null) request["ExclusiveStartKey"] = spec.StartKey.DeepClone();
        var response = await Call(spec.Mode == QueryMode.Query ? "Query" : "Scan", request);
        var items = (response["Items"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        return new ItemPage(items, response["LastEvaluatedKey"] as JsonObject, int.TryParse(response["Count"]?.ToString(), out var c) ? c : items.Count,
            int.TryParse(response["ScannedCount"]?.ToString(), out var s) ? s : items.Count,
            double.TryParse(response["ConsumedCapacity"]?["CapacityUnits"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var u) ? u : 0);
    }

    public Task PutAsync(string table, JsonObject item) => Call("PutItem", new JsonObject { ["TableName"] = table, ["Item"] = item.DeepClone() });
    public Task DeleteItemAsync(string table, JsonObject key) => Call("DeleteItem", new JsonObject { ["TableName"] = table, ["Key"] = key.DeepClone() });

    public async Task<JsonObject?> GetAsync(string table, JsonObject key) =>
        (await Call("GetItem", new JsonObject { ["TableName"] = table, ["Key"] = key.DeepClone(), ["ConsistentRead"] = true }))["Item"] as JsonObject;

    /// <summary>Deletes many items in batches of 25 and returns how many were deleted.</summary>
    public async Task<int> DeleteItemsAsync(string table, IReadOnlyList<JsonObject> keys)
    {
        var deleted = 0;
        for (var i = 0; i < keys.Count; i += 25)
        {
            var batch = keys.Skip(i).Take(25).ToList();
            var requests = new JsonArray(batch.Select(k => (JsonNode?)new JsonObject { ["DeleteRequest"] = new JsonObject { ["Key"] = k.DeepClone() } }).ToArray());
            var response = await Call("BatchWriteItem", new JsonObject { ["RequestItems"] = new JsonObject { [table] = requests } });
            var unprocessed = (response["UnprocessedItems"]?[table] as JsonArray)?.Count ?? 0;
            deleted += batch.Count - unprocessed;
        }
        return deleted;
    }

    /// <summary>The primary key of an item, taken from the table's key schema.</summary>
    public static JsonObject KeyOf(TableInfo table, JsonObject item)
    {
        var key = new JsonObject { [table.Partition] = item[table.Partition]?.DeepClone() };
        if (table.Sort is { } s) key[s] = item[s]?.DeepClone();
        return key;
    }

    public static string Display(JsonNode? attribute) => DynamoExpr.Display(attribute);

    // ---- streams --------------------------------------------------------------------------------------------

    public async Task<List<JsonObject>> StreamRecordsAsync(string streamArn, int limit = 100)
    {
        var description = (await Streams("DescribeStream", new JsonObject { ["StreamArn"] = streamArn }))["StreamDescription"] as JsonObject;
        var records = new List<JsonObject>();
        foreach (var shard in (description?["Shards"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var iterator = (await Streams("GetShardIterator", new JsonObject { ["StreamArn"] = streamArn, ["ShardId"] = shard["ShardId"]?.ToString(), ["ShardIteratorType"] = "TRIM_HORIZON" }))["ShardIterator"]?.ToString();
            while (iterator is not null && records.Count < limit)
            {
                var page = await Streams("GetRecords", new JsonObject { ["ShardIterator"] = iterator, ["Limit"] = Math.Min(100, limit - records.Count) });
                var got = (page["Records"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                records.AddRange(got);
                iterator = got.Count == 0 ? null : page["NextShardIterator"]?.ToString();
            }
        }
        return records;
    }
}
