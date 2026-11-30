using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace LocalCloud.Services.CloudFormation.Template;

/// <summary>Reads a JSON or YAML template into one JSON tree. Short-form intrinsics become their long form.</summary>
public static class TemplateReader
{
    public const int MaxInlineBytes = 51_200;
    public const int MaxUrlBytes = 1_000_000;
    private const int MaxNodes = 200_000;
    private const int MaxDepth = 100;

    private static AwsException Bad(string message) => new("ValidationError", "Template format error: " + message);

    public static JsonObject Read(string body, int limit = MaxInlineBytes)
    {
        if (string.IsNullOrWhiteSpace(body)) throw Bad("Template body is empty.");
        if (System.Text.Encoding.UTF8.GetByteCount(body) > limit) throw new AwsException("ValidationError", $"Template may not exceed {limit} bytes in size.");
        var node = body.TrimStart().StartsWith('{') ? ReadJson(body) : ReadYaml(body);
        return node as JsonObject ?? throw Bad("The template must be a mapping.");
    }

    private static JsonNode? ReadJson(string body)
    {
        try { return JsonNode.Parse(body, null, new JsonDocumentOptions { MaxDepth = MaxDepth, CommentHandling = JsonCommentHandling.Disallow }); }
        catch (Exception e) when (e is JsonException or ArgumentException) { throw Bad("JSON not well-formed. " + e.Message); }
    }

    private static JsonNode? ReadYaml(string body)
    {
        var stream = new YamlStream();
        try { stream.Load(new StringReader(body)); }
        catch (Exception e) when (e is YamlException or SemanticErrorException or InvalidOperationException or ArgumentException) { throw Bad("YAML not well-formed. " + e.Message); }
        if (stream.Documents.Count != 1) throw Bad("The template must hold exactly one YAML document.");
        var budget = MaxNodes;
        return Convert(stream.Documents[0].RootNode, 0, ref budget);
    }

    private static readonly HashSet<string> ShortForms = new(StringComparer.Ordinal)
    {
        "Ref", "Condition", "Base64", "Cidr", "FindInMap", "GetAtt", "GetAZs", "ImportValue", "Join", "Select", "Split", "Sub", "Transform",
        "And", "Equals", "If", "Not", "Or", "Length", "ToJsonString",
    };

    private static JsonNode? Convert(YamlNode node, int depth, ref int budget)
    {
        if (--budget < 0) throw Bad("The template expands to too many nodes.");
        if (depth > MaxDepth) throw Bad("The template is nested too deeply.");
        JsonNode? value;
        switch (node)
        {
            case YamlScalarNode scalar: value = Scalar(scalar); break;
            case YamlSequenceNode sequence:
                var array = new JsonArray();
                foreach (var child in sequence.Children) array.Add(Convert(child, depth + 1, ref budget));
                value = array;
                break;
            case YamlMappingNode mapping:
                var o = new JsonObject();
                foreach (var (k, v) in mapping.Children)
                {
                    if (k is not YamlScalarNode key) throw Bad("A mapping key must be a scalar.");
                    var name = key.Value ?? "";
                    if (name == "<<") throw Bad("YAML merge keys are not supported.");
                    if (o.ContainsKey(name)) throw Bad($"The key {name} appears twice.");
                    o[name] = Convert(v, depth + 1, ref budget);
                }
                value = o;
                break;
            default: throw Bad("An alias to an unknown node.");
        }
        if (node.Tag.IsEmpty || node.Tag.Value is null) return value;
        var tag = node.Tag.Value;
        if (tag.StartsWith("tag:yaml.org,2002:", StringComparison.Ordinal)) return value;
        if (!tag.StartsWith('!') || !ShortForms.Contains(tag[1..])) throw Bad($"The YAML tag {tag} is not supported.");
        var name2 = tag[1..];
        if (name2 == "GetAtt" && value is JsonValue text && text.TryGetValue<string>(out var path))
        {
            var dot = path.IndexOf('.');
            if (dot <= 0) throw Bad("Fn::GetAtt needs a resource and an attribute.");
            value = new JsonArray(path[..dot], path[(dot + 1)..]);
        }
        return new JsonObject { [name2 is "Ref" or "Condition" ? name2 : "Fn::" + name2] = value };
    }

    private static JsonNode? Scalar(YamlScalarNode scalar)
    {
        var text = scalar.Value ?? "";
        if (scalar.Style != ScalarStyle.Plain || !scalar.Tag.IsEmpty && scalar.Tag.Value is { } t && t.StartsWith('!')) return JsonValue.Create(text);
        switch (text)
        {
            case "true" or "True" or "TRUE": return JsonValue.Create(true);
            case "false" or "False" or "FALSE": return JsonValue.Create(false);
            case "null" or "Null" or "NULL" or "~": return null;
            case "": return null;
        }
        if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l) && !(text.Length > 1 && text.TrimStart('-', '+').StartsWith('0'))) return JsonValue.Create(l);
        if (text.Contains('.') && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) && !text.StartsWith('.')) return JsonValue.Create(d);
        return JsonValue.Create(text);
    }
}
