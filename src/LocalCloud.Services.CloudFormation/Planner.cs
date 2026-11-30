using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;
using LocalCloud.Services.CloudFormation.Providers;
using LocalCloud.Services.CloudFormation.Template;

namespace LocalCloud.Services.CloudFormation;

/// <summary>A template checked against its parameters: which resources exist, in which order, and what each needs.</summary>
internal sealed class TemplatePlan
{
    public required ParsedTemplate Template { get; init; }
    public required Dictionary<string, JsonNode?> Values { get; init; }
    public required List<ResourceDefinition> Included { get; init; }
    public required Dictionary<string, List<string>> Dependencies { get; init; }
    public required List<string> Imports { get; init; }
    public required HashSet<string> Capabilities { get; init; }
    public required IReadOnlyDictionary<string, bool> Conditions { get; init; }
    public ResourceDefinition Resource(string logical) => Included.First(r => r.Logical == logical);
    public bool Has(string logical) => Included.Any(r => r.Logical == logical);
}

internal enum Decision { None, Update, Replace }

internal sealed record ResourceChange(Decision Decision, string Replacement, List<ChangeDetail> Details);

internal static class Planner
{
    public const string NestedType = ProviderRegistry.NestedStack;
    private static AwsException Bad(string message) => new("ValidationError", message);

    private static readonly HashSet<string> IamTypes = new(StringComparer.Ordinal)
    {
        "AWS::IAM::Role", "AWS::IAM::User", "AWS::IAM::Group", "AWS::IAM::Policy", "AWS::IAM::ManagedPolicy",
    };

    private static readonly Dictionary<string, string> NameProperties = new(StringComparer.Ordinal)
    {
        ["AWS::IAM::Role"] = "RoleName", ["AWS::IAM::User"] = "UserName", ["AWS::IAM::Group"] = "GroupName", ["AWS::IAM::ManagedPolicy"] = "ManagedPolicyName",
    };

    public static ResourceProvider? Provider(string type) => ProviderRegistry.All.GetValueOrDefault(type);

    public static bool IsKnownType(string type) => type == NestedType || ProviderRegistry.All.ContainsKey(type);

    public static IReadOnlyDictionary<string, Prop> SchemaOf(string type) => type == NestedType ? NestedSchema : ProviderRegistry.All[type].Properties;

    public static readonly IReadOnlyDictionary<string, Prop> NestedSchema = new Dictionary<string, Prop>
    {
        ["TemplateURL"] = new(true, false), ["Parameters"] = new(), ["Tags"] = new(), ["TimeoutInMinutes"] = new(), ["NotificationARNs"] = new(),
    };

    // ---- parameters ----

    public static bool SupportedCapability(string capability) => capability is "CAPABILITY_IAM" or "CAPABILITY_NAMED_IAM" or "CAPABILITY_AUTO_EXPAND";

