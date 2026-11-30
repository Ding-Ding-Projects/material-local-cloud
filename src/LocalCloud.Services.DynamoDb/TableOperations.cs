using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed partial class DynamoDbService
{
    private const int MaxIndexes = 20;
    private const int MaxLocalIndexes = 5;

    private static AwsException Param(string message) => AwsException.Invalid("One or more parameter values were invalid: " + message);

    private static List<KeyElement> ParseKeySchema(JsonArray? array, string label)
    {
        if (array is null || array.Count == 0) throw AwsException.Invalid($"{label} is required.");
        if (array.Count > 2) throw Param($"Too many KeySchema elements in {label}");
        var keys = new List<KeyElement>();
        foreach (var node in array)
        {
            var o = node as JsonObject ?? throw new AwsException("SerializationException", "Unexpected field type");
            var type = o.Required("KeyType");
            if (type is not ("HASH" or "RANGE")) throw AwsException.Invalid($"1 validation error detected: Value '{type}' at 'keySchema.1.member.keyType' failed to satisfy constraint: Member must satisfy enum value set: [HASH, RANGE]");
            keys.Add(new KeyElement { Name = o.Required("AttributeName"), KeyType = type });
        }
        if (keys[0].KeyType != "HASH") throw Param("Invalid KeySchema: The first KeySchema element should be HASH");
        if (keys.Count > 1 && keys[1].KeyType != "RANGE") throw Param("Invalid KeySchema: The second KeySchema element should be RANGE");
        if (keys.Count > 1 && keys[0].Name == keys[1].Name) throw Param("Invalid KeySchema: Duplicate attribute names");
        return keys;
    }

    private static List<AttributeDef> ParseAttributes(JsonArray? array)
    {
        if (array is null || array.Count == 0) throw AwsException.Invalid("AttributeDefinitions is required.");
        var list = new List<AttributeDef>();
        foreach (var node in array)
        {
            var o = node as JsonObject ?? throw new AwsException("SerializationException", "Unexpected field type");
            var type = o.Required("AttributeType");
            if (type is not ("S" or "N" or "B")) throw AwsException.Invalid($"1 validation error detected: Value '{type}' at 'attributeDefinitions.1.member.attributeType' failed to satisfy constraint: Member must satisfy enum value set: [B, N, S]");
            var name = o.Required("AttributeName");
            if (list.Any(a => a.Name == name)) throw Param($"Duplicate Attribute Definitions: {name}");
            list.Add(new AttributeDef { Name = name, Type = type });
        }
        return list;
    }

    private static string CheckIndexName(string name)
    {
        if (name.Length is < 3 or > 255 || !name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '.' or '-'))
            throw AwsException.Invalid($"1 validation error detected: Value '{name}' at 'globalSecondaryIndexes.1.member.indexName' failed to satisfy constraint: Member must satisfy regular expression pattern: [a-zA-Z0-9_.-]+ and have length between 3 and 255");
        return name;
    }

    private static IndexDef ParseIndex(JsonObject o, bool local, bool provisioned)
    {
        var index = new IndexDef { Name = CheckIndexName(o.Required("IndexName")), Local = local, Keys = ParseKeySchema(o.Array("KeySchema"), "KeySchema") };
        var projection = o.Object("Projection") ?? throw Param("Indexes must have a projection specified");
        index.ProjectionType = projection.Text("ProjectionType") ?? throw Param("Indexes must have a projection type specified");
        if (index.ProjectionType is not ("ALL" or "KEYS_ONLY" or "INCLUDE")) throw AwsException.Invalid($"1 validation error detected: Value '{index.ProjectionType}' at 'globalSecondaryIndexes.1.member.projection.projectionType' failed to satisfy constraint: Member must satisfy enum value set: [ALL, INCLUDE, KEYS_ONLY]");
        index.NonKeyAttributes = projection.Array("NonKeyAttributes")?.Select(n => n?.GetValue<string>() ?? "").ToList() ?? [];
        if (index.ProjectionType == "INCLUDE" && index.NonKeyAttributes.Count == 0) throw Param("One or more parameter values were invalid: ProjectionType is INCLUDE, but NonKeyAttributes is not specified");
        if (index.ProjectionType != "INCLUDE" && index.NonKeyAttributes.Count > 0) throw Param("ProjectionType is " + index.ProjectionType + ", but NonKeyAttributes is specified");
        if (!local && provisioned)
        {
            var pt = o.Object("ProvisionedThroughput") ?? throw Param("ProvisionedThroughput must be specified for index: " + index.Name);
            index.ReadUnits = pt.Number("ReadCapacityUnits") ?? 0;
            index.WriteUnits = pt.Number("WriteCapacityUnits") ?? 0;
        }
        return index;
    }

    private static void ValidateIndexesAgainstAttributes(TableDef t, bool exact = true)
    {
        var used = t.Keys.Select(k => k.Name).Concat(t.AllIndexes.SelectMany(i => i.Keys.Select(k => k.Name))).ToHashSet(StringComparer.Ordinal);
        var defined = t.Attributes.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        var undefined = used.Where(u => !defined.Contains(u)).ToList();
        if (undefined.Count > 0) throw Param($"Some index key attributes are not defined in AttributeDefinitions. Keys: [{string.Join(", ", undefined)}], AttributeDefinitions: [{string.Join(", ", defined)}]");
        if (exact && used.Count != defined.Count) throw Param("Number of attributes in KeySchema does not exactly match number of attributes defined in AttributeDefinitions");
        if (t.AllIndexes.Select(i => i.Name).Distinct().Count() != t.AllIndexes.Count()) throw Param("Duplicate index name");
    }

    private static void ParseCapacity(JsonObject req, TableDef t)
    {
        var mode = req.Text("BillingMode");
        if (mode is not (null or "PROVISIONED" or "PAY_PER_REQUEST")) throw AwsException.Invalid($"1 validation error detected: Value '{mode}' at 'billingMode' failed to satisfy constraint: Member must satisfy enum value set: [PROVISIONED, PAY_PER_REQUEST]");
        t.BillingMode = mode ?? "PROVISIONED";
        var pt = req.Object("ProvisionedThroughput");
        if (t.BillingMode == "PROVISIONED")
        {
            if (pt is null) throw AwsException.Invalid("No provisioned throughput specified for the table");
            t.ReadUnits = pt.Number("ReadCapacityUnits") ?? throw AwsException.Invalid("ReadCapacityUnits is required.");
            t.WriteUnits = pt.Number("WriteCapacityUnits") ?? throw AwsException.Invalid("WriteCapacityUnits is required.");
            if (t.ReadUnits < 1 || t.WriteUnits < 1) throw AwsException.Invalid("1 validation error detected: Value '0' at 'provisionedThroughput.readCapacityUnits' failed to satisfy constraint: Member must have value greater than or equal to 1");
        }
        else if (pt is not null && (pt.Number("ReadCapacityUnits") > 0 || pt.Number("WriteCapacityUnits") > 0))
            throw AwsException.Invalid("One or more parameter combinations were invalid: Neither ReadCapacityUnits nor WriteCapacityUnits can be specified when BillingMode is PAY_PER_REQUEST");
    }

    private static void ParseTags(JsonArray? array, Dictionary<string, string> tags)
    {
        if (array is null) return;
        foreach (var node in array)
        {
            var o = node as JsonObject ?? throw new AwsException("SerializationException", "Unexpected field type");
            var key = o.Required("Key");
            var value = o.Text("Value") ?? "";
            if (key.Length > 128 || key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw AwsException.Invalid($"One or more parameter values were invalid: Invalid tag key: {key}");
            if (value.Length > 256) throw AwsException.Invalid("One or more parameter values were invalid: Tag value is too long");
            tags[key] = value;
        }
        if (tags.Count > 50) throw AwsException.Invalid("One or more parameter values were invalid: Too many tags. The maximum is 50");
    }

    private static string StreamViewOf(JsonObject spec)
    {
        var view = spec.Text("StreamViewType");
        if (view is not ("KEYS_ONLY" or "NEW_IMAGE" or "OLD_IMAGE" or "NEW_AND_OLD_IMAGES")) throw Param("StreamSpecification must include StreamViewType when StreamEnabled is true");
        return view;
    }

    private StreamHistory NewStream(AwsContext c, string view) =>
        new() { Label = c.Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff"), ViewType = view, Created = c.Now };

    // ----- CreateTable and friends -----

    private JsonNode CreateTable(AwsContext c)
    {
        var req = c.Json;
        var name = CheckTableName(req.Text("TableName"));
        c.Authorize("dynamodb:CreateTable", c.Arn($"table/{name}"));
        var t = new TableDef
        {
            Name = name, Id = Guid.NewGuid().ToString("N"), Created = c.Now, BillingModeChanged = c.Now,
            Attributes = ParseAttributes(req.Array("AttributeDefinitions")), Keys = ParseKeySchema(req.Array("KeySchema"), "KeySchema"),
        };
        ParseCapacity(req, t);
        var provisioned = t.BillingMode == "PROVISIONED";
        foreach (var node in req.Array("GlobalSecondaryIndexes") ?? []) t.Gsis.Add(ParseIndex((JsonObject)node!, false, provisioned));
        foreach (var node in req.Array("LocalSecondaryIndexes") ?? []) t.Lsis.Add(ParseIndex((JsonObject)node!, true, provisioned));
        if (t.Gsis.Count > MaxIndexes) throw Param($"Number of global secondary indexes exceeds the limit of {MaxIndexes}");
        if (t.Lsis.Count > MaxLocalIndexes) throw Param($"Number of local secondary indexes exceeds the limit of {MaxLocalIndexes}");
        if (t.Lsis.Count > 0 && t.Keys.Count < 2) throw Param("Table KeySchema does not have a range key, which is required when specifying a LocalSecondaryIndex");
        foreach (var lsi in t.Lsis)
        {
            if (lsi.Keys.Count != 2 || lsi.Keys[0].Name != t.HashName) throw Param("Index KeySchema does not have a range key for index: " + lsi.Name);
        }
        foreach (var index in t.AllIndexes) index.Slot = t.NextSlot++;
        ValidateIndexesAgainstAttributes(t);
        t.TableClass = req.Text("TableClass") ?? "STANDARD";
        t.DeletionProtection = req.Flag("DeletionProtectionEnabled") ?? false;
        ParseTags(req.Array("Tags"), t.Tags);
        if (req.Object("StreamSpecification") is { } spec && spec.Flag("StreamEnabled") == true) t.Streams.Add(NewStream(c, StreamViewOf(spec)));
        return StoreOf(c).Write(s =>
        {
            if (ItemStore.Load(s, name) is not null) throw InUse($"Table already exists: {name}");
            ItemStore.CreateTables(s, t);
            foreach (var index in t.AllIndexes) ItemStore.CreateIndexTable(s, t, index);
            ItemStore.Save(s, t);
            return (JsonNode)new JsonObject { ["TableDescription"] = Describe(c, s, t, "CREATING") };
        });
    }

    private JsonNode DescribeTable(AwsContext c)
    {
        var name = TableNameOf(c.Json.Text("TableName"));
        c.Authorize("dynamodb:DescribeTable", c.Arn($"table/{name}"));
        return StoreOf(c).Read(s => (JsonNode)new JsonObject { ["Table"] = Describe(c, s, Load(s, name)) });
    }

    private JsonNode ListTables(AwsContext c)
    {
        c.Authorize("dynamodb:ListTables", c.Arn("table/*"));
        var limit = c.Json.Number("Limit") ?? 100;
        if (limit is < 1 or > 100) throw AwsException.Invalid($"1 validation error detected: Value '{limit}' at 'limit' failed to satisfy constraint: Member must have value less than or equal to 100");
        var start = c.Json.Text("ExclusiveStartTableName");
        var names = StoreOf(c).Read(s => s.Query("SELECT id FROM documents WHERE kind='table' ORDER BY id", r => r.GetString(0)));
        var page = names.Where(n => start is null || string.CompareOrdinal(n, start) > 0).Take((int)limit + 1).ToList();
        var result = new JsonObject { ["TableNames"] = new JsonArray(page.Take((int)limit).Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()) };
        if (page.Count > limit) result["LastEvaluatedTableName"] = page[(int)limit - 1];
        return result;
    }

    private JsonNode DeleteTable(AwsContext c)
    {
        var name = TableNameOf(c.Json.Text("TableName"));
        c.Authorize("dynamodb:DeleteTable", c.Arn($"table/{name}"));
        return StoreOf(c).Write(s =>
        {
            var t = Load(s, name);
            if (t.DeletionProtection) throw AwsException.Invalid($"Resource cannot be deleted as it is currently protected against deletion. Disable deletion protection first.");
            var description = Describe(c, s, t, "DELETING");
            ItemStore.DropTables(s, t);
            s.Delete("table", name);
            return (JsonNode)new JsonObject { ["TableDescription"] = description };
        });
    }

    private JsonNode UpdateTable(AwsContext c)
    {
        var req = c.Json;
        var name = TableNameOf(req.Text("TableName"));
        c.Authorize("dynamodb:UpdateTable", c.Arn($"table/{name}"));
        var changed = req.ContainsKey("BillingMode") || req.ContainsKey("ProvisionedThroughput") || req.ContainsKey("GlobalSecondaryIndexUpdates") || req.ContainsKey("StreamSpecification")
            || req.ContainsKey("DeletionProtectionEnabled") || req.ContainsKey("TableClass");
        if (!changed) throw AwsException.Invalid("At least one of ProvisionedThroughput, BillingMode, UpdateStreamEnabled, GlobalSecondaryIndexUpdates or SSESpecification or ReplicaUpdates is required");
        foreach (var unsupported in new[] { "ReplicaUpdates", "SSESpecification", "MultiRegionConsistency", "OnDemandThroughput", "WarmThroughput" })
            if (req.ContainsKey(unsupported)) throw AwsException.NotBuilt("dynamodb", "UpdateTable." + unsupported);
        return StoreOf(c).Write(s =>
        {
            var t = Load(s, name);
            if (t.Gsis.Any(g => g.Status != "ACTIVE")) throw InUse($"Attempt to change a resource which is still in use: Table is being updated: {name}");
            if (req.ContainsKey("BillingMode") || req.ContainsKey("ProvisionedThroughput"))
            {
                var next = new TableDef();
                var withMode = new JsonObject { ["BillingMode"] = req.Text("BillingMode") ?? t.BillingMode };
                if (req.Object("ProvisionedThroughput") is { } pt) withMode["ProvisionedThroughput"] = pt.DeepClone();
                else if ((req.Text("BillingMode") ?? t.BillingMode) == "PROVISIONED") withMode["ProvisionedThroughput"] = new JsonObject { ["ReadCapacityUnits"] = t.ReadUnits == 0 ? 5 : t.ReadUnits, ["WriteCapacityUnits"] = t.WriteUnits == 0 ? 5 : t.WriteUnits };
                ParseCapacity(withMode, next);
                if (next.BillingMode == "PAY_PER_REQUEST" && t.BillingMode != "PAY_PER_REQUEST") t.BillingModeChanged = c.Now;
                t.BillingMode = next.BillingMode;
                t.ReadUnits = next.ReadUnits;
                t.WriteUnits = next.WriteUnits;
            }
            if (req.Text("TableClass") is { } tableClass) t.TableClass = tableClass;
            if (req.Flag("DeletionProtectionEnabled") is { } protection) t.DeletionProtection = protection;
            if (req.Object("StreamSpecification") is { } spec)
            {
                var enabled = spec.Flag("StreamEnabled") ?? throw Param("StreamSpecification must include StreamEnabled");
                if (enabled)
                {
                    if (t.ActiveStream is not null) throw Param($"Table already has an enabled stream: {t.StreamArn(c.Region, c.AccountId, t.ActiveStream.Label)}");
                    t.Streams.Add(NewStream(c, StreamViewOf(spec)));
                }
                else
                {
                    var active = t.ActiveStream ?? throw Param("Table does not have an active stream to disable");
                    active.Closed = c.Now;
                }
            }
            foreach (var node in req.Array("GlobalSecondaryIndexUpdates") ?? [])
                ApplyIndexUpdate(c, s, t, (JsonObject)node!, req);
            ValidateIndexesAgainstAttributes(t, false);
            ItemStore.Save(s, t);
            return (JsonNode)new JsonObject { ["TableDescription"] = Describe(c, s, t) };
        });
    }

    private static void ApplyIndexUpdate(AwsContext c, ServiceStore.Session s, TableDef t, JsonObject update, JsonObject req)
    {
        if (update.Object("Create") is { } create)
        {
            if (t.Gsis.Count >= MaxIndexes) throw new AwsException("LimitExceededException", "Number of global secondary indexes exceeds the limit.");
            var index = ParseIndex(create, false, t.BillingMode == "PROVISIONED");
            if (create.ContainsKey("OnDemandThroughput") || create.ContainsKey("WarmThroughput")) throw AwsException.NotBuilt("dynamodb", "UpdateTable.GlobalSecondaryIndexUpdates.Create throughput options");
            if (t.AllIndexes.Any(i => i.Name == index.Name)) throw Param($"Index already exists: {index.Name}");
            foreach (var attribute in ParseAttributesLoose(req.Array("AttributeDefinitions")))
            {
                var existing = t.Attributes.FirstOrDefault(a => a.Name == attribute.Name);
                if (existing is null) t.Attributes.Add(attribute);
                else if (existing.Type != attribute.Type) throw Param($"Attribute definition type mismatch for {attribute.Name}");
            }
            index.Slot = t.NextSlot++;
            index.Status = "CREATING";
            index.Backfilling = true;
            t.Gsis.Add(index);
            ItemStore.CreateIndexTable(s, t, index);
        }
        else if (update.Object("Delete") is { } delete)
        {
            var index = t.Gsis.FirstOrDefault(g => g.Name == delete.Required("IndexName")) ?? throw NotFound($"Requested resource not found: Index: {delete.Text("IndexName")} not found");
            s.Run($"DROP TABLE IF EXISTS {t.IndexTable(index)}");
            t.Gsis.Remove(index);
        }
        else if (update.Object("Update") is { } change)
        {
            var index = t.Gsis.FirstOrDefault(g => g.Name == change.Required("IndexName")) ?? throw NotFound($"Requested resource not found: Index: {change.Text("IndexName")} not found");
            if (change.Object("ProvisionedThroughput") is { } pt)
            {
                index.ReadUnits = pt.Number("ReadCapacityUnits") ?? index.ReadUnits;
                index.WriteUnits = pt.Number("WriteCapacityUnits") ?? index.WriteUnits;
            }
        }
        else throw Param("One of Create, Update or Delete is required in GlobalSecondaryIndexUpdates");
    }

    private static List<AttributeDef> ParseAttributesLoose(JsonArray? array) => array is null ? [] : ParseAttributes(array);

    // ----- description -----

    private static JsonArray KeysJson(IEnumerable<KeyElement> keys) =>
        new(keys.Select(k => (JsonNode?)new JsonObject { ["AttributeName"] = k.Name, ["KeyType"] = k.KeyType }).ToArray());

    internal JsonObject Describe(AwsContext c, ServiceStore.Session s, TableDef t, string? status = null)
    {
        long Count(string sql) => s.Scalar<long?>(sql) ?? 0;
        var d = new JsonObject
        {
            ["TableName"] = t.Name,
            ["TableStatus"] = status ?? t.Status,
            ["CreationDateTime"] = Wire.Epoch(t.Created),
            ["AttributeDefinitions"] = new JsonArray(t.Attributes.Select(a => (JsonNode?)new JsonObject { ["AttributeName"] = a.Name, ["AttributeType"] = a.Type }).ToArray()),
            ["KeySchema"] = KeysJson(t.Keys),
            ["ProvisionedThroughput"] = new JsonObject { ["NumberOfDecreasesToday"] = 0, ["ReadCapacityUnits"] = t.BillingMode == "PROVISIONED" ? t.ReadUnits : 0, ["WriteCapacityUnits"] = t.BillingMode == "PROVISIONED" ? t.WriteUnits : 0 },
            ["TableSizeBytes"] = Count($"SELECT SUM(length(item)) FROM {t.ItemsTable}"),
            ["ItemCount"] = Count($"SELECT COUNT(*) FROM {t.ItemsTable}"),
            ["TableArn"] = t.Arn(c.Region, c.AccountId),
            ["TableId"] = Guid.ParseExact(t.Id, "N").ToString(),
            ["DeletionProtectionEnabled"] = t.DeletionProtection,
            ["TableClassSummary"] = new JsonObject { ["TableClass"] = t.TableClass },
        };
        if (t.BillingMode == "PAY_PER_REQUEST")
            d["BillingModeSummary"] = new JsonObject { ["BillingMode"] = "PAY_PER_REQUEST", ["LastUpdateToPayPerRequestDateTime"] = Wire.Epoch(t.BillingModeChanged) };
        JsonObject IndexJson(IndexDef i)
        {
            var o = new JsonObject
            {
                ["IndexName"] = i.Name, ["KeySchema"] = KeysJson(i.Keys),
                ["Projection"] = new JsonObject { ["ProjectionType"] = i.ProjectionType },
                ["IndexSizeBytes"] = Count($"SELECT SUM(length(item)) FROM {t.IndexTable(i)}"),
                ["ItemCount"] = Count($"SELECT COUNT(*) FROM {t.IndexTable(i)}"),
                ["IndexArn"] = t.IndexArn(c.Region, c.AccountId, i.Name),
            };
            if (i.NonKeyAttributes.Count > 0) o["Projection"]!["NonKeyAttributes"] = new JsonArray(i.NonKeyAttributes.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray());
            if (!i.Local)
            {
                o["IndexStatus"] = i.Status;
                o["Backfilling"] = i.Backfilling;
                o["ProvisionedThroughput"] = new JsonObject { ["NumberOfDecreasesToday"] = 0, ["ReadCapacityUnits"] = t.BillingMode == "PROVISIONED" ? i.ReadUnits : 0, ["WriteCapacityUnits"] = t.BillingMode == "PROVISIONED" ? i.WriteUnits : 0 };
            }
            return o;
        }
        if (t.Gsis.Count > 0) d["GlobalSecondaryIndexes"] = new JsonArray(t.Gsis.Select(g => (JsonNode?)IndexJson(g)).ToArray());
        if (t.Lsis.Count > 0) d["LocalSecondaryIndexes"] = new JsonArray(t.Lsis.Select(l => (JsonNode?)IndexJson(l)).ToArray());
        if (t.ActiveStream is { } active)
            d["StreamSpecification"] = new JsonObject { ["StreamEnabled"] = true, ["StreamViewType"] = active.ViewType };
        if (t.Streams.LastOrDefault() is { } latest)
        {
            d["LatestStreamLabel"] = latest.Label;
            d["LatestStreamArn"] = t.StreamArn(c.Region, c.AccountId, latest.Label);
        }
        return d;
    }

    // ----- TTL, tags, limits -----

    private JsonNode DescribeTimeToLive(AwsContext c)
    {
        var name = TableNameOf(c.Json.Text("TableName"));
        c.Authorize("dynamodb:DescribeTimeToLive", c.Arn($"table/{name}"));
        var t = StoreOf(c).Read(s => Load(s, name));
        var d = new JsonObject { ["TimeToLiveStatus"] = t.TtlEnabled ? "ENABLED" : "DISABLED" };
        if (t.TtlAttribute is not null) d["AttributeName"] = t.TtlAttribute;
        return new JsonObject { ["TimeToLiveDescription"] = d };
    }

    private JsonNode UpdateTimeToLive(AwsContext c)
    {
        var name = TableNameOf(c.Json.Text("TableName"));
        c.Authorize("dynamodb:UpdateTimeToLive", c.Arn($"table/{name}"));
        var spec = c.Json.Object("TimeToLiveSpecification") ?? throw AwsException.Invalid("TimeToLiveSpecification is required.");
        var attribute = spec.Required("AttributeName");
        var enabled = spec.Flag("Enabled") ?? throw AwsException.Invalid("Enabled is required.");
        if (attribute.Length > 255) throw AwsException.Invalid("1 validation error detected: Value at 'timeToLiveSpecification.attributeName' failed to satisfy constraint: Member must have length less than or equal to 255");
        StoreOf(c).Write(s =>
        {
            var t = Load(s, name);
            if (enabled && t.TtlEnabled) throw AwsException.Invalid("TimeToLive is already enabled");
            if (!enabled && !t.TtlEnabled) throw AwsException.Invalid("TimeToLive is already disabled");
            t.TtlEnabled = enabled;
            t.TtlAttribute = attribute;
            ItemStore.Save(s, t);
        });
        return new JsonObject { ["TimeToLiveSpecification"] = new JsonObject { ["AttributeName"] = attribute, ["Enabled"] = enabled } };
    }

    private JsonNode TagResource(AwsContext c)
    {
        var arn = c.Json.Required("ResourceArn");
        var name = TableNameOf(arn);
        c.Authorize("dynamodb:TagResource", arn);
        var tags = new Dictionary<string, string>();
        ParseTags(c.Json.Array("Tags"), tags);
        if (tags.Count == 0) throw AwsException.Invalid("Atleast one Tag is required");
        StoreOf(c).Write(s =>
        {
            var t = Load(s, name);
            foreach (var (k, v) in tags) t.Tags[k] = v;
            if (t.Tags.Count > 50) throw AwsException.Invalid("One or more parameter values were invalid: Too many tags. The maximum is 50");
            ItemStore.Save(s, t);
        });
        return new JsonObject();
    }

    private JsonNode UntagResource(AwsContext c)
    {
        var arn = c.Json.Required("ResourceArn");
        var name = TableNameOf(arn);
        c.Authorize("dynamodb:UntagResource", arn);
        var keys = c.Json.Array("TagKeys")?.Select(k => k?.GetValue<string>() ?? "").ToList() ?? throw AwsException.Invalid("TagKeys is required.");
        StoreOf(c).Write(s =>
        {
            var t = Load(s, name);
            foreach (var key in keys) t.Tags.Remove(key);
            ItemStore.Save(s, t);
        });
        return new JsonObject();
    }

    private JsonNode ListTagsOfResource(AwsContext c)
    {
        var arn = c.Json.Required("ResourceArn");
        var name = TableNameOf(arn);
        c.Authorize("dynamodb:ListTagsOfResource", arn);
        var t = StoreOf(c).Read(s => Load(s, name));
        var tags = t.Tags.OrderBy(p => p.Key, StringComparer.Ordinal).ToList();
        return new JsonObject { ["Tags"] = new JsonArray(tags.Select(p => (JsonNode?)new JsonObject { ["Key"] = p.Key, ["Value"] = p.Value }).ToArray()) };
    }

    private JsonNode DescribeLimits(AwsContext c)
    {
        c.Authorize("dynamodb:DescribeLimits", c.Arn("table/*"));
        return new JsonObject { ["AccountMaxReadCapacityUnits"] = 80000, ["AccountMaxWriteCapacityUnits"] = 80000, ["TableMaxReadCapacityUnits"] = 40000, ["TableMaxWriteCapacityUnits"] = 40000 };
    }

    private JsonNode DescribeEndpoints(AwsContext c)
    {
        var host = c.Http.Request.Host.ToUriComponent();
        return new JsonObject { ["Endpoints"] = new JsonArray(new JsonObject { ["Address"] = host, ["CachePeriodInMinutes"] = 1440 }) };
    }
}
