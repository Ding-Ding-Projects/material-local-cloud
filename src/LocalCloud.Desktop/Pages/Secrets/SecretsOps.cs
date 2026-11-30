using System.Globalization;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Secrets;

/// <summary>A secret as DescribeSecret reports it.</summary>
public sealed record SecretInfo(string Name, JsonObject M)
{
    public string Arn => M["ARN"]?.ToString() ?? "";
    public string Description => M["Description"]?.ToString() ?? "";
    public string KeyId => M["KmsKeyId"]?.ToString() ?? "";
    public bool Deleted => M["DeletedDate"] is not null;
    public string State => Deleted ? "PendingDeletion" : "Active";
    public bool RotationEnabled => M["RotationEnabled"]?.ToString() == "true";
    public string RotationFunction => M["RotationLambdaARN"]?.ToString() ?? "";
    public int? RotationDays => int.TryParse((M["RotationRules"] as JsonObject)?["AutomaticallyAfterDays"]?.ToString(), out var d) ? d : null;
    public string RotationSchedule => (M["RotationRules"] as JsonObject)?["ScheduleExpression"]?.ToString() ?? "";
    public DateTimeOffset Created => Stamp("CreatedDate");
    public DateTimeOffset Changed => Stamp("LastChangedDate");
    public DateTimeOffset Accessed => Stamp("LastAccessedDate");
    public DateTimeOffset LastRotated => Stamp("LastRotatedDate");
    public DateTimeOffset NextRotation => Stamp("NextRotationDate");
    public DateTimeOffset DeletionDate => Stamp("DeletedDate");
    public IReadOnlyList<(string Key, string Value)> Tags => (M["Tags"] as JsonArray ?? []).OfType<JsonObject>().Select(t => (t["Key"]?.ToString() ?? "", t["Value"]?.ToString() ?? "")).ToList();

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Stages =>
        (M["VersionIdsToStages"] as JsonObject ?? M["SecretVersionsToStages"] as JsonObject ?? []).ToDictionary(p => p.Key, p => (IReadOnlyList<string>)(p.Value as JsonArray ?? []).Select(s => s?.ToString() ?? "").ToList());

    private DateTimeOffset Stamp(string key) => double.TryParse(M[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000)) : default;
    public override string ToString() => M.ToJsonString();
}

public sealed record VersionInfo(string Id, IReadOnlyList<string> Stages, DateTimeOffset Created, DateTimeOffset Accessed, string KeyId);
public sealed record SecretValue(string Text, bool Binary, string VersionId, IReadOnlyList<string> Stages);

/// <summary>Secret calls against the engine. No drawing in here.</summary>
public sealed class SecretsOps(EngineClient client)
{
    public static readonly string[] Stages = ["AWSCURRENT", "AWSPREVIOUS", "AWSPENDING"];

    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("secretsmanager", "secretsmanager." + action, body, "1.1");

