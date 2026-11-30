using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Parameters;

/// <summary>A parameter as DescribeParameters reports it.</summary>
public sealed record ParameterInfo(string Name, JsonObject M)
{
    public string Type => M["Type"]?.ToString() ?? "String";
    public string Arn => M["ARN"]?.ToString() ?? "";
    public string KeyId => M["KeyId"]?.ToString() ?? "";
    public string Tier => M["Tier"]?.ToString() ?? "Standard";
    public string DataType => M["DataType"]?.ToString() ?? "text";
    public long Version => long.TryParse(M["Version"]?.ToString(), out var v) ? v : 0;
    public string Description => M["Description"]?.ToString() ?? "";
    public string AllowedPattern => M["AllowedPattern"]?.ToString() ?? "";
    public string ModifiedBy => M["LastModifiedUser"]?.ToString() ?? "";
    public bool Secure => Type == "SecureString";
    public DateTimeOffset Modified => double.TryParse(M["LastModifiedDate"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000)) : default;
    public IReadOnlyList<(string Type, string Text)> Policies => (M["Policies"] as JsonArray ?? []).OfType<JsonObject>().Select(p => (p["PolicyType"]?.ToString() ?? "", p["PolicyText"]?.ToString() ?? "")).ToList();
    public override string ToString() => M.ToJsonString();
}

public sealed record ParameterVersionInfo(long Version, string Value, IReadOnlyList<string> Labels, DateTimeOffset Modified, string User, string Description);
public sealed record PathRow(string Name, string Type, string Value, long Version);

/// <summary>Parameter calls against the engine. No drawing in here.</summary>
public sealed class ParametersOps(EngineClient client)
{
    public static readonly string[] Types = ["String", "StringList", "SecureString"];
    public static readonly string[] Tiers = ["Standard", "Advanced", "Intelligent-Tiering"];

    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("ssm", "AmazonSSM." + action, body, "1.1");