    /// <summary>Checks supplied values against declarations and turns them into typed values. SSM-backed values are resolved by the caller of this method.</summary>
    public static Dictionary<string, JsonNode?> ParameterValues(ParsedTemplate template, IReadOnlyDictionary<string, string> effective)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var (name, definition) in template.Parameters)
        {
            var text = effective[name];
            values[name] = definition.Type switch
            {
                "Number" => JsonValue.Create(text),
                "List<Number>" => new JsonArray(Split(text).Select(s => (JsonNode?)s).ToArray()),
                "CommaDelimitedList" => new JsonArray(Split(text).Select(s => (JsonNode?)s).ToArray()),
                var t when t.StartsWith("List<", StringComparison.Ordinal) || t.EndsWith("<List<String>>", StringComparison.Ordinal) || t.EndsWith("<CommaDelimitedList>", StringComparison.Ordinal) =>
                    new JsonArray(Split(text).Select(s => (JsonNode?)s).ToArray()),
                _ => JsonValue.Create(text),
            };
        }
        return values;
    }

    private static List<string> Split(string text) => text.Length == 0 ? [] : text.Split(',').Select(s => s.Trim()).ToList();

    public static void CheckConstraints(ParameterDefinition d, string value)
    {
        string Failed(string why) => d.ConstraintDescription ?? $"Parameter {d.Name} {why}";
        if (d.AllowedValues is { Count: > 0 } allowed && !allowed.Contains(value, StringComparer.Ordinal)) throw Bad($"Parameter {d.Name} failed to satisfy constraint: {d.ConstraintDescription ?? "Allowed values are " + string.Join(", ", allowed)}");
        if (d.AllowedPattern is { } pattern)
        {
            bool ok;
            try { ok = Regex.IsMatch(value, "^(?:" + pattern + ")$", RegexOptions.None, TimeSpan.FromMilliseconds(250)); }
            catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException) { throw Bad($"Parameter {d.Name} has an AllowedPattern that cannot be evaluated."); }
            if (!ok) throw Bad($"Parameter {d.Name} failed to satisfy constraint: {d.ConstraintDescription ?? "AllowedPattern " + pattern}");
        }
        if (d.MinLength is { } min && value.Length < min) throw Bad($"Parameter {d.Name} failed to satisfy constraint: {Failed("must be at least " + min + " characters")}");
        if (d.MaxLength is { } max && value.Length > max) throw Bad($"Parameter {d.Name} failed to satisfy constraint: {Failed("must be at most " + max + " characters")}");
        if (d.Type == "Number")
        {
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) throw Bad($"Parameter {d.Name} must be a number.");
            if (d.MinValue is { } lo && number < lo) throw Bad($"Parameter {d.Name} failed to satisfy constraint: {Failed("must be at least " + lo)}");
            if (d.MaxValue is { } hi && number > hi) throw Bad($"Parameter {d.Name} failed to satisfy constraint: {Failed("must be at most " + hi)}");
        }
    }

    // ---- the plan ----

    /// <summary>Validates a template and orders its resources. Resource values stay unknown; only parameters and conditions are resolved.</summary>
    public static TemplatePlan Build(ParsedTemplate template, Dictionary<string, JsonNode?> values, string region, string account, string stackName, string stackId,
        IReadOnlyList<string> notifications, Func<string, string?> exports)
    {
        var imports = new List<string>();
        string? Import(string name)
        {
            imports.Add(name);
            return exports(name);
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var staticEvaluator = new Evaluator
        {
            Template = template, Parameters = values, Region = region, Account = account, StackName = stackName, StackId = stackId, NotificationArns = notifications, ImportValue = Import,
            ResourceId = name => names.Contains(name) ? Evaluator.Unknown : null,
            ResourceAttribute = (name, attribute) => CheckAttribute(template.Resources[name], attribute),
        };
        var conditions = staticEvaluator.AllConditions();

        var included = template.Resources.Values.Where(r => r.Condition is null || (conditions.TryGetValue(r.Condition, out var on) ? on : throw Bad($"Template format error: Unresolved condition dependency {r.Condition} in the Resources block of the template"))).ToList();
        foreach (var r in included) names.Add(r.Logical);

        var unknown = included.Where(r => !IsKnownType(r.Type)).Select(r => r.Type).Distinct().Order().ToList();
        if (unknown.Count > 0)
        {
            if (unknown.Any(t => t.StartsWith("Custom::", StringComparison.Ordinal) || t == "AWS::CloudFormation::CustomResource"))
                throw AwsException.NotBuilt("cloudformation", "Custom resources (they need Lambda and a local presigned S3 response URL)");
            if (unknown.Any(t => t is "AWS::CloudFormation::Macro" or "AWS::CloudFormation::StackSet" or "AWS::Serverless::Function"))
                throw AwsException.NotBuilt("cloudformation", "Macros, StackSets and the SAM transform");
            throw Bad($"Template format error: Unrecognized resource types: [{string.Join(", ", unknown)}]");
        }

        var dependencies = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var r in included)
        {
            var set = new List<string>();
            foreach (var d in r.DependsOn.Concat(staticEvaluator.References(r.Properties)))
            {
                if (!names.Contains(d)) throw Bad($"Template format error: Unresolved resource dependencies [{d}] in the Resources block of the template");
                if (d != r.Logical && !set.Contains(d)) set.Add(d);
                if (d == r.Logical) throw Bad($"Circular dependency between resources: [{r.Logical}]");
            }
            dependencies[r.Logical] = set;
        }
        var ordered = Order(included, dependencies);

        var capabilities = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in included)
        {
            if (r.DeletionPolicy == "Snapshot" || r.UpdateReplacePolicy == "Snapshot") throw Bad($"Template error: {r.Logical}: Snapshot is not supported for {r.Type}.");
            if (!IamTypes.Contains(r.Type)) continue;
            capabilities.Add("CAPABILITY_IAM");
            if (NameProperties.TryGetValue(r.Type, out var nameProperty) && r.Properties[nameProperty] is not null) capabilities.Add("CAPABILITY_NAMED_IAM");
        }

        // Every resource and output is evaluated once with unknown resource values so that bad intrinsics fail before anything is created.
        foreach (var r in ordered)
        {
            var properties = staticEvaluator.Evaluate(r.Properties) as JsonObject ?? new JsonObject();
            ValidateProperties(r, properties);
        }
        foreach (var (name, body) in template.Outputs)
        {
            var output = (JsonObject)body!;
            if (output["Condition"] is { } c && !staticEvaluator.Condition(Evaluator.Text(c))) continue;
            _ = staticEvaluator.Evaluate(output["Value"]);
            if (output["Export"] is JsonObject export) _ = staticEvaluator.Evaluate(export["Name"]);
            _ = name;
        }
        return new TemplatePlan
        {
            Template = template, Values = values, Included = ordered, Dependencies = dependencies, Imports = imports.Distinct().ToList(), Capabilities = capabilities, Conditions = conditions,
        };
    }

    private static JsonNode CheckAttribute(ResourceDefinition resource, string attribute)
    {
        if (resource.Type == NestedType && attribute.StartsWith("Outputs.", StringComparison.Ordinal)) return JsonValue.Create(Evaluator.Unknown);
        if (resource.Type != NestedType && Provider(resource.Type) is { } provider && provider.Attributes.Contains(attribute)) return JsonValue.Create(Evaluator.Unknown);
        throw Bad($"Template error: resource {resource.Logical} does not support attribute type {attribute} in Fn::GetAtt");
    }

    public static void ValidateProperties(ResourceDefinition resource, JsonObject properties)
    {
        var schema = SchemaOf(resource.Type);
        foreach (var (name, _) in properties)
            if (!schema.ContainsKey(name)) throw Bad($"Template format error: Encountered unsupported property {name} on {resource.Logical} ({resource.Type}); the property does not exist or is not built in Material Local Cloud.");
        var missing = schema.Where(p => p.Value.Required && properties[p.Key] is null).Select(p => p.Key).ToList();
        if (missing.Count > 0) throw Bad($"Template format error: Property validation failure for {resource.Logical}: [required key [{string.Join(", ", missing)}] not found]");
    }

    private static List<ResourceDefinition> Order(List<ResourceDefinition> included, Dictionary<string, List<string>> dependencies)
    {
        var remaining = included.ToDictionary(r => r.Logical, StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<ResourceDefinition>();
        while (remaining.Count > 0)
        {
            var ready = included.Where(r => remaining.ContainsKey(r.Logical) && dependencies[r.Logical].All(done.Contains)).ToList();
            if (ready.Count == 0)
                throw Bad($"Circular dependency between resources: [{string.Join(", ", included.Where(r => remaining.ContainsKey(r.Logical)).Select(r => r.Logical))}]");
            foreach (var r in ready)
            {
                ordered.Add(r);
                done.Add(r.Logical);
                remaining.Remove(r.Logical);
            }
        }
        return ordered;
    }

    /// <summary>Compares the stored properties of an existing resource with its new ones.</summary>
    public static ResourceChange Decide(string oldType, JsonObject oldProperties, ResourceDefinition resource, JsonObject newProperties)
    {
        var details = new List<ChangeDetail>();
        if (oldType != resource.Type) return new ResourceChange(Decision.Replace, "True", [new ChangeDetail { Name = "Type", Requires = "Always" }]);
        var schema = SchemaOf(resource.Type);
        var names = oldProperties.Select(p => p.Key).Concat(newProperties.Select(p => p.Key)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var replacement = "False";
        foreach (var name in names)
        {
            var before = oldProperties[name];
            var after = newProperties[name];
            if (ResourceProvider.Normalize(before)?.ToJsonString() == ResourceProvider.Normalize(after)?.ToJsonString() && !Evaluator.HasUnknown(after)) continue;
            var replaces = schema.TryGetValue(name, out var p) && p.Replaces;
            var conditional = Evaluator.HasUnknown(after);
            details.Add(new ChangeDetail { Name = name, Requires = replaces ? conditional ? "Conditional" : "Always" : "Never", Evaluation = conditional ? "Dynamic" : "Static" });
            if (replaces) replacement = conditional && replacement == "False" ? "Conditional" : "True";
        }
        if (details.Count == 0) return new ResourceChange(Decision.None, "False", details);
        return new ResourceChange(replacement == "True" ? Decision.Replace : Decision.Update, replacement, details);
    }

    // ---- stack policy ----

    /// <summary>Evaluates a stack policy for one update action. Without any policy every action is allowed.</summary>
    public static string? PolicyDenies(string? policyText, string action, string logical, string type)
    {
        if (string.IsNullOrWhiteSpace(policyText)) return null;
        var policy = JsonNode.Parse(policyText) as JsonObject ?? throw Bad("Error validating stack policy: the policy must be an object.");
        var allowed = false;
        foreach (var statement in policy.Array("Statement")?.OfType<JsonObject>() ?? [])
        {
            if (!StatementMatches(statement, action, logical, type)) continue;
            if (Evaluator.Text(statement["Effect"]) == "Deny") return $"Action denied by stack policy: Statement [{statement.ToJsonString(Wire.Options)}] does not allow [{action}] for resource [{logical}].";
            allowed = true;
        }
        return allowed ? null : $"Action denied by stack policy: no statement allows [{action}] for resource [{logical}].";
    }

    private static bool StatementMatches(JsonObject statement, string action, string logical, string type)
    {
        bool Any(JsonNode? node, Func<string, bool> test) => node switch { JsonArray a => a.Any(x => test(Evaluator.Text(x))), null => false, _ => test(Evaluator.Text(node)) };
        if (!Any(statement["Action"], a => a == "Update:*" || a == action || (a.EndsWith('*') && action.StartsWith(a[..^1], StringComparison.Ordinal)))) return false;
        if (statement["Resource"] is not null && !Any(statement["Resource"], r => r == "*" || r == "LogicalResourceId/" + logical || (r.StartsWith("LogicalResourceId/", StringComparison.Ordinal) && r.EndsWith('*') && ("LogicalResourceId/" + logical).StartsWith(r[..^1], StringComparison.Ordinal)))) return false;
        if (statement["NotResource"] is not null && Any(statement["NotResource"], r => r == "LogicalResourceId/" + logical)) return false;
        if (statement["Condition"] is JsonObject condition && condition["StringEquals"] is JsonObject equals && equals["ResourceType"] is { } types && !Any(types, t => t == type)) return false;
        if (statement["Condition"] is JsonObject like && like["StringLike"] is JsonObject pattern && pattern["ResourceType"] is { } globs
            && !Any(globs, g => Regex.IsMatch(type, "^" + Regex.Escape(g).Replace("\\*", ".*") + "$"))) return false;
        return true;
    }
}
