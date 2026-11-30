using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Sns;

/// <summary>Filter policies: validation with the published limits and matching on attributes or on the body.</summary>
internal static class SnsFilter
{
    public const int MaxBytes = 262144;
    public const int MaxKeys = 5;
    public const int MaxCombinations = 150;
    public const int MaxDepth = 5;

    private enum Kind { Text, Number, Bool, Null }

    private readonly record struct Val(Kind Kind, string Text = "", double Number = 0, bool Flag = false);

    // ----- Validation -----

    public static JsonObject Validate(string text, bool body)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaxBytes) throw Err.Limit("FilterPolicyLimitExceeded", "Filter policy is too large. Maximum allowed size is 256KB.");
        JsonNode? node;
        try { node = JsonNode.Parse(text, null, new JsonDocumentOptions { MaxDepth = 32 }); }
        catch (JsonException) { throw Err.Invalid("FilterPolicy: failed to parse JSON."); }
        if (node is not JsonObject policy) throw Err.Invalid("FilterPolicy: Filter policy must be a JSON object.");
        var keys = 0;
        var combinations = Check(policy, body, 1, ref keys);
        if (keys > MaxKeys) throw Err.Limit("FilterPolicyLimitExceeded", $"Filter policy can not have more than {MaxKeys} keys.");
        if (combinations > MaxCombinations) throw Err.Limit("FilterPolicyLimitExceeded", $"Filter policy is too complex. The combination of values can not exceed {MaxCombinations}.");
        return policy;
    }

    private static long Check(JsonObject o, bool body, int depth, ref int keys)
    {
        if (depth > MaxDepth) throw Err.Invalid($"FilterPolicy: Filter policy can not nest more than {MaxDepth} levels.");
        long product = 1;
        long alternatives = 0;
        var sawOr = false;
        foreach (var (name, value) in o)
        {
            if (name == "$or")
            {
                sawOr = true;
                if (value is not JsonArray list || list.Count == 0 || list.Any(x => x is not JsonObject))
                    throw Err.Invalid("FilterPolicy: $or must be a non-empty array of objects.");
                foreach (var alt in list) alternatives += Check((JsonObject)alt!, body, depth, ref keys);
                continue;
            }
            if (value is JsonArray rules)
            {
                keys++;
                if (rules.Count == 0) throw Err.Invalid($"FilterPolicy: Match value list of {name} is empty.");
                foreach (var rule in rules) CheckRule(name, rule);
                product *= rules.Count;
            }
            else if (value is JsonObject nested && body) product *= Check(nested, body, depth + 1, ref keys);
            else throw Err.Invalid($"FilterPolicy: Match value of {name} must be an array" + (body ? " or an object." : "."));
        }
        return sawOr ? product * Math.Max(alternatives, 1) : product;
    }

    private static void CheckRule(string key, JsonNode? rule)
    {
        switch (rule)
        {
            case null: return;
            case JsonValue v when v.GetValueKind() is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False: return;
            case JsonObject o:
                if (o.Count != 1) throw Err.Invalid($"FilterPolicy: Only one operator is allowed per rule in {key}.");
                var (op, arg) = o.First();
                switch (op)
                {
                    case "prefix" or "suffix" or "equals-ignore-case":
                        if (arg is not JsonValue s || !s.TryGetValue<string>(out _)) throw Err.Invalid($"FilterPolicy: {op} needs a string in {key}.");
                        return;
                    case "wildcard":
                        if (arg is not JsonValue w || !w.TryGetValue<string>(out var pattern) || pattern.Length == 0 || pattern.Contains("**", StringComparison.Ordinal))
                            throw Err.Invalid($"FilterPolicy: wildcard needs a string without consecutive * in {key}.");
                        return;
                    case "exists":
                        if (arg is not JsonValue e || e.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)) throw Err.Invalid($"FilterPolicy: exists needs true or false in {key}.");
                        return;
                    case "cidr":
                        if (arg is not JsonValue c || !c.TryGetValue<string>(out var cidr) || !IPNetwork.TryParse(cidr, out _)) throw Err.Invalid($"FilterPolicy: cidr needs a valid address block in {key}.");
                        return;
                    case "numeric": CheckNumeric(key, arg); return;
                    case "anything-but": CheckAnythingBut(key, arg); return;
                    default: throw Err.Invalid($"FilterPolicy: Unknown match operator {op} in {key}.");
                }
            default: throw Err.Invalid($"FilterPolicy: Unsupported match value in {key}.");
        }
    }

    private static void CheckNumeric(string key, JsonNode? arg)
    {
        if (arg is not JsonArray a || a.Count is not (2 or 4)) throw Err.Invalid($"FilterPolicy: numeric needs an operator and a number, or a range, in {key}.");
        var ops = new List<string>();
        var numbers = new List<double>();
        for (var i = 0; i < a.Count; i += 2)
        {
            if (a[i] is not JsonValue o || !o.TryGetValue<string>(out var op) || op is not ("=" or "<" or "<=" or ">" or ">=")) throw Err.Invalid($"FilterPolicy: numeric operator in {key} is not valid.");
            if (a[i + 1].AsDouble() is not { } n) throw Err.Invalid($"FilterPolicy: numeric value in {key} must be a number.");
            ops.Add(op);
            numbers.Add(n);
        }
        if (a.Count == 4)
        {
            if (ops[0] is not (">" or ">=") || ops[1] is not ("<" or "<=")) throw Err.Invalid($"FilterPolicy: a numeric range in {key} needs a lower bound then an upper bound.");
            if (numbers[0] >= numbers[1]) throw Err.Invalid($"FilterPolicy: the lower bound of the range in {key} must be below the upper bound.");
        }
    }

    private static void CheckAnythingBut(string key, JsonNode? arg)
    {
        switch (arg)
        {
            case JsonValue v when v.GetValueKind() is JsonValueKind.String or JsonValueKind.Number: return;
            case JsonArray list when list.Count > 0 && (list.All(x => x is JsonValue j && j.GetValueKind() == JsonValueKind.String) || list.All(x => x is JsonValue j && j.GetValueKind() == JsonValueKind.Number)): return;
            case JsonObject o when o.Count == 1 && o.First().Key is "prefix" or "suffix" && o.First().Value is JsonValue p && p.TryGetValue<string>(out _): return;
            default: throw Err.Invalid($"FilterPolicy: anything-but in {key} needs a string, a number, a list of one kind or a prefix or suffix.");
        }
    }

    // ----- Matching on attributes -----

    public static bool MatchesAttributes(JsonObject policy, IReadOnlyDictionary<string, MessageAttr> attributes) =>
        MatchObject(policy, key => attributes.TryGetValue(key, out var a) ? ValuesOf(a) : null, null);

    private static List<Val> ValuesOf(MessageAttr a)
    {
        if (a.Type.StartsWith("Number", StringComparison.Ordinal))
            return double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? [new Val(Kind.Number, Number: n)] : [];
        if (a.Type.StartsWith("String.Array", StringComparison.Ordinal))
        {
            try { return JsonNode.Parse(a.Value) is JsonArray array ? array.Select(Scalar).OfType<Val>().ToList() : []; }
            catch (JsonException) { return []; }
        }
        return a.IsBinary ? [] : [new Val(Kind.Text, a.Value)];
    }

    private static Val? Scalar(JsonNode? node) => node switch
    {
        null => new Val(Kind.Null),
        JsonValue v when v.GetValueKind() == JsonValueKind.String => new Val(Kind.Text, v.GetValue<string>()),
        JsonValue v when v.GetValueKind() == JsonValueKind.Number => new Val(Kind.Number, Number: node.AsDouble() ?? 0),
        JsonValue v when v.GetValueKind() == JsonValueKind.True => new Val(Kind.Bool, Flag: true),
        JsonValue v when v.GetValueKind() == JsonValueKind.False => new Val(Kind.Bool, Flag: false),
        _ => null,
    };

    // ----- Matching on the body -----

    public static bool MatchesBody(JsonObject policy, string body)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(body, null, new JsonDocumentOptions { MaxDepth = 64 }); }
        catch (JsonException) { return false; }
        return node is JsonObject root && MatchBody(policy, root);
    }

    private static bool MatchBody(JsonObject policy, JsonObject node) =>
        MatchObject(policy, key => node.TryGetPropertyValue(key, out var v) ? Flatten(v) : null, nested => ChildObjects(node, nested));

    private static List<Val> Flatten(JsonNode? node)
    {
        if (node is JsonArray array) return array.Select(Scalar).OfType<Val>().ToList();
        return Scalar(node) is { } v ? [v] : [];
    }

    private static IEnumerable<JsonObject> ChildObjects(JsonObject node, string key)
    {
        if (!node.TryGetPropertyValue(key, out var v)) yield break;
        if (v is JsonObject o) yield return o;
        else if (v is JsonArray array) foreach (var x in array) if (x is JsonObject e) yield return e;
    }

    private static bool MatchObject(JsonObject policy, Func<string, List<Val>?> lookup, Func<string, IEnumerable<JsonObject>>? children)
    {
        var orBranch = true;
        foreach (var (name, value) in policy)
        {
            if (name == "$or")
            {
                orBranch = ((JsonArray)value!).Any(alt => MatchObject((JsonObject)alt!, lookup, children));
                continue;
            }
            if (value is JsonObject nested)
            {
                if (children is null || !children(name).Any(child => MatchBody(nested, child))) return false;
                continue;
            }
            if (!MatchRules(lookup(name), (JsonArray)value!)) return false;
        }
        return orBranch;
    }

    private static bool MatchRules(List<Val>? values, JsonArray rules)
    {
        foreach (var rule in rules)
        {
            if (rule is JsonObject o)
            {
                var (op, arg) = o.First();
                if (op == "exists") { if (arg!.GetValue<bool>() == (values is not null)) return true; continue; }
                if (values is null) continue;
                if (op == "anything-but") { if (values.Count > 0 && values.All(v => !AnythingBut(v, arg!))) return true; continue; }
                if (values.Any(v => Operator(op, arg!, v))) return true;
            }
            else if (values is not null && values.Any(v => Literal(rule, v))) return true;
        }
        return false;
    }

    private static bool Literal(JsonNode? rule, Val v) => rule switch
    {
        null => v.Kind == Kind.Null,
        JsonValue j when j.GetValueKind() == JsonValueKind.String => v.Kind == Kind.Text && v.Text == j.GetValue<string>(),
        JsonValue j when j.GetValueKind() == JsonValueKind.Number => v.Kind == Kind.Number && v.Number == (j.AsDouble() ?? double.NaN),
        JsonValue j when j.GetValueKind() == JsonValueKind.True => v.Kind == Kind.Bool && v.Flag,
        JsonValue j when j.GetValueKind() == JsonValueKind.False => v.Kind == Kind.Bool && !v.Flag,
        _ => false,
    };

    private static bool Operator(string op, JsonNode arg, Val v)
    {
        switch (op)
        {
            case "prefix": return v.Kind == Kind.Text && v.Text.StartsWith(arg.GetValue<string>(), StringComparison.Ordinal);
            case "suffix": return v.Kind == Kind.Text && v.Text.EndsWith(arg.GetValue<string>(), StringComparison.Ordinal);
            case "equals-ignore-case": return v.Kind == Kind.Text && string.Equals(v.Text, arg.GetValue<string>(), StringComparison.OrdinalIgnoreCase);
            case "wildcard": return v.Kind == Kind.Text && WildcardMatch(arg.GetValue<string>(), v.Text);
            case "cidr": return v.Kind == Kind.Text && IPAddress.TryParse(v.Text, out var ip) && IPNetwork.TryParse(arg.GetValue<string>(), out var net) && net.Contains(ip);
            case "numeric":
                if (v.Kind != Kind.Number) return false;
                var a = (JsonArray)arg;
                for (var i = 0; i < a.Count; i += 2)
                    if (!Compare(a[i]!.GetValue<string>(), v.Number, a[i + 1].AsDouble()!.Value)) return false;
                return true;
            default: return false;
        }
    }

    private static bool Compare(string op, double value, double bound) => op switch
    {
        "=" => value == bound, "<" => value < bound, "<=" => value <= bound, ">" => value > bound, _ => value >= bound,
    };

    private static bool AnythingBut(Val v, JsonNode arg) => arg switch
    {
        JsonObject o => o.First().Key == "prefix" ? v.Kind == Kind.Text && v.Text.StartsWith(o.First().Value!.GetValue<string>(), StringComparison.Ordinal)
                                                  : v.Kind == Kind.Text && v.Text.EndsWith(o.First().Value!.GetValue<string>(), StringComparison.Ordinal),
        JsonArray list => list.Any(x => Literal(x, v)),
        _ => Literal(arg, v),
    };

    public static bool WildcardMatch(string pattern, string text)
    {
        var parts = pattern.Split('*');
        if (parts.Length == 1) return pattern == text;
        if (!text.StartsWith(parts[0], StringComparison.Ordinal) || !text.EndsWith(parts[^1], StringComparison.Ordinal) || text.Length < parts[0].Length + parts[^1].Length) return false;
        var at = parts[0].Length;
        var end = text.Length - parts[^1].Length;
        for (var i = 1; i < parts.Length - 1; i++)
        {
            var found = text.IndexOf(parts[i], at, end - at, StringComparison.Ordinal);
            if (found < 0) return false;
            at = found + parts[i].Length;
        }
        return true;
    }
}
