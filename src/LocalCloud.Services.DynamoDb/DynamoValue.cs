using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.DynamoDb;

internal enum DT { S, N, B, BOOL, NULL, SS, NS, BS, L, M }

/// <summary>An attribute value. Sets keep their members as scalar values in <see cref="Items"/>.</summary>
internal sealed class DValue
{
    public const int MaxNesting = 32;
    public DT Type { get; init; }
    public string Str { get; init; } = "";
    public DNumber Num { get; init; }
    public byte[] Bin { get; init; } = [];
    public bool Bool { get; init; }
    public List<DValue> Items { get; init; } = [];
    public Dictionary<string, DValue> Map { get; init; } = new(StringComparer.Ordinal);

    public static DValue S(string value) => new() { Type = DT.S, Str = value };
    public static DValue N(DNumber value) => new() { Type = DT.N, Num = value };
    public static DValue N(long value) => N(DNumber.From(value));
    public static DValue B(byte[] value) => new() { Type = DT.B, Bin = value };
    public static DValue Boolean(bool value) => new() { Type = DT.BOOL, Bool = value };
    public static DValue Null() => new() { Type = DT.NULL, Bool = true };
    public static DValue List(List<DValue> items) => new() { Type = DT.L, Items = items };
    public static DValue Set(DT type, List<DValue> items) => new() { Type = type, Items = items };
    public static DValue Object(Dictionary<string, DValue> map) => new() { Type = DT.M, Map = map };

    public bool IsScalarKey => Type is DT.S or DT.N or DT.B;
    public bool IsSet => Type is DT.SS or DT.NS or DT.BS;
    public DT ElementType => Type switch { DT.SS => DT.S, DT.NS => DT.N, DT.BS => DT.B, _ => throw new InvalidOperationException() };
    public string TypeName => Type.ToString();

    public static DT SetOf(DT scalar) => scalar switch { DT.S => DT.SS, DT.N => DT.NS, DT.B => DT.BS, _ => throw new InvalidOperationException() };

