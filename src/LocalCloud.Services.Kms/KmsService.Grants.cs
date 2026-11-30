using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Kms;

public sealed partial class KmsService
{
    private static readonly string[] GrantOperations =
    [
        "Decrypt", "Encrypt", "GenerateDataKey", "GenerateDataKeyWithoutPlaintext", "ReEncryptFrom", "ReEncryptTo", "Sign", "Verify", "GetPublicKey", "CreateGrant",
        "RetireGrant", "DescribeKey", "GenerateDataKeyPair", "GenerateDataKeyPairWithoutPlaintext", "GenerateMac", "VerifyMac", "DeriveSharedSecret",
    ];

    private static Dictionary<string, string>? Constraint(JsonObject? constraints, string name)
    {
        if (constraints?.Object(name) is not { } o) return null;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in o)
        {
            if (v is not JsonValue value || !value.TryGetValue<string>(out var text)) throw AwsException.Invalid("Every constraint value must be a string.");
            map[k] = text;
        }
        return map;
    }

    private static bool Same(Dictionary<string, string>? a, Dictionary<string, string>? b) =>
        a is null ? b is null : b is not null && a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && v == p.Value);

    private string Token(GrantEntity g, KeyEntity key) =>
        _engine.Keys.Seal(Encoding.UTF8.GetBytes($"{key.Account}|{key.Region}|{key.Id}|{g.Id}"), "kms:grant-token");

    private JsonObject CreateGrant(AwsContext c)
    {
        var grantee = Required(c, "GranteePrincipal");
        var retiring = c.Json.Text("RetiringPrincipal");
        var operations = (c.Json.Array("Operations") ?? throw AwsException.Invalid("Operations is required.")).Select(n => n?.GetValue<string>() ?? "").Distinct().ToList();
        if (operations.Count == 0) throw AwsException.Invalid("At least one operation is required.");
        if (operations.FirstOrDefault(o => !GrantOperations.Contains(o)) is { } bad) throw AwsException.Invalid($"The operation {bad} cannot be granted.");
        var constraints = c.Json.Object("Constraints");
        var exact = Constraint(constraints, "EncryptionContextEquals");
        var subset = Constraint(constraints, "EncryptionContextSubset");
        var name = c.Json.Text("Name");
        var extra = operations.Select(o => ("kms:GrantOperations", o)).Append(("kms:GranteePrincipal", grantee)).ToList();
        if (retiring is not null) extra.Add(("kms:RetiringPrincipal", retiring));
        var key = Use(c, Required(c, "KeyId"), "CreateGrant", null, extra);
        if (key.State == "PendingDeletion") throw InvalidState($"{key.Arn} is pending deletion.");
        var grant = Store(key.Account, key.Region).Write(s =>
        {
            if (name is not null && s.List<GrantEntity>("grant", key.Id + "/").FirstOrDefault(g => g.Name == name) is { } existing)
            {
                if (existing.Grantee == grantee && existing.Retiring == retiring && existing.Operations.Order().SequenceEqual(operations.Order()) && Same(existing.ContextEquals, exact) && Same(existing.ContextSubset, subset)) return existing;
                throw AwsException.Invalid("A grant with this name already exists with different parameters.");
            }
            var created = new GrantEntity
            {
                Id = RandomNumberGenerator.GetHexString(64, lowercase: true), KeyId = key.Id, Name = name, Grantee = grantee, Retiring = retiring, IssuingAccount = c.Principal.IsRoot ? $"arn:aws:iam::{c.AccountId}:root" : c.Principal.Arn,
                Operations = operations, ContextEquals = exact, ContextSubset = subset, Created = c.Now,
            };
            s.Put("grant", key.Id + "/" + created.Id, created);
            return created;
        });
        return new JsonObject { ["GrantToken"] = Token(grant, key), ["GrantId"] = grant.Id };
    }

    private static JsonObject Render(GrantEntity g, KeyEntity key)
    {
        var json = new JsonObject
        {
            ["KeyId"] = key.Arn, ["GrantId"] = g.Id, ["CreationDate"] = Wire.Epoch(g.Created), ["GranteePrincipal"] = g.Grantee,
            ["IssuingAccount"] = g.IssuingAccount, ["Operations"] = Array(g.Operations),
        };
        if (g.Name is not null) json["Name"] = g.Name;
        if (g.Retiring is not null) json["RetiringPrincipal"] = g.Retiring;
        if (g.ContextEquals is not null || g.ContextSubset is not null)
        {
            var constraints = new JsonObject();
            if (g.ContextEquals is { } e) constraints["EncryptionContextEquals"] = new JsonObject(e.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, p.Value)));
            if (g.ContextSubset is { } s) constraints["EncryptionContextSubset"] = new JsonObject(s.Select(p => KeyValuePair.Create<string, JsonNode?>(p.Key, p.Value)));
            json["Constraints"] = constraints;
        }
        return json;
    }

    private JsonObject ListGrants(AwsContext c)
    {
        var key = Use(c, Required(c, "KeyId"), "ListGrants");
        var id = c.Json.Text("GrantId");
        var grantee = c.Json.Text("GranteePrincipal");
        var grants = Store(key.Account, key.Region).Read(s => s.List<GrantEntity>("grant", key.Id + "/"))
            .Where(g => (id is null || g.Id == id) && (grantee is null || g.Grantee == grantee)).OrderBy(g => g.Id, StringComparer.Ordinal).ToList();
        return Paged(c, "Grants", grants, g => g.Id, g => Render(g, key), 50, 100);
    }

    private JsonObject ListRetirableGrants(AwsContext c)
    {
        var principal = Required(c, "RetiringPrincipal");
        c.Authorize("kms:ListRetirableGrants", "*");
        var store = Store(c.AccountId, c.Region);
        var (grants, keys) = store.Read(s => (s.List<GrantEntity>("grant").Where(g => g.Retiring == principal).OrderBy(g => g.Id, StringComparer.Ordinal).ToList(), s.List<KeyEntity>("key").ToDictionary(k => k.Id)));
        return Paged(c, "Grants", grants, g => g.Id, g => Render(g, keys[g.KeyId]), 50, 100);
    }

    private JsonObject RevokeGrant(AwsContext c)
    {
        var id = Required(c, "GrantId");
        var key = Use(c, Required(c, "KeyId"), "RevokeGrant");
        Store(key.Account, key.Region).Write(s =>
        {
            if (!s.Delete("grant", key.Id + "/" + id)) throw new AwsException("InvalidGrantIdException", "The grant ID is not valid or the grant does not exist.");
        });
        return new JsonObject();
    }

    private JsonObject RetireGrant(AwsContext c)
    {
        KeyRef reference;
        string id;
        if (c.Json.Text("GrantToken") is { } token)
        {
            string[] parts;
            try { parts = Encoding.UTF8.GetString(_engine.Keys.Open(token, "kms:grant-token")).Split('|'); }
            catch (Exception e) when (e is FormatException or CryptographicException) { throw new AwsException("InvalidGrantTokenException", "The grant token is not valid."); }
            reference = new KeyRef(Store(parts[0], parts[1]), parts[0], parts[1], parts[2]);
            id = parts[3];
        }
        else
        {
            reference = Locate(c.AccountId, c.Region, Required(c, "KeyId"));
            id = Required(c, "GrantId");
        }
        var key = Load(reference);
        var grant = reference.Store.Read(s => s.Get<GrantEntity>("grant", key.Id + "/" + id)) ?? throw new AwsException("InvalidGrantIdException", "The grant ID is not valid or the grant does not exist.");
        var caller = c.Principal;
        var retirer = grant.Retiring is { } r && (r == caller.Arn || r == caller.RoleArn || r == $"arn:aws:iam::{caller.AccountId}:root");
        if (!retirer) AuthorizeKey(c, key, "RetireGrant");
        reference.Store.Write(s => s.Delete("grant", key.Id + "/" + id));
        return new JsonObject();
    }
}