    public async Task<List<ParameterInfo>> ListAsync()
    {
        var all = new List<ParameterInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["MaxResults"] = 50 };
            if (token is not null) request["NextToken"] = token;
            var page = await Call("DescribeParameters", request);
            all.AddRange((page["Parameters"] as JsonArray ?? []).OfType<JsonObject>().Select(p => new ParameterInfo(p["Name"]?.ToString() ?? "", p)));
            token = page["NextToken"]?.ToString();
        } while (token is not null);
        return all.OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
    }

    public async Task<long> PutAsync(string name, string type, string value, string description, string? keyId, string tier, string? pattern, bool overwrite,
        IEnumerable<(string Key, string Value)>? tags = null, string? policies = null)
    {
        var request = new JsonObject { ["Name"] = name, ["Type"] = type, ["Value"] = value, ["Tier"] = tier, ["Overwrite"] = overwrite };
        if (description.Length > 0) request["Description"] = description;
        if (type == "SecureString" && !string.IsNullOrWhiteSpace(keyId)) request["KeyId"] = keyId;
        if (!string.IsNullOrWhiteSpace(pattern)) request["AllowedPattern"] = pattern;
        if (!string.IsNullOrWhiteSpace(policies)) request["Policies"] = policies;
        var list = (tags ?? []).Where(t => t.Key.Trim().Length > 0).ToList();
        if (list.Count > 0) request["Tags"] = new JsonArray(list.Select(t => (JsonNode?)new JsonObject { ["Key"] = t.Key.Trim(), ["Value"] = t.Value }).ToArray());
        return long.TryParse((await Call("PutParameter", request))["Version"]?.ToString(), out var v) ? v : 0;
    }

    public async Task<string> ValueAsync(string name, bool decrypt, string? selector = null)
    {
        var r = await Call("GetParameter", new JsonObject { ["Name"] = selector is null ? name : name + ":" + selector, ["WithDecryption"] = decrypt });
        return (r["Parameter"] as JsonObject)?["Value"]?.ToString() ?? "";
    }

    public async Task<List<ParameterVersionInfo>> HistoryAsync(string name, bool decrypt)
    {
        var all = new List<ParameterVersionInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["Name"] = name, ["WithDecryption"] = decrypt, ["MaxResults"] = 50 };
            if (token is not null) request["NextToken"] = token;
            var page = await Call("GetParameterHistory", request);
            all.AddRange((page["Parameters"] as JsonArray ?? []).OfType<JsonObject>().Select(p => new ParameterVersionInfo(long.TryParse(p["Version"]?.ToString(), out var v) ? v : 0, p["Value"]?.ToString() ?? "",
                (p["Labels"] as JsonArray ?? []).Select(l => l?.ToString() ?? "").ToList(),
                double.TryParse(p["LastModifiedDate"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000)) : default,
                p["LastModifiedUser"]?.ToString() ?? "", p["Description"]?.ToString() ?? "")));
            token = page["NextToken"]?.ToString();
        } while (token is not null);
        return all.OrderByDescending(v => v.Version).ToList();
    }

    /// <summary>Attaches labels to a version. Returns the labels the engine refused.</summary>
    public async Task<List<string>> LabelAsync(string name, long version, IEnumerable<string> labels)
    {
        var r = await Call("LabelParameterVersion", new JsonObject { ["Name"] = name, ["ParameterVersion"] = version, ["Labels"] = new JsonArray(labels.Select(l => (JsonNode?)l).ToArray()) });
        return (r["InvalidLabels"] as JsonArray ?? []).Select(l => l?.ToString() ?? "").ToList();
    }

    public Task UnlabelAsync(string name, long version, IEnumerable<string> labels) =>
        Call("UnlabelParameterVersion", new JsonObject { ["Name"] = name, ["ParameterVersion"] = version, ["Labels"] = new JsonArray(labels.Select(l => (JsonNode?)l).ToArray()) });

    public async Task DeleteAsync(IReadOnlyList<string> names)
    {
        for (var i = 0; i < names.Count; i += 10)
            await Call("DeleteParameters", new JsonObject { ["Names"] = new JsonArray(names.Skip(i).Take(10).Select(n => (JsonNode?)n).ToArray()) });
    }

    public async Task<List<(string Key, string Value)>> TagsAsync(string name)
    {
        var r = await Call("ListTagsForResource", new JsonObject { ["ResourceType"] = "Parameter", ["ResourceId"] = name });
        return (r["TagList"] as JsonArray ?? []).OfType<JsonObject>().Select(t => (t["Key"]?.ToString() ?? "", t["Value"]?.ToString() ?? "")).ToList();
    }

    public async Task SetTagsAsync(string name, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var current = await TagsAsync(name);
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Select(t => t.Key).Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0) await Call("RemoveTagsFromResource", new JsonObject { ["ResourceType"] = "Parameter", ["ResourceId"] = name, ["TagKeys"] = new JsonArray(remove.Select(k => (JsonNode?)k).ToArray()) });
        if (keep.Count > 0) await Call("AddTagsToResource", new JsonObject { ["ResourceType"] = "Parameter", ["ResourceId"] = name, ["Tags"] = new JsonArray(keep.Select(t => (JsonNode?)new JsonObject { ["Key"] = t.Key, ["Value"] = t.Value }).ToArray()) });
    }

    public async Task<List<PathRow>> ByPathAsync(string path, bool recursive, bool decrypt)
    {
        var all = new List<PathRow>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["Path"] = path, ["Recursive"] = recursive, ["WithDecryption"] = decrypt, ["MaxResults"] = 10 };
            if (token is not null) request["NextToken"] = token;
            var page = await Call("GetParametersByPath", request);
            all.AddRange((page["Parameters"] as JsonArray ?? []).OfType<JsonObject>().Select(p => new PathRow(p["Name"]?.ToString() ?? "", p["Type"]?.ToString() ?? "", p["Value"]?.ToString() ?? "", long.TryParse(p["Version"]?.ToString(), out var v) ? v : 0)));
            token = page["NextToken"]?.ToString();
        } while (token is not null);
        return all;
    }

    /// <summary>The Expiration policy text for a timestamp in UTC.</summary>
    public static string ExpirationPolicy(DateTimeOffset at) =>
        new JsonArray(new JsonObject { ["Type"] = "Expiration", ["Version"] = "1.0", ["Attributes"] = new JsonObject { ["Timestamp"] = at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) } }).ToJsonString();
}
