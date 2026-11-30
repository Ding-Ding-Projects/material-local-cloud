using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Services.Lambda;

/// <summary>
/// The event filter language of event source mappings: a JSON object whose leaves are arrays of
/// alternatives. A literal matches an equal value; an object is a content filter (prefix, suffix,
/// equals-ignore-case, wildcard, anything-but, numeric, exists, $or). Fields inside arrays of the event match
/// when any element matches. Unsupported content filters are rejected when the pattern is parsed, never ignored.
/// </summary>
public sealed class EventPattern
{
    private readonly JsonObject _pattern;

    private EventPattern(JsonObject pattern) => _pattern = pattern;

    private const int MaxDepth = 8;
    private const int MaxLength = 4096;

    /// <summary>Parses and validates a pattern. Throws <see cref="FormatException"/> with a message fit for an error response.</summary>
    public static EventPattern Parse(string text)
    {
        if (text.Length is 0 or > MaxLength) throw new FormatException($"A filter pattern must be between 1 and {MaxLength} characters.");
        JsonNode? node;
        try { node = JsonNode.Parse(text); }
        catch (JsonException) { throw new FormatException("The filter pattern is not valid JSON."); }
        if (node is not JsonObject obj) throw new FormatException("The filter pattern must be a JSON object.");
        Validate(obj, 0);
        return new EventPattern(obj);
    }

    private static void Validate(JsonObject obj, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("The filter pattern is nested too deeply.");
        foreach (var (key, value) in obj)
        {
            if (key == "$or")
            {
                if (value is not JsonArray alternatives || alternatives.Count == 0) throw new FormatException("$or must be a non-empty array of patterns.");
                foreach (var alternative in alternatives)
                    if (alternative is JsonObject o) Validate(o, depth + 1);
                    else throw new FormatException("Each $or alternative must be an object.");
                continue;
            }
            switch (value)
            {
                case JsonObject nested: Validate(nested, depth + 1); break;
                case JsonArray leaf:
                    if (leaf.Count == 0) throw new FormatException($"The filter for '{key}' must not be an empty array.");
                    foreach (var item in leaf) ValidateLeaf(key, item);
                    break;
                default: throw new FormatException($"The filter for '{key}' must be an array or an object.");
            }
        }
    }

