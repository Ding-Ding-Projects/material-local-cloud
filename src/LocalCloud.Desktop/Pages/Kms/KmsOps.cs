using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Kms;

/// <summary>A key as DescribeKey reports it.</summary>
public sealed record KeyInfo(string Id, JsonObject M)
{
    public string Description => M["Description"]?.ToString() ?? "";
    public string State => M["KeyState"]?.ToString() ?? "";
    public string Usage => M["KeyUsage"]?.ToString() ?? "";
    public string Spec => M["KeySpec"]?.ToString() ?? M["CustomerMasterKeySpec"]?.ToString() ?? "";
    public string Arn => M["Arn"]?.ToString() ?? "";
    public string Manager => M["KeyManager"]?.ToString() ?? "CUSTOMER";
    public string Origin => M["Origin"]?.ToString() ?? "AWS_KMS";
    public bool Enabled => M["Enabled"]?.ToString() == "true" || State == "Enabled";
    public bool Pending => State == "PendingDeletion";
    public bool Symmetric => Spec is "SYMMETRIC_DEFAULT" or "";
    public DateTimeOffset Created => Stamp("CreationDate");
    public DateTimeOffset DeletionDate => Stamp("DeletionDate");
    public IReadOnlyList<string> SigningAlgorithms => List("SigningAlgorithms");
    public IReadOnlyList<string> EncryptionAlgorithms => List("EncryptionAlgorithms");
    private IReadOnlyList<string> List(string name) => (M[name] as JsonArray ?? []).Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList();
    private DateTimeOffset Stamp(string key) => double.TryParse(M[key]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds((long)s) : default;
    public override string ToString() => M.ToJsonString();
}

public sealed record AliasInfo(string Name, string KeyId, string Arn);
public sealed record GrantInfo(string Id, string Name, string Grantee, string Retiring, IReadOnlyList<string> Operations, DateTimeOffset Created);
public sealed record RotationInfo(bool Enabled, int PeriodDays, DateTimeOffset Next);

/// <summary>Key calls against the engine. No drawing in here.</summary>
public sealed class KmsOps(EngineClient client)
{
    public static readonly string[] SymmetricUses = ["ENCRYPT_DECRYPT"];
    public static readonly string[] AsymmetricSpecs = ["RSA_2048", "RSA_3072", "RSA_4096", "ECC_NIST_P256", "ECC_NIST_P384"];
    public static readonly string[] GrantOperations = ["Encrypt", "Decrypt", "GenerateDataKey", "GenerateDataKeyWithoutPlaintext", "ReEncryptFrom", "ReEncryptTo", "Sign", "Verify", "DescribeKey", "CreateGrant", "RetireGrant"];

    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("kms", "TrentService." + action, body, "1.1");
    private static string B64(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    public async Task<List<KeyInfo>> ListAsync()
    {
        var ids = new List<string>();
        string? marker = null;
        do
        {
            var request = new JsonObject { ["Limit"] = 100 };
            if (marker is not null) request["Marker"] = marker;
            var page = await Call("ListKeys", request);
            ids.AddRange((page["Keys"] as JsonArray ?? []).OfType<JsonObject>().Select(k => k["KeyId"]?.ToString()).OfType<string>());
            marker = page["Truncated"]?.ToString() == "true" ? page["NextMarker"]?.ToString() : null;
        } while (marker is not null);
        var result = new List<KeyInfo>();
        foreach (var id in ids)
        {
            try { result.Add(await DescribeAsync(id)); }
            catch (EngineException e) when (e.Code.Contains("NotFound", StringComparison.Ordinal)) { }
        }
        return result.OrderBy(k => k.Created).ThenBy(k => k.Id, StringComparer.Ordinal).ToList();
    }

    public async Task<KeyInfo> DescribeAsync(string id)
    {
        var m = (await Call("DescribeKey", new JsonObject { ["KeyId"] = id }))["KeyMetadata"] as JsonObject ?? new JsonObject();
        return new KeyInfo(m["KeyId"]?.ToString() ?? id, m);
    }

    /// <summary>Creates a key. <paramref name="spec"/> is SYMMETRIC_DEFAULT or an asymmetric spec, which decides the usage.</summary>
    public async Task<KeyInfo> CreateAsync(string description, string spec, string usage, string? policy, IEnumerable<(string Key, string Value)>? tags = null, string? alias = null)
    {
        var request = new JsonObject { ["Description"] = description, ["KeySpec"] = spec, ["KeyUsage"] = usage };
        if (!string.IsNullOrWhiteSpace(policy)) request["Policy"] = policy;
        var tagList = (tags ?? []).Where(t => t.Key.Trim().Length > 0).ToList();
        if (tagList.Count > 0) request["Tags"] = new JsonArray(tagList.Select(t => (JsonNode?)new JsonObject { ["TagKey"] = t.Key.Trim(), ["TagValue"] = t.Value }).ToArray());
        var m = (await Call("CreateKey", request))["KeyMetadata"] as JsonObject ?? new JsonObject();
        var key = new KeyInfo(m["KeyId"]?.ToString() ?? "", m);
        if (!string.IsNullOrWhiteSpace(alias)) await CreateAliasAsync(alias, key.Id);
        return key;
    }

    public Task EnableAsync(string id) => Call("EnableKey", new JsonObject { ["KeyId"] = id });
    public Task DisableAsync(string id) => Call("DisableKey", new JsonObject { ["KeyId"] = id });
    public Task ScheduleDeletionAsync(string id, int days) => Call("ScheduleKeyDeletion", new JsonObject { ["KeyId"] = id, ["PendingWindowInDays"] = days });
    public Task CancelDeletionAsync(string id) => Call("CancelKeyDeletion", new JsonObject { ["KeyId"] = id });
    public Task UpdateDescriptionAsync(string id, string description) => Call("UpdateKeyDescription", new JsonObject { ["KeyId"] = id, ["Description"] = description });

    // ---- policy, aliases, grants, rotation, tags ------------------------------------------------------------

    public async Task<string> PolicyAsync(string id) => (await Call("GetKeyPolicy", new JsonObject { ["KeyId"] = id, ["PolicyName"] = "default" }))["Policy"]?.ToString() ?? "";
    public Task SetPolicyAsync(string id, string policy) => Call("PutKeyPolicy", new JsonObject { ["KeyId"] = id, ["PolicyName"] = "default", ["Policy"] = policy });

    public static string DefaultPolicy(string account) => new JsonObject
    {
        ["Version"] = "2012-10-17",
        ["Statement"] = new JsonArray(new JsonObject
        {
            ["Sid"] = "Enable account access", ["Effect"] = "Allow", ["Principal"] = new JsonObject { ["AWS"] = $"arn:aws:iam::{account}:root" }, ["Action"] = "kms:*", ["Resource"] = "*",
        }),
    }.ToJsonString();

    public async Task<List<AliasInfo>> AliasesAsync(string? keyId = null)
    {
        var request = new JsonObject { ["Limit"] = 100 };
        if (keyId is not null) request["KeyId"] = keyId;
        var all = new List<AliasInfo>();
        string? marker = null;
        do
        {
            if (marker is not null) request["Marker"] = marker;
            var page = await Call("ListAliases", request);
            all.AddRange((page["Aliases"] as JsonArray ?? []).OfType<JsonObject>().Select(a => new AliasInfo(a["AliasName"]?.ToString() ?? "", a["TargetKeyId"]?.ToString() ?? "", a["AliasArn"]?.ToString() ?? "")));
            marker = page["Truncated"]?.ToString() == "true" ? page["NextMarker"]?.ToString() : null;
        } while (marker is not null);
        return all.OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
    }

    public static string AliasName(string name) => name.StartsWith("alias/", StringComparison.Ordinal) ? name : "alias/" + name;
    public Task CreateAliasAsync(string name, string keyId) => Call("CreateAlias", new JsonObject { ["AliasName"] = AliasName(name), ["TargetKeyId"] = keyId });
    public Task DeleteAliasAsync(string name) => Call("DeleteAlias", new JsonObject { ["AliasName"] = name });
    public Task MoveAliasAsync(string name, string keyId) => Call("UpdateAlias", new JsonObject { ["AliasName"] = name, ["TargetKeyId"] = keyId });

    public async Task<List<GrantInfo>> GrantsAsync(string id)
    {
        var page = await Call("ListGrants", new JsonObject { ["KeyId"] = id, ["Limit"] = 100 });
        return (page["Grants"] as JsonArray ?? []).OfType<JsonObject>().Select(g => new GrantInfo(g["GrantId"]?.ToString() ?? "", g["Name"]?.ToString() ?? "", g["GranteePrincipal"]?.ToString() ?? "", g["RetiringPrincipal"]?.ToString() ?? "",
            (g["Operations"] as JsonArray ?? []).Select(o => o?.ToString() ?? "").ToList(), double.TryParse(g["CreationDate"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds((long)s) : default)).ToList();
    }

    public async Task<string> CreateGrantAsync(string id, string grantee, IReadOnlyList<string> operations, string? name = null, string? retiring = null)
    {
        var request = new JsonObject { ["KeyId"] = id, ["GranteePrincipal"] = grantee, ["Operations"] = new JsonArray(operations.Select(o => (JsonNode?)o).ToArray()) };
        if (!string.IsNullOrWhiteSpace(name)) request["Name"] = name;
        if (!string.IsNullOrWhiteSpace(retiring)) request["RetiringPrincipal"] = retiring;
        return (await Call("CreateGrant", request))["GrantId"]?.ToString() ?? "";
    }

    public Task RevokeGrantAsync(string id, string grantId) => Call("RevokeGrant", new JsonObject { ["KeyId"] = id, ["GrantId"] = grantId });

    public async Task<RotationInfo> RotationAsync(string id)
    {
        var r = await Call("GetKeyRotationStatus", new JsonObject { ["KeyId"] = id });
        return new RotationInfo(r["KeyRotationEnabled"]?.ToString() == "true", int.TryParse(r["RotationPeriodInDays"]?.ToString(), out var d) ? d : 365,
            double.TryParse(r["NextRotationDate"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds((long)s) : default);
    }

    public Task SetRotationAsync(string id, bool enabled, int days) =>
        enabled ? Call("EnableKeyRotation", new JsonObject { ["KeyId"] = id, ["RotationPeriodInDays"] = days }) : Call("DisableKeyRotation", new JsonObject { ["KeyId"] = id });

    public Task RotateNowAsync(string id) => Call("RotateKeyOnDemand", new JsonObject { ["KeyId"] = id });

    public async Task<Dictionary<string, string>> TagsAsync(string id)
    {
        var page = await Call("ListResourceTags", new JsonObject { ["KeyId"] = id, ["Limit"] = 50 });
        return (page["Tags"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(t => t["TagKey"]?.ToString() ?? "", t => t["TagValue"]?.ToString() ?? "", StringComparer.Ordinal);
    }

    public async Task SetTagsAsync(string id, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var current = await TagsAsync(id);
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Keys.Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0) await Call("UntagResource", new JsonObject { ["KeyId"] = id, ["TagKeys"] = new JsonArray(remove.Select(k => (JsonNode?)k).ToArray()) });
        if (keep.Count > 0) await Call("TagResource", new JsonObject { ["KeyId"] = id, ["Tags"] = new JsonArray(keep.Select(t => (JsonNode?)new JsonObject { ["TagKey"] = t.Key, ["TagValue"] = t.Value }).ToArray()) });
    }

    // ---- crypto ---------------------------------------------------------------------------------------------

    private static JsonObject Context(IEnumerable<(string Key, string Value)>? context)
    {
        var o = new JsonObject();
        foreach (var (k, v) in context ?? []) if (k.Trim().Length > 0) o[k.Trim()] = v;
        return o;
    }

    /// <summary>Encrypts text and returns the ciphertext as base64.</summary>
    public async Task<string> EncryptAsync(string id, string text, IEnumerable<(string Key, string Value)>? context = null)
    {
        var request = new JsonObject { ["KeyId"] = id, ["Plaintext"] = B64(text) };
        if (Context(context) is { Count: > 0 } c) request["EncryptionContext"] = c;
        return (await Call("Encrypt", request))["CiphertextBlob"]?.ToString() ?? "";
    }

    public async Task<(string Text, string KeyId)> DecryptAsync(string ciphertextBase64, IEnumerable<(string Key, string Value)>? context = null)
    {
        var request = new JsonObject { ["CiphertextBlob"] = ciphertextBase64.Trim() };
        if (Context(context) is { Count: > 0 } c) request["EncryptionContext"] = c;
        var response = await Call("Decrypt", request);
        return (Encoding.UTF8.GetString(Convert.FromBase64String(response["Plaintext"]?.ToString() ?? "")), response["KeyId"]?.ToString() ?? "");
    }

    public async Task<(string Plaintext, string Ciphertext)> GenerateDataKeyAsync(string id, string spec = "AES_256")
    {
        var r = await Call("GenerateDataKey", new JsonObject { ["KeyId"] = id, ["KeySpec"] = spec });
        return (r["Plaintext"]?.ToString() ?? "", r["CiphertextBlob"]?.ToString() ?? "");
    }

    public async Task<string> SignAsync(string id, string message, string algorithm) =>
        (await Call("Sign", new JsonObject { ["KeyId"] = id, ["Message"] = B64(message), ["MessageType"] = "RAW", ["SigningAlgorithm"] = algorithm }))["Signature"]?.ToString() ?? "";

    /// <summary>True when the signature is valid. A signature that does not match is a normal answer here, not a failure.</summary>
    public async Task<bool> VerifyAsync(string id, string message, string signatureBase64, string algorithm)
    {
        try
        {
            return (await Call("Verify", new JsonObject { ["KeyId"] = id, ["Message"] = B64(message), ["MessageType"] = "RAW", ["Signature"] = signatureBase64.Trim(), ["SigningAlgorithm"] = algorithm }))["SignatureValid"]?.ToString() == "true";
        }
        catch (EngineException e) when (e.Code.Contains("InvalidSignature", StringComparison.Ordinal)) { return false; }
    }
}
