using System.Globalization;
using System.Numerics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudFormation.Template;

/// <summary>Evaluates intrinsic functions, parameters, conditions and mappings of one template.</summary>
public sealed partial class Evaluator
{
    /// <summary>Stands for a value that is only known after a resource exists. Anything built from it is unknown too.</summary>
    public const string Unknown = "\u0001unknown\u0001";

    private static readonly JsonObject NoValue = new();

    public required ParsedTemplate Template { get; init; }
    public required IReadOnlyDictionary<string, JsonNode?> Parameters { get; init; }
    public required string Region { get; init; }
    public required string Account { get; init; }
    public required string StackName { get; init; }
    public required string StackId { get; init; }
    public IReadOnlyList<string> NotificationArns { get; init; } = [];

    /// <summary>The identifier of a resource, or null when the resource is not part of the stack.</summary>
    public Func<string, string?>? ResourceId { get; init; }
    public Func<string, string, JsonNode?>? ResourceAttribute { get; init; }
    public Func<string, string?>? ImportValue { get; init; }

    private readonly Dictionary<string, bool> _conditions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _evaluating = new(StringComparer.Ordinal);
    private int _steps;
    private const int MaxSteps = 500_000;

    private static AwsException Bad(string message) => new("ValidationError", "Template error: " + message);

    public static bool HasUnknown(JsonNode? node) => node switch
    {
        null => false,
        JsonValue v => v.TryGetValue<string>(out var s) && s.Contains(Unknown, StringComparison.Ordinal),
        JsonObject o => o.Any(p => HasUnknown(p.Value)),
        JsonArray a => a.Any(HasUnknown),
        _ => false,
    };

    private static JsonNode UnknownValue() => JsonValue.Create(Unknown);

    public static string Text(JsonNode? node) => node switch
    {
        null => "",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "true" : "false",
        JsonValue v when v.TryGetValue<long>(out var l) => l.ToString(CultureInfo.InvariantCulture),
        JsonValue v when v.TryGetValue<double>(out var d) => d.ToString("R", CultureInfo.InvariantCulture),
        JsonValue v => v.ToString(),
        _ => node.ToJsonString(),
    };

    public bool Condition(string name)
    {
        if (_conditions.TryGetValue(name, out var known)) return known;
        if (!Template.Conditions.TryGetPropertyValue(name, out var definition)) throw Bad($"Unresolved condition dependency {name} in the Resources block of the template");
        if (!_evaluating.Add(name)) throw Bad("Circular condition dependency.");
        try { return _conditions[name] = Truth(definition, 0); }
        finally { _evaluating.Remove(name); }
    }

    public IReadOnlyDictionary<string, bool> AllConditions() => Template.Conditions.ToDictionary(p => p.Key, p => Condition(p.Key));

    private bool Truth(JsonNode? node, int depth)
    {
        if (depth > 64) throw Bad("Conditions are nested too deeply.");
        if (node is JsonObject o && o.Count == 1)
        {
            var (key, value) = o.First();
            switch (key)
            {
                case "Condition": return Condition(Text(value));
                case "Fn::And" or "Fn::Or":
                    var items = (value as JsonArray)?.ToList() ?? throw Bad($"{key} needs a list.");
                    if (items.Count is < 2 or > 10) throw Bad($"{key} needs between 2 and 10 conditions.");
                    return key == "Fn::And" ? items.All(i => Truth(i, depth + 1)) : items.Any(i => Truth(i, depth + 1));
                case "Fn::Not":
                    return value is JsonArray { Count: 1 } one ? !Truth(one[0], depth + 1) : throw Bad("Fn::Not needs a list with one condition.");
                case "Fn::Equals":
                    if (value is not JsonArray { Count: 2 } pair) throw Bad("Fn::Equals needs two values.");
                    var a = Eval(pair[0], depth + 1);
                    var b = Eval(pair[1], depth + 1);
                    if (HasUnknown(a) || HasUnknown(b)) throw Bad("A condition cannot depend on a resource attribute.");
                    return Text(a) == Text(b);
            }
        }
        var evaluated = Eval(node, depth + 1);
        return Text(evaluated).Equals("true", StringComparison.OrdinalIgnoreCase) ? true : Text(evaluated).Equals("false", StringComparison.OrdinalIgnoreCase) ? false : throw Bad("A condition must evaluate to true or false.");
    }

    /// <summary>Evaluates a value. A result of null means the property is absent (AWS::NoValue).</summary>
    public JsonNode? Evaluate(JsonNode? node)
    {
        var result = Eval(node, 0);
        return ReferenceEquals(result, NoValue) ? null : result;
    }

