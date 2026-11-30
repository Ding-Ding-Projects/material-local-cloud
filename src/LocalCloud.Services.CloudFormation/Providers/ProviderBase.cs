using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudFormation.Providers;

/// <summary>One property of a resource type. Anything not listed is rejected at validation time.</summary>
public sealed record Prop(bool Required = false, bool Replaces = false);

public sealed class ProviderResult
{
    public required string Physical { get; init; }
    public Dictionary<string, string> Attributes { get; init; } = new();
}

/// <summary>What a resource provider needs to act as the stack's caller.</summary>
public sealed class ProviderContext
{
    public required InProcessCaller Caller { get; init; }
    public required Principal Principal { get; init; }
    public required string Region { get; init; }
    public required string Account { get; init; }
    public required string StackName { get; init; }
    public required string StackId { get; init; }
    public required string Logical { get; init; }
    public required string NameHint { get; init; }
    public required CancellationToken Cancel { get; init; }
    public required JsonObject Properties { get; init; }
    public DateTimeOffset Now { get; init; }

    public Task<JsonObject> Json(string service, string operation, JsonObject? body = null) => Caller.CallJsonAsync(Principal, Region, service, operation, body, Cancel);
    public Task<XElement> Query(string service, string action, IEnumerable<KeyValuePair<string, string>>? parameters = null) => Caller.CallQueryAsync(Principal, Region, service, action, parameters, Cancel);
    public Task<InProcessCaller.RestResponse> Rest(string service, string method, string path, JsonNode? body = null, IEnumerable<KeyValuePair<string, string>>? query = null) =>
        Caller.CallRestAsync(Principal, Region, service, method, path, query, null, body is null ? null : System.Text.Encoding.UTF8.GetBytes(body.ToJsonString(Wire.Options)), Cancel);

    public string? Text(string name) => Properties[name] is { } v ? Evaluator(v) : null;
    public long? Number(string name) => Properties[name] is { } v && long.TryParse(Evaluator(v), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null;
    public bool? Flag(string name) => Properties[name] is { } v ? Evaluator(v).Equals("true", StringComparison.OrdinalIgnoreCase) : null;
    public JsonObject? Object(string name) => Properties[name] as JsonObject;
    public JsonArray? Array(string name) => Properties[name] as JsonArray;
    private static string Evaluator(JsonNode v) => Template.Evaluator.Text(v);
}

/// <summary>One resource type: its property schema and how to create, change, remove and read it through other services.</summary>
public abstract class ResourceProvider
{
    public abstract string Type { get; }
    public abstract IReadOnlyDictionary<string, Prop> Properties { get; }
    public virtual IReadOnlyCollection<string> Attributes => [];
    public virtual IReadOnlyCollection<string> Sensitive => [];

    public abstract Task<ProviderResult> CreateAsync(ProviderContext c);

    /// <summary>Applies changes that do not need a replacement. Properties that replace never reach this method.</summary>
    public abstract Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical);

    public abstract Task DeleteAsync(ProviderContext c, string physical, JsonObject properties);

