using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudFormation.Template;

public sealed class ParameterDefinition
{
    public string Name { get; init; } = "";
    public string Type { get; init; } = "String";
    public JsonNode? Default { get; init; }
    public bool NoEcho { get; init; }
    public string? Description { get; init; }
    public List<string>? AllowedValues { get; init; }
    public string? AllowedPattern { get; init; }
    public long? MinLength { get; init; }
    public long? MaxLength { get; init; }
    public double? MinValue { get; init; }
    public double? MaxValue { get; init; }
    public string? ConstraintDescription { get; init; }
}

public sealed class ResourceDefinition
{
    public string Logical { get; init; } = "";
    public string Type { get; init; } = "";
    public JsonObject Properties { get; init; } = new();
    public List<string> DependsOn { get; init; } = [];
    public string? Condition { get; init; }
    public string DeletionPolicy { get; init; } = "Delete";
    public string UpdateReplacePolicy { get; init; } = "Delete";
    public JsonNode? Metadata { get; init; }
}

/// <summary>A template after structural checks. Nothing here is resolved: intrinsics are still in place.</summary>
public sealed partial class ParsedTemplate
{
    public JsonObject Root { get; private init; } = new();
    public string? Description { get; private init; }
    public Dictionary<string, ParameterDefinition> Parameters { get; } = new(StringComparer.Ordinal);
    public JsonObject Mappings { get; private init; } = new();
    public JsonObject Conditions { get; private init; } = new();
    public Dictionary<string, ResourceDefinition> Resources { get; } = new(StringComparer.Ordinal);
    public JsonObject Outputs { get; private init; } = new();

    private static readonly HashSet<string> Sections = new(StringComparer.Ordinal)
    {
        "AWSTemplateFormatVersion", "Description", "Metadata", "Parameters", "Mappings", "Conditions", "Resources", "Outputs",
    };

    private static readonly HashSet<string> ResourceKeys = new(StringComparer.Ordinal)
    {
        "Type", "Properties", "DependsOn", "Condition", "DeletionPolicy", "UpdateReplacePolicy", "Metadata",
    };

    private static readonly HashSet<string> ParameterTypes = new(StringComparer.Ordinal) { "String", "Number", "List<Number>", "CommaDelimitedList" };

    private static AwsException Bad(string message) => new("ValidationError", "Template format error: " + message);

    public static bool IsStringParameterType(string type) => type is "String" or "CommaDelimitedList" || type.StartsWith("AWS::", StringComparison.Ordinal) || type.StartsWith("List<AWS::", StringComparison.Ordinal);
    public static bool IsSsmValueType(string type) => type.StartsWith("AWS::SSM::Parameter::Value<", StringComparison.Ordinal);

    public static ParsedTemplate Parse(JsonObject root)
    {
        foreach (var key in root.Select(p => p.Key))
        {
            if (key is "Transform") throw AwsException.NotBuilt("cloudformation", "Transform (macros, AWS::Include and the SAM transform)");
            if (key is "Rules") throw AwsException.NotBuilt("cloudformation", "Rules");
            if (!Sections.Contains(key)) throw Bad($"Unrecognized template section {key}");
        }
        if (root["AWSTemplateFormatVersion"] is { } version && version.ToString() != "2010-09-09") throw Bad($"Unrecognized AWSTemplateFormatVersion {version}");
        if (root["Description"] is { } d && (d is not JsonValue || d.ToString().Length > 1024)) throw Bad("Description must be a string of at most 1024 bytes.");
        if (root["Mappings"] is not null and not JsonObject || root["Conditions"] is not null and not JsonObject || root["Outputs"] is not null and not JsonObject)
            throw Bad("Mappings, Conditions and Outputs must be mappings.");
        var template = new ParsedTemplate
        {
            Root = root, Description = root["Description"]?.ToString(),
            Mappings = root["Mappings"] as JsonObject ?? new JsonObject(), Conditions = root["Conditions"] as JsonObject ?? new JsonObject(), Outputs = root["Outputs"] as JsonObject ?? new JsonObject(),
        };
        if (template.Mappings.Count > 200) throw Bad("A template may hold at most 200 mappings.");
        foreach (var (name, map) in template.Mappings)
        {
            if (!NamePattern().IsMatch(name)) throw Bad($"Mapping name {name} must be alphanumeric.");
            if (map is not JsonObject top || top.Any(t => t.Value is not JsonObject inner || inner.Any(i => i.Value is JsonObject)))
                throw Bad($"Mapping {name} must hold two levels of keys.");
        }
        if (root["Parameters"] is JsonObject parameters)
        {
            if (parameters.Count > 200) throw Bad("A template may hold at most 200 parameters.");
            foreach (var (name, body) in parameters) template.Parameters[name] = ReadParameter(name, body as JsonObject ?? throw Bad($"Parameter {name} must be a mapping."));
        }
        else if (root["Parameters"] is not null) throw Bad("Parameters must be a mapping.");
        if (root["Resources"] is not JsonObject resources || resources.Count == 0) throw Bad("At least one Resources member must be defined.");
        if (resources.Count > 500) throw Bad("A template may hold at most 500 resources.");
        foreach (var (logical, body) in resources) template.Resources[logical] = ReadResource(logical, body as JsonObject ?? throw Bad($"Resource {logical} must be a mapping."));
        foreach (var (name, body) in template.Outputs)
        {
            if (!NamePattern().IsMatch(name)) throw Bad($"Output name {name} must be alphanumeric.");
            if (body is not JsonObject output || output["Value"] is null) throw Bad($"Every Outputs member must contain a Value object ({name}).");
        }
        if (template.Outputs.Count > 200) throw Bad("A template may hold at most 200 outputs.");
        return template;
    }

