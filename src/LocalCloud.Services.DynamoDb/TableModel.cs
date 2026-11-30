using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

public sealed class KeyElement
{
    public string Name { get; set; } = "";
    public string KeyType { get; set; } = "HASH";
}

public sealed class AttributeDef
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "S";
}

public sealed class IndexDef
{
    public string Name { get; set; } = "";
    public List<KeyElement> Keys { get; set; } = [];
    public string ProjectionType { get; set; } = "ALL";
    public List<string> NonKeyAttributes { get; set; } = [];
    public long ReadUnits { get; set; }
    public long WriteUnits { get; set; }
    public string Status { get; set; } = "ACTIVE";
    public bool Backfilling { get; set; }
    public int Slot { get; set; }
    public bool Local { get; set; }
}

public sealed class StreamHistory
{
    public string Label { get; set; } = "";
    public string ViewType { get; set; } = "NEW_AND_OLD_IMAGES";
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? Closed { get; set; }
    public long TrimmedThrough { get; set; }
}

public sealed class TableDef
{
    public string Name { get; set; } = "";
    public string Id { get; set; } = "";
    public string Status { get; set; } = "ACTIVE";
    public string BillingMode { get; set; } = "PROVISIONED";
    public string TableClass { get; set; } = "STANDARD";
    public bool DeletionProtection { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset BillingModeChanged { get; set; }
    public List<AttributeDef> Attributes { get; set; } = [];
    public List<KeyElement> Keys { get; set; } = [];
    public long ReadUnits { get; set; }
    public long WriteUnits { get; set; }
    public List<IndexDef> Gsis { get; set; } = [];
    public List<IndexDef> Lsis { get; set; } = [];
    public List<StreamHistory> Streams { get; set; } = [];
    public string? TtlAttribute { get; set; }
    public bool TtlEnabled { get; set; }
    public bool PitrEnabled { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
    public int NextSlot { get; set; } = 1;

    internal string HashName => Keys[0].Name;
    internal string? RangeName => Keys.Count > 1 ? Keys[1].Name : null;
    internal string ItemsTable => "t_" + Id;
    internal string StreamTable => "s_" + Id;
    internal string IndexTable(IndexDef index) => $"i_{Id}_{index.Slot}";
    internal StreamHistory? ActiveStream => Streams.LastOrDefault(s => s.Closed is null);
    internal IEnumerable<IndexDef> AllIndexes => Lsis.Concat(Gsis);

    internal string TypeOf(string attribute) => Attributes.First(a => a.Name == attribute).Type;
    internal DT KeyType(string attribute) => Enum.Parse<DT>(TypeOf(attribute));
    internal string Arn(string region, string account) => $"arn:aws:dynamodb:{region}:{account}:table/{Name}";
    internal string IndexArn(string region, string account, string index) => Arn(region, account) + "/index/" + index;
    internal string StreamArn(string region, string account, string label) => Arn(region, account) + "/stream/" + label;

    internal IndexDef? FindIndex(string name) => AllIndexes.FirstOrDefault(i => i.Name == name);

    /// <summary>Attribute names that make up a key of the table or of any index. Updating one of the table keys is refused.</summary>
    internal HashSet<string> KeyNames() => Keys.Select(k => k.Name).ToHashSet(StringComparer.Ordinal);
}

/// <summary>A table key or index key turned into bytes with the same order as the values.</summary>
internal readonly record struct RowKey(byte[] Hash, byte[] Range, string HashText, DValue HashValue)
{
    public static AwsException Invalid(string message) => AwsException.Invalid("One or more parameter values were invalid: " + message);

    /// <summary>Key of a whole item for a write: missing keys and wrong types get the item-specific messages.</summary>
    public static RowKey Of(TableDef table, IReadOnlyDictionary<string, DValue> item)
    {
        var hash = Part(table, table.HashName, item, "key");
        var range = table.RangeName is { } r ? KeyCodec.Encode(Part(table, r, item, "key")) : [];
        if (table.RangeName is not null && range.Length > 1024 + 2) throw Invalid("Aggregated size of all range keys has exceeded the size limit of 1024 bytes");
        return new RowKey(KeyCodec.Encode(hash), range, TextOf(hash), hash);
    }

    private static DValue Part(TableDef table, string name, IReadOnlyDictionary<string, DValue> item, string label)
    {
        if (!item.TryGetValue(name, out var value)) throw Invalid($"Missing the key {name} in the item");
        var expected = table.KeyType(name);
        if (value.Type != expected) throw Invalid($"Type mismatch for key {name} expected: {expected} actual: {value.Type}");
        Check(value, name);
        return value;
    }

    public static void Check(DValue value, string name)
    {
        if (value.Type == DT.S && value.Str.Length == 0) throw Invalid($"An AttributeValue may not contain an empty string. Key: {name}");
        if (value.Type == DT.B && value.Bin.Length == 0) throw Invalid($"An AttributeValue may not contain an empty binary. Key: {name}");
        if (value.Type == DT.S && System.Text.Encoding.UTF8.GetByteCount(value.Str) > 2048 || value.Type == DT.B && value.Bin.Length > 2048)
            throw Invalid("Size of hashkey has exceeded the maximum size limit of2048 bytes");
    }

    /// <summary>Key of a Get, Update or Delete request: exactly the key attributes of the right types.</summary>
    public static RowKey OfKey(TableDef table, IReadOnlyDictionary<string, DValue> key)
    {
        var mismatch = AwsException.Invalid("The provided key element does not match the schema");
        if (key.Count != table.Keys.Count) throw mismatch;
        foreach (var k in table.Keys)
            if (!key.TryGetValue(k.Name, out var v) || v.Type != table.KeyType(k.Name)) throw mismatch;
        return Of(table, key);
    }

    public static string TextOf(DValue v) => v.Type switch { DT.S => v.Str, DT.N => v.Num.ToString(), _ => Convert.ToBase64String(v.Bin) };
}