    public async Task<List<SecretInfo>> ListAsync()
    {
        var all = new List<SecretInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["MaxResults"] = 100, ["IncludePlannedDeletion"] = true };
            if (token is not null) request["NextToken"] = token;
            var page = await Call("ListSecrets", request);
            all.AddRange((page["SecretList"] as JsonArray ?? []).OfType<JsonObject>().Select(s => new SecretInfo(s["Name"]?.ToString() ?? "", s)));
            token = page["NextToken"]?.ToString();
        } while (token is not null);
        return all.OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
    }

    public async Task<SecretInfo> DescribeAsync(string id) => new(id, await Call("DescribeSecret", new JsonObject { ["SecretId"] = id }));

    public async Task<string> CreateAsync(string name, string description, string value, string? keyId, IEnumerable<(string Key, string Value)>? tags = null)
    {
        var request = new JsonObject { ["Name"] = name };
        if (description.Length > 0) request["Description"] = description;
        if (value.Length > 0) request["SecretString"] = value;
        if (!string.IsNullOrWhiteSpace(keyId)) request["KmsKeyId"] = keyId;
        var list = (tags ?? []).Where(t => t.Key.Trim().Length > 0).ToList();
        if (list.Count > 0) request["Tags"] = new JsonArray(list.Select(t => (JsonNode?)new JsonObject { ["Key"] = t.Key.Trim(), ["Value"] = t.Value }).ToArray());
        return (await Call("CreateSecret", request))["ARN"]?.ToString() ?? "";
    }

    public async Task<SecretValue> GetValueAsync(string id, string? versionId = null, string? stage = null)
    {
        var request = new JsonObject { ["SecretId"] = id };
        if (versionId is not null) request["VersionId"] = versionId;
        if (stage is not null) request["VersionStage"] = stage;
        var r = await Call("GetSecretValue", request);
        var binary = r["SecretBinary"] is not null;
        return new SecretValue(binary ? r["SecretBinary"]!.ToString() : r["SecretString"]?.ToString() ?? "", binary, r["VersionId"]?.ToString() ?? "",
            (r["VersionStages"] as JsonArray ?? []).Select(s => s?.ToString() ?? "").ToList());
    }

    public async Task<string> PutValueAsync(string id, string value, IReadOnlyList<string>? stages = null)
    {
        var request = new JsonObject { ["SecretId"] = id, ["SecretString"] = value };
        if (stages is { Count: > 0 }) request["VersionStages"] = new JsonArray(stages.Select(s => (JsonNode?)s).ToArray());
        return (await Call("PutSecretValue", request))["VersionId"]?.ToString() ?? "";
    }

    public async Task<List<VersionInfo>> VersionsAsync(string id)
    {
        var all = new List<VersionInfo>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["SecretId"] = id, ["IncludeDeprecated"] = true, ["MaxResults"] = 100 };
            if (token is not null) request["NextToken"] = token;
            var page = await Call("ListSecretVersionIds", request);
            all.AddRange((page["Versions"] as JsonArray ?? []).OfType<JsonObject>().Select(v => new VersionInfo(v["VersionId"]?.ToString() ?? "", (v["VersionStages"] as JsonArray ?? []).Select(s => s?.ToString() ?? "").ToList(),
                Stamp(v["CreatedDate"]), Stamp(v["LastAccessedDate"]), (v["KmsKeyIds"] as JsonArray)?.FirstOrDefault()?.ToString() ?? "")));
            token = page["NextToken"]?.ToString();
        } while (token is not null);
        return all.OrderByDescending(v => v.Created).ToList();
    }

    private static DateTimeOffset Stamp(JsonNode? n) => double.TryParse(n?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000)) : default;

    public Task MoveStageAsync(string id, string stage, string? moveTo, string? removeFrom)
    {
        var request = new JsonObject { ["SecretId"] = id, ["VersionStage"] = stage };
        if (moveTo is not null) request["MoveToVersionId"] = moveTo;
        if (removeFrom is not null) request["RemoveFromVersionId"] = removeFrom;
        return Call("UpdateSecretVersionStage", request);
    }

    public Task UpdateAsync(string id, string? description, string? keyId)
    {
        var request = new JsonObject { ["SecretId"] = id };
        if (description is not null) request["Description"] = description;
        if (!string.IsNullOrWhiteSpace(keyId)) request["KmsKeyId"] = keyId;
        return Call("UpdateSecret", request);
    }

    public async Task<DateTimeOffset> DeleteAsync(string id, int days, bool force)
    {
        var request = new JsonObject { ["SecretId"] = id };
        if (force) request["ForceDeleteWithoutRecovery"] = true; else request["RecoveryWindowInDays"] = days;
        return Stamp((await Call("DeleteSecret", request))["DeletionDate"]);
    }

    public Task RestoreAsync(string id) => Call("RestoreSecret", new JsonObject { ["SecretId"] = id });

    // ---- rotation, policy, tags, passwords ------------------------------------------------------------------

    /// <summary>Sets the rotation function and period. A period of 0 sets the function only. Rotates at once when asked.</summary>
    public Task RotateAsync(string id, string function, int days, bool now)
    {
        var request = new JsonObject { ["SecretId"] = id, ["RotationLambdaARN"] = function, ["RotateImmediately"] = now };
        if (days > 0) request["RotationRules"] = new JsonObject { ["AutomaticallyAfterDays"] = days };
        return Call("RotateSecret", request);
    }

    public Task CancelRotationAsync(string id) => Call("CancelRotateSecret", new JsonObject { ["SecretId"] = id });

    public async Task<string> PolicyAsync(string id) => (await Call("GetResourcePolicy", new JsonObject { ["SecretId"] = id }))["ResourcePolicy"]?.ToString() ?? "";
    public Task SetPolicyAsync(string id, string policy, bool blockPublic) => Call("PutResourcePolicy", new JsonObject { ["SecretId"] = id, ["ResourcePolicy"] = policy, ["BlockPublicPolicy"] = blockPublic });
    public Task DeletePolicyAsync(string id) => Call("DeleteResourcePolicy", new JsonObject { ["SecretId"] = id });

    /// <summary>The server's findings for a policy; an empty list means it passed.</summary>
    public async Task<List<string>> ValidatePolicyAsync(string id, string policy)
    {
        var r = await Call("ValidateResourcePolicy", new JsonObject { ["SecretId"] = id, ["ResourcePolicy"] = policy });
        return (r["ValidationErrors"] as JsonArray ?? []).OfType<JsonObject>().Select(e => (e["CheckName"]?.ToString() ?? "") + ": " + (e["ErrorMessage"]?.ToString() ?? "")).ToList();
    }

    public async Task SetTagsAsync(string id, SecretInfo current, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Tags.Select(t => t.Key).Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0) await Call("UntagResource", new JsonObject { ["SecretId"] = id, ["TagKeys"] = new JsonArray(remove.Select(k => (JsonNode?)k).ToArray()) });
        if (keep.Count > 0) await Call("TagResource", new JsonObject { ["SecretId"] = id, ["Tags"] = new JsonArray(keep.Select(t => (JsonNode?)new JsonObject { ["Key"] = t.Key, ["Value"] = t.Value }).ToArray()) });
    }

    public async Task<string> RandomPasswordAsync(int length, bool punctuation)
    {
        var request = new JsonObject { ["PasswordLength"] = length, ["ExcludePunctuation"] = !punctuation };
        return (await Call("GetRandomPassword", request))["RandomPassword"]?.ToString() ?? "";
    }
}
