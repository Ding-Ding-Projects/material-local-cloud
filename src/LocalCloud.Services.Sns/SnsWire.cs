using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalCloud.Services.Sns;

/// <summary>
/// Maps the Query form of a request to one JSON shape and a JSON result back to Query XML, so each
/// operation is written once. Maps become objects, lists become arrays and tags become key and value lists.
/// </summary>
internal static class SnsWire
{
    private static readonly HashSet<string> MapFields = new(StringComparer.Ordinal) { "Attributes" };
    private static readonly HashSet<string> MessageMaps = new(StringComparer.Ordinal) { "MessageAttributes" };

    public static JsonObject FromQuery(IReadOnlyDictionary<string, string> all)
    {
        var root = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var (key, value) in all)
        {
            if (key is "Action" or "Version") continue;
            var path = key.Split('.');
            var node = root;
            for (var i = 0; i < path.Length - 1; i++)
            {
                if (!node.TryGetValue(path[i], out var next) || next is not Dictionary<string, object> child) node[path[i]] = child = new(StringComparer.Ordinal);
                node = child;
            }
            node[path[^1]] = value;
        }
        return Convert(root, "");
    }

    private static JsonObject Convert(Dictionary<string, object> tree, string parent)
    {
        var result = new JsonObject();
        foreach (var (name, value) in tree)
        {
            if (value is string text) { result[name] = text; continue; }
            var child = (Dictionary<string, object>)value;
            result[name] = Shape(name, child);
        }
        return result;
    }

    private static JsonNode Shape(string name, Dictionary<string, object> node)
    {
        // Lists arrive as Name.member.N, Name.N or Name.entry.N; maps as entry pairs.
        var inner = node.Count == 1 && node.TryGetValue("member", out var m) && m is Dictionary<string, object> mm ? mm
                  : node.Count == 1 && node.TryGetValue("entry", out var e) && e is Dictionary<string, object> ee ? ee : node;
        if (inner.Count > 0 && inner.Keys.All(k => int.TryParse(k, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
        {
            var items = inner.OrderBy(p => int.Parse(p.Key, CultureInfo.InvariantCulture)).Select(p => p.Value).ToList();
            if (MapFields.Contains(name)) return Pairs(items, "key", "value");
            if (MessageMaps.Contains(name)) return MessageAttributes(items);
            var array = new JsonArray();
            foreach (var item in items)
                array.Add(item is string s ? JsonValue.Create(s) : Convert((Dictionary<string, object>)item, name));
            return array;
        }
        return Convert(node, name);
    }

    private static JsonObject Pairs(List<object> items, string key, string value)
    {
        var map = new JsonObject();
        foreach (var item in items)
            if (item is Dictionary<string, object> d && d.TryGetValue(key, out var k) && k is string name)
                map[name] = d.TryGetValue(value, out var v) && v is string s ? s : "";
        return map;
    }

    private static JsonObject MessageAttributes(List<object> items)
    {
        var map = new JsonObject();
        foreach (var item in items)
        {
            if (item is not Dictionary<string, object> d || !d.TryGetValue("Name", out var k) || k is not string name) continue;
            var entry = new JsonObject();
            if (d.TryGetValue("Value", out var v) && v is Dictionary<string, object> fields)
                foreach (var (field, text) in fields) if (text is string s) entry[field] = s;
            map[name] = entry;
        }
        return map;
    }

    // ----- Results -----

    public static XElement[] ToXml(JsonObject result) => result.Where(p => p.Value is not null).Select(p => Element(p.Key, p.Value!)).ToArray();

    private static XElement Element(string name, JsonNode node)
    {
        if (name == "Attributes" && node is JsonObject map)
            return new XElement(name, map.Select(p => new XElement("entry", new XElement("key", p.Key), new XElement("value", Text(p.Value)))));
        if (node is JsonArray array) return new XElement(name, array.Select(x => new XElement("member", x is JsonObject o ? o.Where(p => p.Value is not null).Select(p => (object)Element(p.Key, p.Value!)).ToArray() : [Text(x)])));
        if (node is JsonObject obj) return new XElement(name, obj.Where(p => p.Value is not null).Select(p => Element(p.Key, p.Value!)));
        return new XElement(name, Text(node));
    }

    private static string Text(JsonNode? node) => node switch
    {
        null => "",
        JsonValue v when v.GetValueKind() is JsonValueKind.True => "true",
        JsonValue v when v.GetValueKind() is JsonValueKind.False => "false",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
        _ => node.ToJsonString(),
    };

    // ----- Request values -----

    public static string? Str(JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) && v is JsonValue j && j.TryGetValue<string>(out var s) ? s : null;

    public static List<string> Strings(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var v) && v is JsonArray a ? a.Select(x => x is JsonValue j && j.TryGetValue<string>(out var s) ? s : throw Err.Invalid(name)).ToList() : [];

    public static Dictionary<string, string> Map(JsonObject o, string name)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (o.TryGetPropertyValue(name, out var v) && v is JsonObject obj)
            foreach (var (key, value) in obj) map[key] = value is JsonValue j && j.TryGetValue<string>(out var s) ? s : throw Err.Invalid(name);
        return map;
    }

    public static List<KeyValuePair<string, string>> Tags(JsonObject o, string name)
    {
        var list = new List<KeyValuePair<string, string>>();
        if (o.TryGetPropertyValue(name, out var v) && v is JsonArray a)
            foreach (var item in a)
            {
                if (item is not JsonObject t || Str(t, "Key") is not { } key) throw Err.Invalid("Tags");
                list.Add(new(key, Str(t, "Value") ?? ""));
            }
        return list;
    }

    public static Dictionary<string, MessageAttr> MessageAttrs(JsonObject o)
    {
        var map = new Dictionary<string, MessageAttr>(StringComparer.Ordinal);
        if (o.TryGetPropertyValue("MessageAttributes", out var v) && v is JsonObject obj)
            foreach (var (name, entry) in obj)
            {
                if (entry is not JsonObject e || Str(e, "DataType") is not { } type) throw Err.Invalid($"The message attribute '{name}' must contain non-empty message attribute value.");
                var binary = type.StartsWith("Binary", StringComparison.Ordinal);
                var value = Str(e, binary ? "BinaryValue" : "StringValue");
                if (value is null) throw Err.Invalid($"The message attribute '{name}' must contain non-empty message attribute value for message attribute type '{type}'.");
                map[name] = new MessageAttr(type, value);
            }
        return map;
    }
}
