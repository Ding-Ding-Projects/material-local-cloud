using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace LocalCloud.Services.Sqs;

/// <summary>
/// Maps the Query form of a request to the JSON shape and a JSON result back to Query XML, so
/// every operation is written once.
/// </summary>
internal static partial class SqsWire
{
    private static readonly Dictionary<string, string> StringLists = new(StringComparer.Ordinal)
    {
        ["AttributeName"] = "AttributeNames", ["MessageSystemAttributeName"] = "MessageSystemAttributeNames", ["MessageAttributeName"] = "MessageAttributeNames",
        ["AWSAccountId"] = "AWSAccountIds", ["ActionName"] = "Actions", ["TagKey"] = "TagKeys",
    };

    private static readonly Dictionary<string, string> Maps = new(StringComparer.Ordinal)
    {
        ["Attribute"] = "Attributes", ["Tag"] = "tags", ["MessageAttribute"] = "MessageAttributes", ["MessageSystemAttribute"] = "MessageSystemAttributes",
    };

    [GeneratedRegex(@"^([A-Za-z]+)\.(\d+)$")]
    private static partial Regex Indexed();

    [GeneratedRegex(@"^([A-Za-z]+)\.(\d+)\.(.+)$")]
    private static partial Regex Nested();

    public static JsonObject FromQuery(IReadOnlyDictionary<string, string> all)
    {
        var result = new JsonObject();
        var entries = new SortedDictionary<int, Dictionary<string, string>>();
        var top = new Dictionary<string, string>();
        foreach (var (key, value) in all)
        {
            if (key == "Action" || key == "Version") continue;
            var n = Nested().Match(key);
            if (n.Success && n.Groups[1].Value.EndsWith("BatchRequestEntry", StringComparison.Ordinal))
            {
                var index = int.Parse(n.Groups[2].Value, CultureInfo.InvariantCulture);
                if (!entries.TryGetValue(index, out var set)) entries[index] = set = new();
                set[n.Groups[3].Value] = value;
            }
            else top[key] = value;
        }
        Fields(top, result);
        if (entries.Count > 0)
        {
            var array = new JsonArray();
            foreach (var set in entries.Values)
            {
                var entry = new JsonObject();
                Fields(set, entry);
                array.Add(entry);
            }
            result["Entries"] = array;
        }
        return result;
    }

    private static void Fields(Dictionary<string, string> source, JsonObject target)
    {
        var lists = new Dictionary<string, SortedDictionary<int, string>>();
        var maps = new Dictionary<string, SortedDictionary<int, Dictionary<string, string>>>();
        foreach (var (key, value) in source)
        {
            var i = Indexed().Match(key);
            if (i.Success && StringLists.TryGetValue(i.Groups[1].Value, out var list))
            {
                if (!lists.TryGetValue(list, out var items)) lists[list] = items = new();
                items[int.Parse(i.Groups[2].Value, CultureInfo.InvariantCulture)] = value;
                continue;
            }
            var n = Nested().Match(key);
            if (n.Success && Maps.TryGetValue(n.Groups[1].Value, out var map))
            {
                if (!maps.TryGetValue(map, out var sets)) maps[map] = sets = new();
                var index = int.Parse(n.Groups[2].Value, CultureInfo.InvariantCulture);
                if (!sets.TryGetValue(index, out var fields)) sets[index] = fields = new();
                fields[n.Groups[3].Value] = value;
                continue;
            }
            target[key] = value;
        }
        foreach (var (name, items) in lists) target[name] = new JsonArray(items.Values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());
        foreach (var (name, sets) in maps)
        {
            var map = new JsonObject();
            foreach (var fields in sets.Values)
            {
                var key = fields.GetValueOrDefault("Name") ?? fields.GetValueOrDefault("Key") ?? "";
                if (name is "Attributes" or "tags") map[key] = fields.GetValueOrDefault("Value") ?? "";
                else
                {
                    var value = new JsonObject();
                    foreach (var field in new[] { "DataType", "StringValue", "BinaryValue" })
                        if (fields.TryGetValue("Value." + field, out var text)) value[field] = text;
                    map[key] = value;
                }
            }
            target[name] = map;
        }
    }

