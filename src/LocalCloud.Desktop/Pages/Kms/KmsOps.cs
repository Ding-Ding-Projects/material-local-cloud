using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Kms;

public sealed record KeyInfo(string Id, string Description, string State, string Usage, string Spec, DateTimeOffset Created, string Arn);

/// <summary>Key calls against the engine. No drawing in here.</summary>
public sealed class KmsOps(EngineClient client)
{
    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("kms", "TrentService." + action, body, "1.1");

    private static KeyInfo From(JsonObject m) => new(m["KeyId"]?.ToString() ?? "", m["Description"]?.ToString() ?? "", m["KeyState"]?.ToString() ?? "", m["KeyUsage"]?.ToString() ?? "", m["KeySpec"]?.ToString() ?? "",
        m["CreationDate"] is { } d && double.TryParse(d.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) ? DateTimeOffset.FromUnixTimeSeconds((long)s) : default, m["Arn"]?.ToString() ?? "");

    public async Task<List<KeyInfo>> ListAsync()
    {
        var keys = await Call("ListKeys", new JsonObject());
        var result = new List<KeyInfo>();
        foreach (var id in (keys["Keys"] as JsonArray ?? []).OfType<JsonObject>().Select(k => k["KeyId"]?.ToString()).OfType<string>())
            result.Add(From((await Call("DescribeKey", new JsonObject { ["KeyId"] = id }))["KeyMetadata"] as JsonObject ?? new JsonObject()));
        return result.OrderBy(k => k.Created).ToList();
    }

    public async Task<KeyInfo> CreateAsync(string description) => From((await Call("CreateKey", new JsonObject { ["Description"] = description }))["KeyMetadata"] as JsonObject ?? new JsonObject());
    public Task EnableAsync(string id) => Call("EnableKey", new JsonObject { ["KeyId"] = id });
    public Task DisableAsync(string id) => Call("DisableKey", new JsonObject { ["KeyId"] = id });
    public Task ScheduleDeletionAsync(string id, int days = 7) => Call("ScheduleKeyDeletion", new JsonObject { ["KeyId"] = id, ["PendingWindowInDays"] = days });

    /// <summary>Encrypts text and returns the ciphertext as base64.</summary>
    public async Task<string> EncryptAsync(string id, string text)
    {
        var response = await Call("Encrypt", new JsonObject { ["KeyId"] = id, ["Plaintext"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) });
        return response["CiphertextBlob"]?.ToString() ?? "";
    }

    public async Task<string> DecryptAsync(string ciphertextBase64)
    {
        var response = await Call("Decrypt", new JsonObject { ["CiphertextBlob"] = ciphertextBase64.Trim() });
        return Encoding.UTF8.GetString(Convert.FromBase64String(response["Plaintext"]?.ToString() ?? ""));
    }
}