    public DValue Clone() => Type switch
    {
        DT.L or DT.SS or DT.NS or DT.BS => new DValue { Type = Type, Items = Items.Select(i => i.Clone()).ToList() },
        DT.M => new DValue { Type = Type, Map = Map.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal) },
        _ => this,
    };

    public bool ValueEquals(DValue other)
    {
        if (Type != other.Type) return false;
        switch (Type)
        {
            case DT.S: return Str == other.Str;
            case DT.N: return Num.Equals(other.Num);
            case DT.B: return Bin.AsSpan().SequenceEqual(other.Bin);
            case DT.BOOL: return Bool == other.Bool;
            case DT.NULL: return true;
            case DT.L: return Items.Count == other.Items.Count && Items.Zip(other.Items).All(p => p.First.ValueEquals(p.Second));
            case DT.M: return Map.Count == other.Map.Count && Map.All(p => other.Map.TryGetValue(p.Key, out var o) && p.Value.ValueEquals(o));
            default: return Items.Count == other.Items.Count && Items.All(i => other.Items.Any(o => o.ValueEquals(i)));
        }
    }

    /// <summary>Order of two comparable scalars of the same type: strings and binary by bytes, numbers by value.</summary>
    public static int Compare(DValue a, DValue b) => a.Type switch
    {
        DT.S => CompareBytes(Encoding.UTF8.GetBytes(a.Str), Encoding.UTF8.GetBytes(b.Str)),
        DT.N => a.Num.CompareTo(b.Num),
        DT.B => CompareBytes(a.Bin, b.Bin),
        _ => throw new InvalidOperationException(),
    };

    public static int CompareBytes(byte[] a, byte[] b) => a.AsSpan().SequenceCompareTo(b);

    public JsonObject ToJson() => Type switch
    {
        DT.S => new JsonObject { ["S"] = Str },
        DT.N => new JsonObject { ["N"] = Num.ToString() },
        DT.B => new JsonObject { ["B"] = Convert.ToBase64String(Bin) },
        DT.BOOL => new JsonObject { ["BOOL"] = Bool },
        DT.NULL => new JsonObject { ["NULL"] = true },
        DT.SS => new JsonObject { ["SS"] = new JsonArray(Items.Select(i => (JsonNode?)JsonValue.Create(i.Str)).ToArray()) },
        DT.NS => new JsonObject { ["NS"] = new JsonArray(Items.Select(i => (JsonNode?)JsonValue.Create(i.Num.ToString())).ToArray()) },
        DT.BS => new JsonObject { ["BS"] = new JsonArray(Items.Select(i => (JsonNode?)JsonValue.Create(Convert.ToBase64String(i.Bin))).ToArray()) },
        DT.L => new JsonObject { ["L"] = new JsonArray(Items.Select(i => (JsonNode?)i.ToJson()).ToArray()) },
        _ => new JsonObject { ["M"] = ItemToJson(Map) },
    };

    public static JsonObject ItemToJson(IReadOnlyDictionary<string, DValue> item)
    {
        var o = new JsonObject();
        foreach (var (k, v) in item) o[k] = v.ToJson();
        return o;
    }

    private static AwsException Serialization(string message) => new("SerializationException", message);

    /// <summary>Reads and validates one wire attribute value.</summary>
    public static DValue FromJson(JsonNode? node, int depth = 1)
    {
        if (depth > MaxNesting) throw AwsException.Invalid("Nesting Levels have exceeded supported limits");
        if (node is not JsonObject o) throw Serialization("Start of structure or map found where not expected.");
        if (o.Count == 0) throw AwsException.Invalid("Supplied AttributeValue is empty, must contain exactly one of the supported datatypes");
        if (o.Count > 1) throw AwsException.Invalid("Supplied AttributeValue has more than one datatypes set, must contain exactly one of the supported datatypes");
        var (tag, value) = o.First();
        switch (tag)
        {
            case "S": return S(Text(value));
            case "N": return N(Number(Text(value)));
            case "B": return B(Binary(Text(value)));
            case "BOOL":
                if (value is JsonValue b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return Boolean(b.GetValue<bool>());
                throw Serialization("Unexpected value type in payload");
            case "NULL":
                if (value is JsonValue n && n.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return Null();
                throw Serialization("Unexpected value type in payload");
            case "SS": return SetFrom(DT.SS, value, s => S(Text(s)));
            case "NS": return SetFrom(DT.NS, value, s => N(Number(Text(s))));
            case "BS": return SetFrom(DT.BS, value, s => B(Binary(Text(s))));
            case "L":
                if (value is not JsonArray list) throw Serialization("Unexpected field type");
                return List(list.Select(i => FromJson(i, depth + 1)).ToList());
            case "M":
                if (value is not JsonObject map) throw Serialization("Unexpected field type");
                return Object(ItemFromJson(map, depth + 1));
            default: throw AwsException.Invalid("Supplied AttributeValue has more than one datatypes set, must contain exactly one of the supported datatypes");
        }
    }

    private static string Text(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : throw Serialization("Unexpected value type in payload");

    private static DNumber Number(string text) => DNumber.Parse(text);

    private static byte[] Binary(string text)
    {
        try { return Convert.FromBase64String(text); }
        catch (FormatException) { throw AwsException.Invalid("One or more parameter values were invalid: Binary data is not valid base64"); }
    }

    private static DValue SetFrom(DT type, JsonNode? value, Func<JsonNode?, DValue> read)
    {
        if (value is not JsonArray array) throw Serialization("Unexpected field type");
        var label = type switch { DT.SS => "string", DT.NS => "number", _ => "binary" };
        if (array.Count == 0) throw AwsException.Invalid($"One or more parameter values were invalid: An {label} set  may not be empty");
        var items = new List<DValue>();
        foreach (var element in array)
        {
            var item = read(element);
            if (items.Any(i => i.ValueEquals(item)))
                throw AwsException.Invalid($"One or more parameter values were invalid: Input collection [{string.Join(", ", array.Select(a => a is JsonValue j && j.GetValueKind() == JsonValueKind.String ? j.GetValue<string>() : ""))}] contains duplicates.");
            items.Add(item);
        }
        return Set(type, items);
    }

    public static Dictionary<string, DValue> ItemFromJson(JsonObject o, int depth = 1)
    {
        var item = new Dictionary<string, DValue>(StringComparer.Ordinal);
        foreach (var (name, value) in o)
        {
            if (name.Length == 0) throw AwsException.Invalid("One or more parameter values were invalid: Empty attribute name");
            if (Encoding.UTF8.GetByteCount(name) > 65535) throw AwsException.Invalid("One or more parameter values were invalid: Attribute name is too large");
            item[name] = FromJson(value, depth);
        }
        return item;
    }

    public static Dictionary<string, DValue> CloneItem(IReadOnlyDictionary<string, DValue> item) => item.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);

    /// <summary>Size in bytes as the service counts it for the 400 KB limit and for capacity units.</summary>
    public int Size() => Type switch
    {
        DT.S => Encoding.UTF8.GetByteCount(Str),
        DT.N => Num.Sign == 0 ? 1 : (Num.Digits + 1) / 2 + 1 + (Num.Sign < 0 ? 1 : 0),
        DT.B => Bin.Length,
        DT.BOOL or DT.NULL => 1,
        DT.SS or DT.NS or DT.BS => Items.Sum(i => i.Size()),
        DT.L => 3 + Items.Sum(i => i.Size() + 1),
        _ => 3 + Map.Sum(p => Encoding.UTF8.GetByteCount(p.Key) + p.Value.Size() + 1),
    };

    public static int ItemSize(IReadOnlyDictionary<string, DValue> item) => item.Sum(p => Encoding.UTF8.GetByteCount(p.Key) + p.Value.Size());
}
