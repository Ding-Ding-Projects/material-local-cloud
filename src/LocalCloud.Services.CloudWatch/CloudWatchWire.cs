using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudWatch;

/// <summary>
/// Maps the Query form to the JSON shape and a JSON result back to Query XML, so every operation is written once.
/// Lists are <c>Name.member.N</c> in the request and <c>&lt;member&gt;</c> elements in the response.
/// </summary>
internal static class CloudWatchWire
{
    private sealed class Branch
    {
        public string? Leaf;
        public readonly SortedDictionary<string, Branch> Fields = new(StringComparer.Ordinal);
        public readonly SortedDictionary<int, Branch> Items = new();
    }

    public static JsonObject FromQuery(IReadOnlyDictionary<string, string> all)
    {
        var root = new Branch();
        foreach (var (key, value) in all)
        {
            if (key is "Action" or "Version") continue;
            var node = root;
            var parts = key.Split('.');
            for (var i = 0; i < parts.Length; i++)
            {
                var part = parts[i];
                if (part == "member" && i + 1 < parts.Length && int.TryParse(parts[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                {
                    if (index is < 1 or > 100_000) throw new AwsException("InvalidParameterValue", $"The member index in {key} is not valid.");
                    if (!node.Items.TryGetValue(index, out var item)) node.Items[index] = item = new Branch();
                    node = item;
                    i++;
                    continue;
                }
                if (!node.Fields.TryGetValue(part, out var next)) node.Fields[part] = next = new Branch();
                node = next;
            }
            node.Leaf = value;
        }
        return (JsonObject)Convert(root)!;
    }

    private static JsonNode? Convert(Branch b)
    {
        if (b.Items.Count > 0) return new JsonArray(b.Items.Values.Select(Convert).ToArray());
        if (b.Fields.Count > 0)
        {
            var o = new JsonObject();
            foreach (var (name, child) in b.Fields) o[name] = Convert(child);
            return o;
        }
        return b.Leaf is null ? null : JsonValue.Create(b.Leaf);
    }

    public static XElement[] ToXml(JsonObject result)
    {
        var list = new List<XElement>();
        foreach (var (name, node) in result)
            if (node is not null) list.Add(Element(name, node, name));
        return [.. list];
    }

    private static XElement Element(string name, JsonNode node, string member)
    {
        switch (node)
        {
            case JsonObject o:
                var e = new XElement(name);
                foreach (var (k, v) in o) if (v is not null) e.Add(Element(k, v, k));
                return e;
            case JsonArray a:
                var list = new XElement(name);
                foreach (var item in a) if (item is not null) list.Add(Element("member", item, member));
                return list;
            default:
                return new XElement(name, Text(node, member));
        }
    }

    private static bool IsTime(string name) =>
        name.EndsWith("Timestamp", StringComparison.Ordinal) || name.EndsWith("Timestamps", StringComparison.Ordinal) || name is "LastModified";

    private static string Text(JsonNode node, string member)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue<bool>(out var b)) return b ? "true" : "false";
            if (v.TryGetValue<string>(out var s)) return s;
            if (node.AsDouble() is { } d)
                return IsTime(member) ? Cw.Iso((long)Math.Round(d * 1000)) : v.TryGetValue<long>(out var l) ? l.ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture);
        }
        return node.ToJsonString();
    }
}