    private JsonNode? Eval(JsonNode? node, int depth)
    {
        if (depth > 90) throw Bad("The template is nested too deeply.");
        if (++_steps > MaxSteps) throw Bad("The template is too large to evaluate.");
        switch (node)
        {
            case null: return null;
            case JsonObject o when o.Count == 1 && Intrinsic(o.First()) is { } name:
                return Apply(name, o.First().Value, depth);
            case JsonObject o:
                var copy = new JsonObject();
                foreach (var (k, v) in o)
                {
                    var r = Eval(v, depth + 1);
                    if (!ReferenceEquals(r, NoValue)) copy[k] = r;
                }
                return copy;
            case JsonArray a:
                var list = new JsonArray();
                foreach (var v in a)
                {
                    var r = Eval(v, depth + 1);
                    if (!ReferenceEquals(r, NoValue)) list.Add(r);
                }
                return list;
            default: return node.DeepClone();
        }
    }

    private static string? Intrinsic(KeyValuePair<string, JsonNode?> pair) => pair.Key == "Ref" || pair.Key.StartsWith("Fn::", StringComparison.Ordinal) ? pair.Key : null;

    private JsonNode? Apply(string name, JsonNode? argument, int depth)
    {
        switch (name)
        {
            case "Ref": return Reference(Text(argument), depth);
            case "Fn::GetAtt": return GetAtt(argument, depth);
            case "Fn::Sub": return Substitute(argument, depth);
            case "Fn::Join":
                var join = Args(argument, 2, "Fn::Join", depth);
                if (HasUnknown(join[0]) || HasUnknown(join[1])) return UnknownValue();
                if (join[1] is not JsonArray parts) throw Bad("Fn::Join needs a list of values to join.");
                return JsonValue.Create(string.Join(Text(join[0]), parts.Select(Text)));
            case "Fn::Select":
                var select = Args(argument, 2, "Fn::Select", depth);
                if (HasUnknown(select[0]) || HasUnknown(select[1])) return UnknownValue();
                if (!int.TryParse(Text(select[0]), out var index) || index < 0 || select[1] is not JsonArray source || index >= source.Count) throw Bad("Fn::Select index is out of range.");
                return source[index]?.DeepClone();
            case "Fn::Split":
                var split = Args(argument, 2, "Fn::Split", depth);
                if (HasUnknown(split[0]) || HasUnknown(split[1])) return UnknownValue();
                var delimiter = Text(split[0]);
                if (delimiter.Length == 0) throw Bad("Fn::Split needs a delimiter.");
                return new JsonArray(Text(split[1]).Split(delimiter).Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
            case "Fn::FindInMap": return FindInMap(argument, depth);
            case "Fn::If":
                var branches = (argument as JsonArray)?.ToList() ?? throw Bad("Fn::If needs a list.");
                if (branches.Count != 3) throw Bad("Fn::If needs a condition and two values.");
                return Eval(Condition(Text(branches[0])) ? branches[1] : branches[2], depth + 1);
            case "Fn::Equals" or "Fn::And" or "Fn::Or" or "Fn::Not":
                return JsonValue.Create(Truth(new JsonObject { [name] = argument?.DeepClone() }, depth + 1));
            case "Fn::Base64":
                var text = Eval(argument, depth + 1);
                return HasUnknown(text) ? UnknownValue() : JsonValue.Create(Convert.ToBase64String(Encoding.UTF8.GetBytes(Text(text))));
            case "Fn::Cidr": return Cidr(argument, depth);
            case "Fn::GetAZs":
                var region = Text(Eval(argument, depth + 1));
                if (region.Length == 0) region = Region;
                if (region != Region) throw Bad($"Fn::GetAZs for {region} is not available; only the stack region {Region} is.");
                return new JsonArray(Region + "a", Region + "b", Region + "c");
            case "Fn::ImportValue":
                var export = Eval(argument, depth + 1);
                if (HasUnknown(export)) return UnknownValue();
                return JsonValue.Create(ImportValue?.Invoke(Text(export)) ?? throw new AwsException("ValidationError", $"No export named {Text(export)} found."));
            case "Fn::Length":
                var list = Eval(argument, depth + 1);
                return list is JsonArray l ? JsonValue.Create(l.Count) : throw Bad("Fn::Length needs a list.");
            case "Fn::ToJsonString":
                var value = Eval(argument, depth + 1);
                return HasUnknown(value) ? UnknownValue() : JsonValue.Create(value?.ToJsonString(Wire.Options) ?? "null");
            case "Fn::Transform": throw AwsException.NotBuilt("cloudformation", "Fn::Transform");
            default: throw Bad($"Unrecognized intrinsic function {name}");
        }
    }

    private List<JsonNode?> Args(JsonNode? argument, int count, string name, int depth)
    {
        if (argument is not JsonArray array || array.Count != count) throw Bad($"{name} needs a list of {count} values.");
        return array.Select(a => Eval(a, depth + 1)).ToList();
    }

    private JsonNode? Reference(string name, int depth)
    {
        switch (name)
        {
            case "AWS::Region": return JsonValue.Create(Region);
            case "AWS::AccountId": return JsonValue.Create(Account);
            case "AWS::StackName": return JsonValue.Create(StackName);
            case "AWS::StackId": return JsonValue.Create(StackId);
            case "AWS::Partition": return JsonValue.Create("aws");
            case "AWS::URLSuffix": return JsonValue.Create("amazonaws.com");
            case "AWS::NotificationARNs": return new JsonArray(NotificationArns.Select(a => (JsonNode?)JsonValue.Create(a)).ToArray());
            case "AWS::NoValue": return NoValue;
        }
        if (Parameters.TryGetValue(name, out var parameter)) return parameter?.DeepClone();
        if (Template.Parameters.ContainsKey(name)) return JsonValue.Create("");
        var id = ResourceId?.Invoke(name);
        if (id is null) throw Bad($"Unresolved resource dependencies [{name}] in the Resources block of the template");
        return JsonValue.Create(id);
    }

    private JsonNode? GetAtt(JsonNode? argument, int depth)
    {
        string resource, attribute;
        if (argument is JsonValue v && v.TryGetValue<string>(out var path))
        {
            var dot = path.IndexOf('.');
            if (dot <= 0) throw Bad("Fn::GetAtt needs a resource and an attribute.");
            (resource, attribute) = (path[..dot], path[(dot + 1)..]);
        }
        else
        {
            var pair = Args(argument, 2, "Fn::GetAtt", depth);
            (resource, attribute) = (Text(pair[0]), Text(pair[1]));
        }
        if (!Template.Resources.ContainsKey(resource)) throw Bad($"Unresolved resource dependencies [{resource}] in the Resources block of the template");
        return ResourceAttribute?.Invoke(resource, attribute) ?? UnknownValue();
    }

    private JsonNode? Substitute(JsonNode? argument, int depth)
    {
        string pattern;
        var variables = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (argument is JsonValue v && v.TryGetValue<string>(out var single)) pattern = single;
        else if (argument is JsonArray { Count: 2 } pair && pair[0] is JsonValue p && p.TryGetValue<string>(out var first) && pair[1] is JsonObject map)
        {
            pattern = first;
            foreach (var (k, value) in map) variables[k] = Eval(value, depth + 1);
        }
        else throw Bad("Fn::Sub needs a string, or a string and a map of variables.");
        var unknown = false;
        var result = SubPattern().Replace(pattern, m =>
        {
            var token = m.Groups[1].Value;
            if (token.StartsWith('!')) return "${" + token[1..] + "}";
            if (variables.TryGetValue(token, out var local)) { unknown |= HasUnknown(local); return Text(local); }
            JsonNode? resolved;
            var dot = token.IndexOf('.');
            if (dot > 0 && Template.Resources.ContainsKey(token[..dot])) resolved = GetAtt(new JsonArray(token[..dot], token[(dot + 1)..]), depth + 1);
            else resolved = Reference(token, depth + 1);
            unknown |= HasUnknown(resolved);
            return resolved is JsonArray ? throw Bad($"Fn::Sub cannot put a list into a string ({token}).") : Text(resolved);
        });
        return unknown ? UnknownValue() : JsonValue.Create(result);
    }

    private JsonNode? FindInMap(JsonNode? argument, int depth)
    {
        if (argument is not JsonArray array || array.Count is < 3 or > 4) throw Bad("Fn::FindInMap needs a map name and two keys.");
        var parts = array.Take(3).Select(a => Eval(a, depth + 1)).ToList();
        if (parts.Any(HasUnknown)) return UnknownValue();
        var (map, first, second) = (Text(parts[0]), Text(parts[1]), Text(parts[2]));
        if (Template.Mappings[map] is JsonObject top && top[first] is JsonObject inner && inner[second] is { } found) return found.DeepClone();
        if (array.Count == 4 && array[3] is JsonObject options && options["DefaultValue"] is { } fallback) return Eval(fallback, depth + 1);
        throw Bad($"Unable to get mapping for {map}::{first}::{second}");
    }

    private JsonNode? Cidr(JsonNode? argument, int depth)
    {
        var args = Args(argument, 3, "Fn::Cidr", depth);
        if (args.Any(HasUnknown)) return UnknownValue();
        var block = Text(args[0]);
        if (!int.TryParse(Text(args[1]), out var count) || count is < 1 or > 256) throw Bad("Fn::Cidr count must be between 1 and 256.");
        if (!int.TryParse(Text(args[2]), out var bits) || bits < 0) throw Bad("Fn::Cidr cidrBits must be a non-negative number.");
        var slash = block.IndexOf('/');
        if (slash < 0 || !IPAddress.TryParse(block[..slash], out var address) || !int.TryParse(block[(slash + 1)..], out var prefix)) throw Bad("Fn::Cidr needs an address block such as 10.0.0.0/16.");
        var width = address.AddressFamily == AddressFamily.InterNetwork ? 32 : address.AddressFamily == AddressFamily.InterNetworkV6 ? 128 : throw Bad("Unsupported address family.");
        if (prefix < 0 || prefix > width || bits > width - prefix) throw Bad("Fn::Cidr cidrBits does not fit in the address block.");
        var bytes = address.GetAddressBytes();
        var baseValue = new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
        var size = BigInteger.One << bits;
        var mask = ((BigInteger.One << width) - 1) ^ ((BigInteger.One << (width - prefix)) - 1);
        baseValue &= mask;
        if (size * count > BigInteger.One << (width - prefix)) throw Bad("Fn::Cidr asks for more subnets than the block holds.");
        var result = new JsonArray();
        for (var i = 0; i < count; i++)
        {
            var value = baseValue + size * i;
            var raw = value.ToByteArray(isUnsigned: true, isBigEndian: true);
            var padded = new byte[width / 8];
            raw.CopyTo(padded, padded.Length - raw.Length);
            result.Add($"{new IPAddress(padded)}/{width - bits}");
        }
        return result;
    }

    /// <summary>Names a template value depends on: resources it refers to, honoring the branch of each Fn::If.</summary>
    public IEnumerable<string> References(JsonNode? node)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        Collect(node, found, 0);
        return found.Where(n => !n.StartsWith("AWS::", StringComparison.Ordinal) && !Template.Parameters.ContainsKey(n));
    }