    /// <summary>Returns the attributes of an existing resource, or null when it does not exist. Used to resume interrupted work.</summary>
    public abstract Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties);

    private static readonly string[] NameProperties =
        ["BucketName", "TableName", "RoleName", "UserName", "GroupName", "InstanceProfileName", "ManagedPolicyName", "QueueName", "TopicName", "FunctionName", "LogGroupName",
         "AliasName", "DashboardName", "AlarmName", "LayerName", "Name"];

    /// <summary>
    /// What an interrupted create may have made: the name the template chose, or the generated one. Used to find earlier work again,
    /// so a resumed create never makes a second copy of something that refuses duplicates.
    /// </summary>
    public virtual string GuessPhysical(ProviderContext c)
    {
        foreach (var name in NameProperties)
            if (Properties.ContainsKey(name) && c.Text(name) is { Length: > 0 } value) return value;
        return c.NameHint;
    }

    /// <summary>The live values of the properties drift detection can compare, or null when the type has none.</summary>
    public virtual Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties) => Task.FromResult<JsonObject?>(null);

    // ---- helpers shared by providers ----

    protected static IReadOnlyDictionary<string, Prop> Schema(params (string Name, bool Required, bool Replaces)[] props) =>
        props.ToDictionary(p => p.Name, p => new Prop(p.Required, p.Replaces), StringComparer.Ordinal);

    protected static (string, bool, bool) P(string name, bool required = false, bool replaces = false) => (name, required, replaces);

    protected static string Document(JsonNode? document) => document is JsonValue v && v.TryGetValue<string>(out var s) ? s : document?.ToJsonString(Wire.Options) ?? "{}";

    protected static bool Missing(AwsException e) =>
        e.Status == 404 || e.Code is "NoSuchEntity" or "NoSuchBucket" or "NonExistentQueue" or "AWS.SimpleQueueService.NonExistentQueue" or "QueueDoesNotExist" or "NotFound" or "NotFoundException"
            or "ResourceNotFoundException" or "ParameterNotFound" or "ResourceNotFoundFault" or "NoSuchKey" or "ParameterNotFoundException";

    protected static async Task<T?> Absent<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        catch (AwsException e) when (Missing(e)) { return default; }
    }

    protected static void Add(List<KeyValuePair<string, string>> list, string name, string? value)
    {
        if (value is not null) list.Add(new(name, value));
    }

    /// <summary>Query lists: Prefix.member.N.</summary>
    protected static void Members(List<KeyValuePair<string, string>> list, string prefix, IEnumerable<string> values)
    {
        var i = 1;
        foreach (var v in values) list.Add(new($"{prefix}.member.{i++}", v));
    }

    /// <summary>Tags as [{Key, Value}] to Query structures Prefix.member.N.Key.</summary>
    protected static void QueryTags(List<KeyValuePair<string, string>> list, string prefix, JsonNode? tags)
    {
        if (tags is not JsonArray array) return;
        var i = 1;
        foreach (var t in array.OfType<JsonObject>())
        {
            list.Add(new($"{prefix}.member.{i}.Key", Template.Evaluator.Text(t["Key"])));
            list.Add(new($"{prefix}.member.{i}.Value", Template.Evaluator.Text(t["Value"])));
            i++;
        }
    }

    protected static JsonArray TagList(JsonNode? tags, string key = "Key", string value = "Value") =>
        new((tags as JsonArray ?? []).OfType<JsonObject>().Select(t => (JsonNode?)new JsonObject { [key] = t["Key"]?.DeepClone(), [value] = t["Value"]?.DeepClone() }).ToArray());

    protected static JsonObject TagMap(JsonNode? tags) =>
        new((tags as JsonArray ?? []).OfType<JsonObject>().Select(t => KeyValuePair.Create(Template.Evaluator.Text(t["Key"]), (JsonNode?)Template.Evaluator.Text(t["Value"]))));

    protected static JsonObject Copy(JsonObject source, params string[] names)
    {
        var result = new JsonObject();
        foreach (var n in names) if (source[n] is { } v) result[n] = v.DeepClone();
        return result;
    }

    protected static bool Same(JsonNode? a, JsonNode? b) => JsonNode.DeepEquals(Normalize(a), Normalize(b));

    /// <summary>Numbers and booleans compare by their text, as CloudFormation treats a property value.</summary>
    public static JsonNode? Normalize(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => new JsonObject(o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Normalize(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Normalize).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) && s.TrimStart().StartsWith('{') && System.Text.RegularExpressions.Regex.IsMatch(s, "^\\s*\\{.*\\}\\s*$", System.Text.RegularExpressions.RegexOptions.Singleline) =>
            TryJson(s) is { } parsed ? Normalize(parsed) : JsonValue.Create(s),
        JsonValue v => JsonValue.Create(Template.Evaluator.Text(v)),
        _ => node.DeepClone(),
    };

    private static JsonNode? TryJson(string s)
    {
        try { return JsonNode.Parse(s); }
        catch (System.Text.Json.JsonException) { return null; }
    }

    protected static string Random(int length = 12) => RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ0123456789", length);

    /// <summary>Elements the new list has and the old list lacks, compared by their normalized text.</summary>
    protected static List<JsonNode?> Added(JsonArray? previous, JsonArray? current) =>
        (current ?? []).Where(n => !(previous ?? []).Any(o => Same(o, n))).Select(n => n?.DeepClone()).ToList();

    protected static List<JsonNode?> Removed(JsonArray? previous, JsonArray? current) => Added(current, previous);
}