    // ----- Results -----

    public static XElement[] ToXml(string operation, JsonObject result)
    {
        var elements = new List<XElement>();
        foreach (var (name, node) in result)
        {
            if (node is null) continue;
            switch (name)
            {
                case "Attributes": elements.AddRange(Pairs(node, "Attribute", "Name", "Value")); break;
                case "Tags": case "tags": elements.AddRange(Pairs(node, "Tag", "Key", "Value")); break;
                case "QueueUrls": case "queueUrls": foreach (var u in node.AsArray()) elements.Add(new XElement("QueueUrl", u!.GetValue<string>())); break;
                case "Messages": foreach (var m in node.AsArray()) elements.Add(new XElement("Message", Fields(m!.AsObject()))); break;
                case "Successful": foreach (var m in node.AsArray()) elements.Add(new XElement(SuccessName(operation), Fields(m!.AsObject()))); break;
                case "Failed": foreach (var m in node.AsArray()) elements.Add(new XElement("BatchResultErrorEntry", Fields(m!.AsObject()))); break;
                case "Results": foreach (var m in node.AsArray()) elements.Add(new XElement("ListMessageMoveTasksResultEntry", Fields(m!.AsObject()))); break;
                default: elements.Add(new XElement(name, Text(node))); break;
            }
        }
        return [.. elements];
    }

    private static string SuccessName(string operation) => operation switch
    {
        "DeleteMessageBatch" => "DeleteMessageBatchResultEntry",
        "ChangeMessageVisibilityBatch" => "ChangeMessageVisibilityBatchResultEntry",
        _ => "SendMessageBatchResultEntry",
    };

    private static IEnumerable<XElement> Pairs(JsonNode node, string element, string key, string value) =>
        node.AsObject().Select(p => new XElement(element, new XElement(key, p.Key), new XElement(value, Text(p.Value))));

    private static IEnumerable<XElement> Fields(JsonObject o)
    {
        foreach (var (name, node) in o)
        {
            if (node is null) continue;
            if (name == "Attributes") foreach (var e in Pairs(node, "Attribute", "Name", "Value")) yield return e;
            else if (name == "MessageAttributes")
                foreach (var (key, v) in node.AsObject())
                    yield return new XElement("MessageAttribute", new XElement("Name", key), new XElement("Value", v!.AsObject().Select(f => new XElement(f.Key, Text(f.Value)))));
            else yield return new XElement(name, Text(node));
        }
    }

    private static string Text(JsonNode? node) => node switch
    {
        null => "",
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<double>(out var d) => d.ToString("R", CultureInfo.InvariantCulture),
        _ => node.ToJsonString(),
    };

    // ----- Request values that may arrive as numbers or text -----

    public static string? Str(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var v) && v is JsonValue value ? value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.ToString(),
            _ => null,
        } : null;

    public static int? Int(JsonObject o, string name)
    {
        var text = Str(o, name);
        if (text is null) return null;
        return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n : throw SqsFault.Invalid($"Value {text} for parameter {name} is invalid. Reason: Must be a number.");
    }

    public static List<string> Strings(JsonObject o, string name) =>
        o.TryGetPropertyValue(name, out var v) && v is JsonArray a ? a.Select(x => x is JsonValue j && j.TryGetValue<string>(out var s) ? s : throw SqsFault.Invalid($"{name} must contain text.")).ToList() : [];

    public static Dictionary<string, string> StringMap(JsonObject o, params string[] names)
    {
        foreach (var name in names)
            if (o.TryGetPropertyValue(name, out var v) && v is JsonObject map)
                return map.ToDictionary(p => p.Key, p => p.Value is JsonValue j && j.TryGetValue<string>(out var s) ? s : throw SqsFault.Invalid($"{name} must contain text values."), StringComparer.Ordinal);
        return new(StringComparer.Ordinal);
    }
}