    private static void ValidateLeaf(string key, JsonNode? item)
    {
        if (item is null) return;
        if (item is JsonValue) return;
        if (item is not JsonObject op || op.Count != 1) throw new FormatException($"A content filter for '{key}' must have exactly one operator.");
        var (name, argument) = op.First();
        switch (name)
        {
            case "prefix" or "suffix" or "equals-ignore-case":
                if (argument is JsonValue v && v.GetValueKind() == JsonValueKind.String) return;
                if (name != "equals-ignore-case" && argument is JsonObject o && o.Count == 1 && o.ContainsKey("equals-ignore-case") && o["equals-ignore-case"] is JsonValue { } w && w.GetValueKind() == JsonValueKind.String) return;
                throw new FormatException($"'{name}' for '{key}' needs a string.");
            case "wildcard":
                if (argument is JsonValue { } x && x.GetValueKind() == JsonValueKind.String) return;
                throw new FormatException($"'wildcard' for '{key}' needs a string.");
            case "exists":
                if (argument is JsonValue { } e && e.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return;
                throw new FormatException($"'exists' for '{key}' needs true or false.");
            case "anything-but":
                if (argument is JsonValue) return;
                if (argument is JsonArray list && list.All(a => a is JsonValue or null)) return;
                if (argument is JsonObject inner && inner.Count == 1 && inner.First().Key is "prefix" or "suffix" or "equals-ignore-case") return;
                throw new FormatException($"'anything-but' for '{key}' needs a value, a list of values or one prefix, suffix or equals-ignore-case operator.");
            case "numeric":
                ValidateNumeric(key, argument);
                return;
            default:
                throw new FormatException($"The content filter '{name}' for '{key}' is not supported. Supported: prefix, suffix, equals-ignore-case, wildcard, anything-but, numeric, exists, $or.");
        }
    }

    private static void ValidateNumeric(string key, JsonNode? argument)
    {
        if (argument is not JsonArray a || a.Count is not (2 or 4)) throw new FormatException($"'numeric' for '{key}' needs [operator, number] or [operator, number, operator, number].");
        for (var i = 0; i < a.Count; i += 2)
        {
            if (a[i] is not JsonValue o || o.GetValueKind() != JsonValueKind.String || o.GetValue<string>() is not ("=" or "<" or "<=" or ">" or ">="))
                throw new FormatException($"'numeric' for '{key}' has an unknown operator.");
            if (a[i + 1] is not JsonValue n || n.GetValueKind() != JsonValueKind.Number) throw new FormatException($"'numeric' for '{key}' needs numbers.");
        }
    }

    /// <summary>True when the event matches.</summary>
    public bool Matches(JsonNode? evt) => evt is JsonObject o && MatchObject(_pattern, o);

    /// <summary>True when any pattern matches; no patterns matches everything.</summary>
    public static bool MatchesAny(IReadOnlyList<EventPattern> patterns, JsonNode? evt) => patterns.Count == 0 || patterns.Any(p => p.Matches(evt));

    private static bool MatchObject(JsonObject pattern, JsonObject evt)
    {
        foreach (var (key, rule) in pattern)
        {
            if (key == "$or")
            {
                if (!((JsonArray)rule!).Any(a => MatchObject((JsonObject)a!, evt))) return false;
                continue;
            }
            evt.TryGetPropertyValue(key, out var actual);
            var present = evt.ContainsKey(key);
            switch (rule)
            {
                case JsonObject nested:
                    if (!MatchNested(nested, actual)) return false;
                    break;
                case JsonArray alternatives:
                    if (!MatchLeaf(alternatives, actual, present)) return false;
                    break;
            }
        }
        return true;
    }

    private static bool MatchNested(JsonObject nested, JsonNode? actual) => actual switch
    {
        JsonObject o => MatchObject(nested, o),
        JsonArray a => a.Any(x => MatchNested(nested, x)),
        _ => false,
    };

    private static bool MatchLeaf(JsonArray alternatives, JsonNode? actual, bool present)
    {
        var values = actual is JsonArray list ? list.ToList() : [actual];
        foreach (var alternative in alternatives)
        {
            if (alternative is JsonObject op && op.First() is { Key: "exists" } exists)
            {
                if (exists.Value!.GetValue<bool>() == (present && actual is not null)) return true;
                continue;
            }
            if (alternative is JsonObject anyBut && anyBut.First().Key == "anything-but")
            {
                if (present && values.All(v => v is not null && !Excluded(anyBut["anything-but"], v))) return true;
                continue;
            }
            if (!present) { if (alternative is null) continue; continue; }
            foreach (var value in values)
                if (One(alternative, value)) return true;
        }
        return false;
    }

    private static bool Excluded(JsonNode? exclusion, JsonNode value) => exclusion switch
    {
        JsonArray list => list.Any(x => Literal(x, value)),
        JsonObject op => One(op, value),
        _ => Literal(exclusion, value),
    };

    private static bool One(JsonNode? alternative, JsonNode? value)
    {
        if (alternative is not JsonObject op) return Literal(alternative, value);
        var (name, argument) = op.First();
        if (name == "numeric") return Numeric((JsonArray)argument!, value);
        if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.String) return false;
        var text = v.GetValue<string>();
        return name switch
        {
            "prefix" => argument is JsonObject pi ? text.StartsWith(pi["equals-ignore-case"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase) : text.StartsWith(argument!.GetValue<string>(), StringComparison.Ordinal),
            "suffix" => argument is JsonObject si ? text.EndsWith(si["equals-ignore-case"]!.GetValue<string>(), StringComparison.OrdinalIgnoreCase) : text.EndsWith(argument!.GetValue<string>(), StringComparison.Ordinal),
            "equals-ignore-case" => string.Equals(text, argument!.GetValue<string>(), StringComparison.OrdinalIgnoreCase),
            "wildcard" => Wildcard(argument!.GetValue<string>(), text),
            _ => false,
        };
    }

    /// <summary>Glob match where * is any run of characters. Iterative with one saved star, so the time is bounded by the product of the lengths.</summary>
    private static bool Wildcard(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*') { star = p++; mark = t; }
            else if (p < pattern.Length && pattern[p] == text[t]) { p++; t++; }
            else if (star >= 0) { p = star + 1; t = ++mark; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    private static bool Literal(JsonNode? expected, JsonNode? actual)
    {
        if (expected is null) return actual is null;
        if (actual is not JsonValue a || expected is not JsonValue e) return false;
        var ek = e.GetValueKind();
        var ak = a.GetValueKind();
        if (ek == JsonValueKind.Number && ak == JsonValueKind.Number) return Number(e) == Number(a);
        if (ek == JsonValueKind.String && ak == JsonValueKind.String) return e.GetValue<string>() == a.GetValue<string>();
        return ek == ak && ek is JsonValueKind.True or JsonValueKind.False;
    }

    private static double Number(JsonValue v) => double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture);

    private static bool Numeric(JsonArray rule, JsonNode? actual)
    {
        if (actual is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        var x = Number(v);
        for (var i = 0; i < rule.Count; i += 2)
        {
            var bound = Number(rule[i + 1]!.AsValue());
            var ok = rule[i]!.GetValue<string>() switch { "=" => x == bound, "<" => x < bound, "<=" => x <= bound, ">" => x > bound, _ => x >= bound };
            if (!ok) return false;
        }
        return true;
    }
}