    private static ParameterDefinition ReadParameter(string name, JsonObject body)
    {
        if (!NamePattern().IsMatch(name)) throw Bad($"Parameter name {name} must be alphanumeric.");
        var type = body["Type"]?.ToString() ?? throw Bad($"Every Parameters object must contain a Type member ({name}).");
        if (!ParameterTypes.Contains(type) && !IsStringParameterType(type)) throw Bad($"Unrecognized parameter type: {type}");
        long? Long(string key) => body[key] is JsonValue v && long.TryParse(v.ToString(), out var l) ? l : null;
        double? Dbl(string key) => body[key] is JsonValue v && double.TryParse(v.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var l) ? l : null;
        return new ParameterDefinition
        {
            Name = name, Type = type, Default = body["Default"], NoEcho = body["NoEcho"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true,
            Description = body["Description"]?.ToString(), AllowedPattern = body["AllowedPattern"]?.ToString(),
            AllowedValues = (body["AllowedValues"] as JsonArray)?.Select(v => v?.ToString() ?? "").ToList(),
            MinLength = Long("MinLength"), MaxLength = Long("MaxLength"), MinValue = Dbl("MinValue"), MaxValue = Dbl("MaxValue"), ConstraintDescription = body["ConstraintDescription"]?.ToString(),
        };
    }

    private static ResourceDefinition ReadResource(string logical, JsonObject body)
    {
        if (!NamePattern().IsMatch(logical)) throw Bad($"Resource name {logical} is non alphanumeric.");
        foreach (var key in body.Select(p => p.Key))
        {
            if (key is "UpdatePolicy" or "CreationPolicy") throw AwsException.NotBuilt("cloudformation", key);
            if (!ResourceKeys.Contains(key)) throw Bad($"Unrecognized resource attribute {key} in resource {logical}");
        }
        var type = body["Type"]?.ToString() ?? throw Bad($"Every Resources object must contain a Type member ({logical}).");
        List<string> depends = body["DependsOn"] switch
        {
            null => [],
            JsonValue v => [v.ToString()],
            JsonArray a => a.Select(x => x?.ToString() ?? "").ToList(),
            _ => throw Bad($"DependsOn of {logical} must be a string or a list of strings."),
        };
        string Policy(string key, params string[] allowed)
        {
            var value = body[key]?.ToString() ?? "Delete";
            return allowed.Contains(value) ? value : throw Bad($"Invalid {key} value {value} on {logical}.");
        }
        return new ResourceDefinition
        {
            Logical = logical, Type = type, Properties = body["Properties"] as JsonObject ?? (body["Properties"] is null ? new JsonObject() : throw Bad($"Properties of {logical} must be a mapping.")),
            DependsOn = depends, Condition = body["Condition"]?.ToString(), Metadata = body["Metadata"],
            DeletionPolicy = Policy("DeletionPolicy", "Delete", "Retain", "Snapshot", "RetainExceptOnCreate"),
            UpdateReplacePolicy = Policy("UpdateReplacePolicy", "Delete", "Retain", "Snapshot"),
        };
    }

    [GeneratedRegex("^[A-Za-z0-9]+$")]
    private static partial Regex NamePattern();
}
