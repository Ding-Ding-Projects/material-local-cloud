using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Events;

/// <summary>
/// An event pattern: nested objects of arrays. A leaf array holds exact values and matchers such as prefix, suffix, wildcard,
/// anything-but, numeric, exists, cidr and equals-ignore-case. $or joins patterns. A malformed pattern is refused when it is
/// parsed, never silently treated as matching.
/// </summary>
internal sealed class EventPattern
{
    private const int MaxLength = 4096;
    private const int MaxDepth = 20;
    private readonly JsonObject _root;

    private EventPattern(JsonObject root) { _root = root; }

    public static AwsException Invalid(string reason) => new("InvalidEventPatternException", "Event pattern is not valid. Reason: " + reason);

    public static EventPattern Parse(string text)
    {
        if (text.Length is 0 or > MaxLength) throw Invalid($"Event pattern must be between 1 and {MaxLength} characters.");
        JsonNode? node;
        try { node = JsonNode.Parse(text, null, new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (JsonException) { throw Invalid("Invalid JSON"); }
        if (node is not JsonObject root) throw Invalid("Event pattern must be a JSON object");
        Check(root, 0, "");
        return new EventPattern(root);
    }

    public bool Matches(JsonObject envelope) => Match(_root, envelope);

    // ---- validation --------------------------------------------------------------------------------------------------

    private static void Check(JsonObject pattern, int depth, string path)
    {
        if (depth > MaxDepth) throw Invalid("Event pattern is nested too deeply");
        foreach (var (key, value) in pattern)
        {
            if (key == "$or")
            {
                if (value is not JsonArray alternatives || alternatives.Count == 0) throw Invalid("$or must be a non-empty array of patterns");
                foreach (var a in alternatives) Check(a as JsonObject ?? throw Invalid("$or must hold objects"), depth + 1, path);
                continue;
            }
            switch (value)
            {
                case JsonObject nested: Check(nested, depth + 1, path + "/" + key); break;
                case JsonArray leaf:
                    if (leaf.Count == 0) throw Invalid($"Empty arrays are not allowed at {path}/{key}");
                    foreach (var item in leaf) CheckLeaf(item, path + "/" + key);
                    break;
                default: throw Invalid($"Value of {key} must be an array or an object");
            }
        }
    }

    private static void CheckLeaf(JsonNode? item, string path)
    {
        if (item is null) return;
        if (item is JsonValue) return;
        if (item is not JsonObject op || op.Count != 1) throw Invalid($"Matcher at {path} must be a value or an object with one operator");
        var (name, arg) = op.First();
        switch (name)
        {
            case "prefix":
            case "suffix":
            case "equals-ignore-case":
                if (arg is JsonValue v && v.TryGetValue<string>(out _)) return;
                if (name != "equals-ignore-case" && arg is JsonObject inner && inner.Count == 1 && inner.ContainsKey("equals-ignore-case") && inner["equals-ignore-case"] is JsonValue) return;
                throw Invalid($"{name} matcher must be a string");
            case "wildcard":
                if (arg is not JsonValue w || !w.TryGetValue<string>(out var text)) throw Invalid("wildcard matcher must be a string");
                if (text.Contains("**", StringComparison.Ordinal)) throw Invalid("Consecutive wildcard characters at pos " + text.IndexOf("**", StringComparison.Ordinal));
                return;
            case "exists":
                if (arg is JsonValue e && e.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return;
                throw Invalid("exists matcher must be true or false");
            case "anything-but":
                CheckAnythingBut(arg);
                return;
            case "numeric":
                CheckNumeric(arg);
                return;
            case "cidr":
                if (arg is JsonValue c && c.TryGetValue<string>(out var cidr) && IPNetwork.TryParse(cidr, out _)) return;
                throw Invalid("Malformed CIDR, one or more octets is out of range");
            default:
                throw Invalid($"Unrecognized match type {name}");
        }
    }

    private static void CheckAnythingBut(JsonNode? arg)
    {
        switch (arg)
        {
            case JsonValue: return;
            case JsonArray list:
                if (list.Count == 0 || list.Any(x => x is not JsonValue)) throw Invalid("Value of anything-but must be a value or an array of values");
                return;
            case JsonObject o when o.Count == 1 && o.First().Key is "prefix" or "suffix" or "wildcard" or "equals-ignore-case":
                var (key, inner) = o.First();
                if (inner is JsonValue s && s.TryGetValue<string>(out _)) return;
                if (key == "equals-ignore-case" && inner is JsonArray names && names.All(x => x is JsonValue v && v.TryGetValue<string>(out _))) return;
                throw Invalid($"anything-but {key} must be a string");
            default:
                throw Invalid("Inside anything-but list, start|null|boolean is not supported.");
        }
    }

    private static void CheckNumeric(JsonNode? arg)
    {
        if (arg is not JsonArray list || list.Count is 0 or > 4 || list.Count % 2 != 0) throw Invalid("Value of numeric must be an array of one or two operator and number pairs");
        var bounds = new List<(string Op, double Value)>();
        for (var i = 0; i < list.Count; i += 2)
        {
            if (list[i] is not JsonValue o || !o.TryGetValue<string>(out var op) || op is not ("<" or "<=" or ">" or ">=" or "=")) throw Invalid("Unrecognized numeric range operator");
            if (list[i + 1].AsDouble() is not { } number) throw Invalid("Value of numeric must be a number");
            bounds.Add((op, number));
        }
        if (bounds.Count == 2)
        {
            var (a, b) = (bounds[0], bounds[1]);
            if (a.Op is "=" || b.Op is "=") throw Invalid("Too many elements in numeric expression");
            var lowerFirst = a.Op is ">" or ">=";
            if (lowerFirst == (b.Op is ">" or ">=")) throw Invalid("Bad numeric range operator: " + b.Op);
            var (lower, upper) = lowerFirst ? (a.Value, b.Value) : (b.Value, a.Value);
            if (lower > upper) throw Invalid("Bottom must be less than top");
        }
    }

    // ---- matching ----------------------------------------------------------------------------------------------------

    private static bool Match(JsonObject pattern, JsonNode? subject)
    {
        // An array of objects in the event matches when any one element matches.
        if (subject is JsonArray many) return many.Any(x => x is JsonObject && Match(pattern, x));
        var obj = subject as JsonObject;
        foreach (var (key, value) in pattern)
        {
            if (key == "$or")
            {
                if (!((JsonArray)value!).Any(a => Match((JsonObject)a!, subject))) return false;
                continue;
            }
            var field = obj is not null && obj.TryGetPropertyValue(key, out var f) ? f : null;
            var present = obj is not null && obj.ContainsKey(key);
            switch (value)
            {
                case JsonObject nested:
                    if (!present)
                    {
                        // A nested pattern whose leaves are all exists:false matches an absent branch.
                        if (!AllAbsent(nested)) return false;
                        break;
                    }
                    if (!Match(nested, field)) return false;
                    break;
                case JsonArray leaf:
                    if (!LeafMatches(leaf, field, present)) return false;
                    break;
            }
        }
        return true;
    }

    private static bool AllAbsent(JsonObject nested) => nested.All(p => p.Value switch
    {
        JsonArray leaf => leaf.Any(i => i is JsonObject o && o.Count == 1 && o.ContainsKey("exists") && o["exists"] is JsonValue v && v.GetValueKind() == JsonValueKind.False),
        JsonObject inner => AllAbsent(inner),
        _ => false,
    });

    private static bool LeafMatches(JsonArray alternatives, JsonNode? field, bool present)
    {
        foreach (var alt in alternatives)
        {
            if (alt is JsonObject op && op.ContainsKey("exists"))
            {
                var want = op["exists"]!.GetValue<bool>();
                if (want == present) return true;
                continue;
            }
            if (!present) continue;
            if (field is JsonArray items) { if (items.Any(x => Single(alt, x))) return true; }
            else if (Single(alt, field)) return true;
        }
        return false;
    }

    private static bool Single(JsonNode? alt, JsonNode? value)
    {
        if (alt is null) return value is null;
        if (alt is JsonValue literal) return Literal(literal, value);
        var (name, arg) = ((JsonObject)alt).First();
        var text = value is JsonValue tv && tv.TryGetValue<string>(out var s) ? s : null;
        switch (name)
        {
            case "prefix": return text is not null && StartsWith(text, arg!);
            case "suffix": return text is not null && EndsWith(text, arg!);
            case "equals-ignore-case": return text is not null && string.Equals(text, arg!.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
            case "wildcard": return text is not null && Wildcard.Match(arg!.GetValue<string>(), text);
            case "cidr": return text is not null && IPAddress.TryParse(text, out var ip) && IPNetwork.TryParse(arg!.GetValue<string>(), out var net) && net.Contains(ip);
            case "numeric": return value.AsDouble() is { } n && Numeric((JsonArray)arg!, n);
            case "anything-but": return value is not null && !AnythingBut(arg!, value, text);
            default: return false;
        }
    }

    private static bool StartsWith(string text, JsonNode arg) => arg switch
    {
        JsonValue v => text.StartsWith(v.GetValue<string>(), StringComparison.Ordinal),
        _ => text.StartsWith(arg["equals-ignore-case"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase),
    };

    private static bool EndsWith(string text, JsonNode arg) => arg switch
    {
        JsonValue v => text.EndsWith(v.GetValue<string>(), StringComparison.Ordinal),
        _ => text.EndsWith(arg["equals-ignore-case"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase),
    };

    private static bool AnythingBut(JsonNode arg, JsonNode value, string? text)
    {
        switch (arg)
        {
            case JsonValue v: return Literal(v, value);
            case JsonArray list: return list.Any(x => x is JsonValue v && Literal(v, value));
            case JsonObject o:
                var (key, inner) = o.First();
                if (text is null) return false;
                return key switch
                {
                    "prefix" => text.StartsWith(inner!.GetValue<string>(), StringComparison.Ordinal),
                    "suffix" => text.EndsWith(inner!.GetValue<string>(), StringComparison.Ordinal),
                    "wildcard" => Wildcard.Match(inner!.GetValue<string>(), text),
                    _ => inner is JsonArray names ? names.Any(n => string.Equals(n!.GetValue<string>(), text, StringComparison.OrdinalIgnoreCase)) : string.Equals(inner!.GetValue<string>(), text, StringComparison.OrdinalIgnoreCase),
                };
        }
        return false;
    }

    private static bool Literal(JsonValue literal, JsonNode? value)
    {
        if (value is not JsonValue v) return false;
        var a = literal.GetValueKind();
        if (a != v.GetValueKind()) return false;
        return a switch
        {
            JsonValueKind.String => literal.GetValue<string>() == v.GetValue<string>(),
            JsonValueKind.Number => literal.AsDouble() == v.AsDouble(),
            _ => true,
        };
    }

    private static bool Numeric(JsonArray ops, double n)
    {
        for (var i = 0; i < ops.Count; i += 2)
        {
            var op = ops[i]!.GetValue<string>();
            var bound = ops[i + 1].AsDouble()!.Value;
            var ok = op switch { "<" => n < bound, "<=" => n <= bound, ">" => n > bound, ">=" => n >= bound, _ => n == bound };
            if (!ok) return false;
        }
        return true;
    }
}