    private void Collect(JsonNode? node, HashSet<string> found, int depth)
    {
        if (depth > 90) throw Bad("The template is nested too deeply.");
        switch (node)
        {
            case JsonObject o when o.Count == 1 && Intrinsic(o.First()) is { } name:
                var argument = o.First().Value;
                switch (name)
                {
                    case "Ref": found.Add(Text(argument)); return;
                    case "Fn::GetAtt":
                        var head = argument is JsonArray a && a.Count > 0 ? Text(a[0]) : Text(argument);
                        found.Add(head.Contains('.') && argument is not JsonArray ? head[..head.IndexOf('.')] : head);
                        if (argument is JsonArray { Count: > 1 } attr) Collect(attr[1], found, depth + 1);
                        return;
                    case "Fn::Sub":
                        var text = argument is JsonArray { Count: 2 } pair ? Text(pair[0]) : Text(argument);
                        var locals = argument is JsonArray { Count: 2 } p2 && p2[1] is JsonObject m ? m.Select(x => x.Key).ToHashSet() : [];
                        foreach (Match match in SubPattern().Matches(text))
                        {
                            var token = match.Groups[1].Value;
                            if (token.StartsWith('!') || locals.Contains(token)) continue;
                            found.Add(token.Contains('.') ? token[..token.IndexOf('.')] : token);
                        }
                        if (argument is JsonArray { Count: 2 } p3) Collect(p3[1], found, depth + 1);
                        return;
                    case "Fn::If":
                        if (argument is JsonArray { Count: 3 } branches) { Collect(Condition(Text(branches[0])) ? branches[1] : branches[2], found, depth + 1); return; }
                        break;
                    case "Fn::FindInMap" or "Fn::ImportValue" or "Fn::Base64" or "Fn::Join" or "Fn::Select" or "Fn::Split" or "Fn::Cidr" or "Fn::GetAZs" or "Fn::Length" or "Fn::ToJsonString" or "Fn::Equals" or "Fn::And" or "Fn::Or" or "Fn::Not":
                        break;
                }
                Collect(argument, found, depth + 1);
                return;
            case JsonObject o2:
                foreach (var (_, v) in o2) Collect(v, found, depth + 1);
                return;
            case JsonArray arr:
                foreach (var v in arr) Collect(v, found, depth + 1);
                return;
        }
    }

    [GeneratedRegex(@"\$\{([^}]+)\}")]
    private static partial Regex SubPattern();
}
