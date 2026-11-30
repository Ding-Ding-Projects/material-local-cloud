using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Kms;

public sealed partial class KmsService
{
    private static readonly Regex AliasPattern = new(@"^alias/[a-zA-Z0-9/_-]{1,250}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static AwsException Malformed(string message) => new("MalformedPolicyDocumentException", message);

    private static JsonObject Metadata(KeyEntity k)
    {
        var json = new JsonObject
        {
            ["AWSAccountId"] = k.Account, ["KeyId"] = k.Id, ["Arn"] = k.Arn, ["CreationDate"] = Wire.Epoch(k.Created), ["Enabled"] = k.State == "Enabled",
            ["Description"] = k.Description, ["KeyUsage"] = k.Usage, ["KeyState"] = k.State, ["Origin"] = k.Origin, ["KeyManager"] = k.Manager,
            ["CustomerMasterKeySpec"] = k.Spec, ["KeySpec"] = k.Spec, ["MultiRegion"] = false,
        };
        if (KmsSpecs.Encryption(k.Spec, k.Usage) is { Length: > 0 } enc) json["EncryptionAlgorithms"] = Array(enc);
        if (KmsSpecs.Signing(k.Spec, k.Usage) is { Length: > 0 } sig) json["SigningAlgorithms"] = Array(sig);
        if (KmsSpecs.Mac(k.Spec) is { Length: > 0 } mac) json["MacAlgorithms"] = Array(mac);
        if (KmsSpecs.Agreement(k.Spec, k.Usage) is { Length: > 0 } agree) json["KeyAgreementAlgorithms"] = Array(agree);
        if (k.DeletionDate is { } date) { json["DeletionDate"] = Wire.Epoch(date); json["PendingDeletionWindowInDays"] = k.PendingWindow; }
        if (k.Origin == "EXTERNAL")
        {
            if (k.ExpirationModel is not null) json["ExpirationModel"] = k.ExpirationModel;
            if (k.ValidTo is { } valid) json["ValidTo"] = Wire.Epoch(valid);
        }
        return json;
    }

    /// <summary>Parses a key policy. Statements need a principal, and the resource of a key policy is always the key itself.</summary>
    private static Policy ParseKeyPolicy(string json)
    {
        if (json.Length > 32768) throw Malformed("The policy is too large.");
        Policy policy;
        try { policy = Policy.Parse("key policy", json); }
        catch (AwsException e) { throw Malformed(e.Message); }
        foreach (var s in policy.Statements)
        {
            if (s.Principals is null) throw Malformed("Policy statement is missing a Principal.");
            if (s.Resources.Count == 0 || s.Resources.Any(r => r != "*")) throw Malformed("Policy contains a statement with one or more invalid resources.");
        }
        return policy;
    }

    /// <summary>A policy must let the caller change the policy again, or the key could never be managed.</summary>
    private static void CheckLockout(Policy policy, Principal caller, string account)
    {
        var root = $"arn:aws:iam::{account}:root";
        var safe = policy.Statements.Any(s => s.Allow && !s.NotPrincipal && Covers(s, "kms:PutKeyPolicy") && s.Principals!.Any(p =>
            p.Key is "*" or "AWS" && p.Value.Any(v => v == "*" || v == root || v == account || v == caller.Arn || v == caller.RoleArn)));
        if (!safe) throw Malformed("The new key policy will not allow you to update the key policy in the future.");
    }

    private static string DefaultPolicy(string account) => new JsonObject
    {
        ["Version"] = "2012-10-17", ["Id"] = "key-default-1",
        ["Statement"] = new JsonArray(new JsonObject
        {
            ["Sid"] = "Enable IAM User Permissions", ["Effect"] = "Allow", ["Principal"] = new JsonObject { ["AWS"] = $"arn:aws:iam::{account}:root" },
            ["Action"] = "kms:*", ["Resource"] = "*",
        }),
    }.ToJsonString();

    private static Dictionary<string, string> TagsIn(JsonObject json, Dictionary<string, string>? existing = null)
    {
        var tags = existing is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(existing, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in json.Array("Tags") ?? [])
        {
            var tag = node as JsonObject ?? throw AwsException.Invalid("Every tag must be an object.");
            var key = tag.Required("TagKey");
            var value = tag.Text("TagValue") ?? "";
            if (key.Length > 128 || value.Length > 256) throw new AwsException("TagException", "A tag key may have 128 and a value 256 characters at most.");
            if (key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw new AwsException("TagException", "Tag keys that start with aws: are reserved.");
            if (!seen.Add(key)) throw new AwsException("TagException", "A tag key appears twice in the request.");
            tags[key] = value;
        }
        if (tags.Count > 50) throw new AwsException("TagException", "A key may have 50 tags at most.");
        return tags;
    }

    private JsonObject CreateKey(AwsContext c)
    {
        var j = c.Json;
        c.Authorize("kms:CreateKey", "*");
        var spec = j.Text("KeySpec") ?? j.Text("CustomerMasterKeySpec") ?? "SYMMETRIC_DEFAULT";
        if (j.Text("KeySpec") is { } a && j.Text("CustomerMasterKeySpec") is { } b && a != b) throw AwsException.Invalid("KeySpec and CustomerMasterKeySpec must agree.");
        var usage = j.Text("KeyUsage") ?? "ENCRYPT_DECRYPT";
        var origin = j.Text("Origin") ?? "AWS_KMS";
        if (j.Flag("MultiRegion") == true) throw AwsException.NotBuilt("kms", "CreateKey with MultiRegion");
        if (j.Text("CustomKeyStoreId") is not null || j.Text("XksKeyId") is not null) throw AwsException.NotBuilt("kms", "CreateKey with a custom key store");
        if (origin is "AWS_CLOUDHSM" or "EXTERNAL_KEY_STORE") throw AwsException.NotBuilt("kms", "CreateKey with origin " + origin);
        if (origin is not ("AWS_KMS" or "EXTERNAL")) throw AwsException.Invalid($"Origin {origin} is not valid.");
        if (spec.StartsWith("SM2", StringComparison.Ordinal) || spec.StartsWith("ML_DSA", StringComparison.Ordinal)) throw AwsException.NotBuilt("kms", "CreateKey with key spec " + spec);
        if (!KmsSpecs.IsKnown(spec)) throw AwsException.Invalid($"KeySpec {spec} is not valid.");
        if (!KmsSpecs.Usages.Contains(usage)) throw AwsException.Invalid($"KeyUsage {usage} is not valid.");
        if (!KmsSpecs.UsageAllowed(spec, usage)) throw Unsupported($"KeyUsage {usage} is not supported for key spec {spec}.");
        if (origin == "EXTERNAL" && !KmsSpecs.IsSymmetric(spec)) throw Unsupported("Imported key material is supported for symmetric keys only.");
        var description = j.Text("Description") ?? "";
        if (description.Length > 8192) throw AwsException.Invalid("Description may have 8192 characters at most.");
        var tags = TagsIn(j);
        if (tags.Count > 0) c.Authorize("kms:TagResource", "*");

        var policy = DefaultPolicy(c.AccountId);
        if (j.Text("Policy") is { } supplied)
        {
            var parsed = ParseKeyPolicy(supplied);
            if (j.Flag("BypassPolicyLockoutSafetyCheck") != true) CheckLockout(parsed, c.Principal, c.AccountId);
            policy = supplied;
        }
        var key = new KeyEntity
        {
            Id = Guid.NewGuid().ToString(), Account = c.AccountId, Region = c.Region, Spec = spec, Usage = usage, Origin = origin, Description = description,
            Policy = policy, Created = c.Now, Tags = tags,
        };
        SetMaterial(key, c.Now);
        Store(c.AccountId, c.Region).Write(s => s.Put("key", key.Id, key));
        return new JsonObject { ["KeyMetadata"] = Metadata(key) };
    }

    private JsonObject DescribeKey(AwsContext c)
    {
        var key = Use(c, Required(c, "KeyId"), "DescribeKey", createManaged: true);
        return new JsonObject { ["KeyMetadata"] = Metadata(key) };
    }

    private JsonObject ListKeys(AwsContext c)
    {
        c.Authorize("kms:ListKeys", "*");
        var keys = Store(c.AccountId, c.Region).Read(s => s.List<KeyEntity>("key")).OrderBy(k => k.Id, StringComparer.Ordinal).ToList();
        return Paged(c, "Keys", keys, k => k.Id, k => new JsonObject { ["KeyId"] = k.Id, ["KeyArn"] = k.Arn }, 100, 1000);
    }

    // ---- aliases ----

    private string AliasArn(AwsContext c, string name) => $"arn:aws:kms:{c.Region}:{c.AccountId}:{name}";

    private static void CheckAlias(string name)
    {
        if (!AliasPattern.IsMatch(name) || name.StartsWith("alias/aws/", StringComparison.OrdinalIgnoreCase))
            throw new AwsException("InvalidAliasNameException", "The alias name is not valid. It must start with alias/, use letters, digits, / _ -, and not start with alias/aws/.");
    }

    private KeyEntity LocalKey(AwsContext c, string identifier)
    {
        if (identifier.StartsWith("alias/", StringComparison.Ordinal) || identifier.Contains(":alias/", StringComparison.Ordinal)) throw AwsException.Invalid("TargetKeyId must be a key, not an alias.");
        var key = Load(Locate(c.AccountId, c.Region, identifier));
        if (key.Account != c.AccountId || key.Region != c.Region) throw AwsException.Invalid("The key must be in the same account and Region as the alias.");
        return key;
    }

    private JsonObject CreateAlias(AwsContext c)
    {
        var name = Required(c, "AliasName");
        CheckAlias(name);
        c.Authorize("kms:CreateAlias", AliasArn(c, name));
        var key = LocalKey(c, Required(c, "TargetKeyId"));
        if (key.Manager == "AWS") throw Unsupported("An alias cannot point to an AWS managed key.");
        AuthorizeKey(c, key, "CreateAlias");
        Store(c.AccountId, c.Region).Write(s =>
        {
            if (s.Get<AliasEntity>("alias", name) is not null) throw new AwsException("AlreadyExistsException", $"An alias with the name {AliasArn(c, name)} already exists");
            var current = s.Get<KeyEntity>("key", key.Id) ?? throw NotFound($"Key '{key.Arn}' does not exist");
            if (current.State == "PendingDeletion") throw InvalidState($"{key.Arn} is pending deletion.");
            s.Put("alias", name, new AliasEntity { Name = name, KeyId = key.Id, Created = c.Now, Updated = c.Now });
        });
        return new JsonObject();
    }

    private JsonObject UpdateAlias(AwsContext c)
    {
        var name = Required(c, "AliasName");
        CheckAlias(name);
        c.Authorize("kms:UpdateAlias", AliasArn(c, name));
        var target = LocalKey(c, Required(c, "TargetKeyId"));
        AuthorizeKey(c, target, "UpdateAlias");
        Store(c.AccountId, c.Region).Write(s =>
        {
            var alias = s.Get<AliasEntity>("alias", name) ?? throw NotFound($"Alias {AliasArn(c, name)} is not found.");
            var old = s.Get<KeyEntity>("key", alias.KeyId);
            if (old is not null)
            {
                AuthorizeKey(c, old, "UpdateAlias");
                if (old.Usage != target.Usage || KmsSpecs.IsSymmetric(old.Spec) != KmsSpecs.IsSymmetric(target.Spec)) throw AwsException.Invalid("An alias can move only between keys of the same type and usage.");
            }
            if (target.State == "PendingDeletion") throw InvalidState($"{target.Arn} is pending deletion.");
            alias.KeyId = target.Id;
            alias.Updated = c.Now;
            s.Put("alias", name, alias);
        });
        return new JsonObject();
    }

    private JsonObject DeleteAlias(AwsContext c)
    {
        var name = Required(c, "AliasName");
        if (!AliasPattern.IsMatch(name)) throw new AwsException("InvalidAliasNameException", "The alias name is not valid.");
        c.Authorize("kms:DeleteAlias", AliasArn(c, name));
        var store = Store(c.AccountId, c.Region);
        var alias = store.Read(s => s.Get<AliasEntity>("alias", name)) ?? throw NotFound($"Alias {AliasArn(c, name)} is not found.");
        if (name.StartsWith("alias/aws/", StringComparison.Ordinal)) throw new AwsException("InvalidAliasNameException", "An AWS managed alias cannot be deleted.");
        if (store.Read(s => s.Get<KeyEntity>("key", alias.KeyId)) is { } key) AuthorizeKey(c, key, "DeleteAlias");
        store.Write(s => s.Delete("alias", name));
        return new JsonObject();
    }

    private JsonObject ListAliases(AwsContext c)
    {
        c.Authorize("kms:ListAliases", "*");
        string? only = null;
        if (c.Json.Text("KeyId") is { } id) only = Load(Locate(c.AccountId, c.Region, id)).Id;
        var aliases = Store(c.AccountId, c.Region).Read(s => s.List<AliasEntity>("alias")).Where(a => only is null || a.KeyId == only).OrderBy(a => a.Name, StringComparer.Ordinal).ToList();
        return Paged(c, "Aliases", aliases, a => a.Name, a => new JsonObject
        {
            ["AliasName"] = a.Name, ["AliasArn"] = AliasArn(c, a.Name), ["TargetKeyId"] = a.KeyId, ["CreationDate"] = Wire.Epoch(a.Created), ["LastUpdatedDate"] = Wire.Epoch(a.Updated),
        }, 100, 100);
    }

    // ---- state ----

    private JsonObject Change(AwsContext c, string op, Func<ServiceStore.Session, KeyEntity, JsonObject?> work)
    {
        var key = Use(c, Required(c, "KeyId"), op);
        JsonObject? result = null;
        Store(key.Account, key.Region).Write(s =>
        {
            var current = s.Get<KeyEntity>("key", key.Id) ?? throw NotFound($"Key '{key.Arn}' does not exist");
            result = work(s, current);
            s.Put("key", current.Id, current);
        });
        return result ?? new JsonObject();
    }

    private JsonObject SetEnabled(AwsContext c, bool enable) => Change(c, enable ? "EnableKey" : "DisableKey", (_, key) =>
    {
        if (key.State is "PendingDeletion" or "PendingImport") throw InvalidState($"{key.Arn} is {(key.State == "PendingDeletion" ? "pending deletion" : "pending import")}.");
        key.State = enable ? "Enabled" : "Disabled";
        return null;
    });

    private JsonObject ScheduleDeletion(AwsContext c) => Change(c, "ScheduleKeyDeletion", (_, key) =>
    {
        var days = c.Json.Number("PendingWindowInDays") ?? 30;
        if (days is < 7 or > 30) throw AwsException.Invalid("PendingWindowInDays must be between 7 and 30.");
        if (key.Manager == "AWS") throw Unsupported("An AWS managed key cannot be deleted.");
        if (key.State == "PendingDeletion") throw InvalidState($"{key.Arn} is pending deletion.");
        key.State = "PendingDeletion";
        key.PendingWindow = (int)days;
        key.DeletionDate = c.Now.AddDays(days);
        return new JsonObject { ["KeyId"] = key.Arn, ["DeletionDate"] = Wire.Epoch(key.DeletionDate.Value), ["KeyState"] = key.State, ["PendingWindowInDays"] = key.PendingWindow };
    });

    private JsonObject CancelDeletion(AwsContext c) => Change(c, "CancelKeyDeletion", (_, key) =>
    {
        if (key.State != "PendingDeletion") throw InvalidState($"{key.Arn} is not pending deletion.");
        key.State = key.Origin == "EXTERNAL" && key.Versions.Count == 0 ? "PendingImport" : "Disabled";
        key.DeletionDate = null;
        key.PendingWindow = 0;
        return new JsonObject { ["KeyId"] = key.Arn };
    });

    // ---- tags ----

    private JsonObject TagResource(AwsContext c) => Change(c, "TagResource", (_, key) =>
    {
        key.Tags = TagsIn(c.Json, key.Tags);
        return null;
    });

    private JsonObject UntagResource(AwsContext c) => Change(c, "UntagResource", (_, key) =>
    {
        foreach (var name in c.Json.Array("TagKeys") ?? []) if (name?.GetValue<string>() is { } k) key.Tags.Remove(k);
        return null;
    });

    private JsonObject ListResourceTags(AwsContext c)
    {
        var key = Use(c, Required(c, "KeyId"), "ListResourceTags");
        return Paged(c, "Tags", key.Tags.OrderBy(t => t.Key, StringComparer.Ordinal).ToList(), t => t.Key,
            t => new JsonObject { ["TagKey"] = t.Key, ["TagValue"] = t.Value }, 50, 50);
    }

    // ---- key policies ----

    private static void CheckPolicyName(AwsContext c)
    {
        if ((c.Json.Text("PolicyName") ?? "default") != "default") throw AwsException.Invalid("The only policy name is default.");
    }

    private JsonObject GetKeyPolicy(AwsContext c)
    {
        CheckPolicyName(c);
        var key = Use(c, Required(c, "KeyId"), "GetKeyPolicy");
        return new JsonObject { ["Policy"] = key.Policy, ["PolicyName"] = "default" };
    }

    private JsonObject PutKeyPolicy(AwsContext c)
    {
        CheckPolicyName(c);
        var text = Required(c, "Policy");
        var key = Use(c, Required(c, "KeyId"), "PutKeyPolicy");
        var parsed = ParseKeyPolicy(text);
        if (c.Json.Flag("BypassPolicyLockoutSafetyCheck") != true) CheckLockout(parsed, c.Principal, key.Account);
        return Change(c, "PutKeyPolicy", (_, k) =>
        {
            k.Policy = text;
            return null;
        });
    }

    private JsonObject ListKeyPolicies(AwsContext c)
    {
        Use(c, Required(c, "KeyId"), "ListKeyPolicies");
        return new JsonObject { ["PolicyNames"] = Array(["default"]), ["Truncated"] = false };
    }
}
