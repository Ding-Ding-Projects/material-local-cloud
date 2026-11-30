using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.SecretsManager;

public sealed partial class SecretsService
{
    // ---- staging labels ----

    /// <summary>Attaches a label to one version. A label sits on one version only, so it leaves the others.</summary>
    private static void Attach(SecretEntity secret, string versionId, string stage)
    {
        var target = secret.Versions[versionId];
        if (target.Stages.Contains(stage)) return;
        var holder = secret.Versions.Values.FirstOrDefault(v => v.Id != versionId && v.Stages.Contains(stage));
        if (target.Stages.Count >= MaxStagesPerVersion) throw new AwsException("LimitExceededException", $"A secret version may have {MaxStagesPerVersion} staging labels at most.");
        holder?.Stages.Remove(stage);
        target.Stages.Add(stage);
        if (stage == Current && holder is not null)
        {
            // The version that lost AWSCURRENT becomes AWSPREVIOUS, and the older AWSPREVIOUS label moves away.
            foreach (var other in secret.Versions.Values.Where(v => v.Stages.Contains(Previous))) other.Stages.Remove(Previous);
            holder.Stages.Add(Previous);
        }
    }

    private static void Trim(SecretEntity secret)
    {
        while (secret.Versions.Count > MaxVersions)
        {
            var oldest = secret.Versions.Values.Where(v => v.Stages.Count == 0).OrderBy(v => v.Created).FirstOrDefault();
            if (oldest is null) return;
            secret.Versions.Remove(oldest.Id);
        }
    }

    /// <summary>Adds a version, or returns the existing one when the same token arrives again with the same value.</summary>
    private SecretVersion AddVersion(AwsContext c, SecretEntity secret, string token, byte[] bytes, bool binary, string[] stages)
    {
        if (secret.Versions.TryGetValue(token, out var existing) && existing.Sealed.Length == 0)
        {
            // A rotation made this version without a value; the rotation function supplies it now.
            var filled = Seal(c, secret, token, bytes, binary, []);
            (existing.Sealed, existing.Binary, existing.KeyId) = (filled.Sealed, binary, filled.KeyId);
            foreach (var stage in stages) Attach(secret, token, stage);
            secret.Changed = c.Now;
            return existing;
        }
        if (existing is not null)
        {
            var same = existing.Binary == binary && Open(c.Principal, secret, existing).AsSpan().SequenceEqual(bytes);
            if (!same) throw new AwsException("ResourceExistsException", "You can't modify an existing secret version. A version with this ClientRequestToken already exists with a different value.");
            return existing;
        }
        var version = Seal(c, secret, token, bytes, binary, []);
        secret.Versions[token] = version;
        foreach (var stage in stages) Attach(secret, token, stage);
        secret.Changed = c.Now;
        Trim(secret);
        return version;
    }

    private static string[] StagesIn(AwsContext c)
    {
        var list = (c.Json.Array("VersionStages") ?? []).Select(n => Label(n?.GetValue<string>() ?? "")).Distinct().ToArray();
        if (c.Json.Array("VersionStages") is { Count: 0 }) throw Parameter("VersionStages must have at least one label.");
        return list.Length == 0 ? [Current] : list;
    }

    // ---- create, put and update ----

    private JsonObject CreateSecret(AwsContext c)
    {
        var name = Required(c, "Name");
        if (!NamePattern.IsMatch(name)) throw Parameter("The secret name may have 1 to 512 characters from letters, digits and /_+=.@-.");
        if (c.Json.Array("AddReplicaRegions") is { Count: > 0 } || c.Json.Flag("ForceOverwriteReplicaSecret") == true) throw AwsException.NotBuilt("secretsmanager", "CreateSecret with replica regions");
        var token = Token(c);
        var (bytes, binary) = ValueOf(c);
        var description = c.Json.Text("Description");
        if (description is { Length: > 2048 }) throw Parameter("Description may have 2048 characters at most.");
        var tags = TagsIn(c.Json);
        c.Authorize("secretsmanager:CreateSecret", c.Arn("secret:" + name), null, c.AccountId, tags.SelectMany(t => new[] { ("aws:RequestTag/" + t.Key, t.Value), ("aws:TagKeys", t.Key) }).Append(("secretsmanager:Name", name)));
        if (tags.Count > 0) c.Authorize("secretsmanager:TagResource", c.Arn("secret:" + name));
        var kmsKey = c.Json.Text("KmsKeyId");

        var store = Store(c.AccountId, c.Region);
        var existing = store.Read(s => s.Get<SecretEntity>("secret", name));
        if (existing is not null)
        {
            if (existing.Deleted is not null) throw Invalid("You can't create this secret because a secret with this name is already scheduled for deletion.");
            // The same token with the same value is a repeat of an earlier call.
            if (bytes is not null && existing.Versions.TryGetValue(token, out var prior) && prior.Binary == binary && Open(c.Principal, existing, prior).AsSpan().SequenceEqual(bytes))
                return Created(existing, prior);
            throw new AwsException("ResourceExistsException", $"The operation failed because the secret {name} already exists.");
        }

        var secret = new SecretEntity
        {
            Name = name, Account = c.AccountId, Region = c.Region, Arn = c.Arn("secret:" + name + "-" + NewSuffix()), Description = description,
            KmsKeyId = kmsKey, Created = c.Now, Changed = c.Now, Tags = tags,
        };
        SecretVersion? version = null;
        if (bytes is not null)
        {
            // Check the key first so a bad key never leaves a half-made secret.
            version = Seal(c, secret, token, bytes, binary, [Current]);
            secret.Versions[token] = version;
        }
        else if (kmsKey is not null) ProbeKey(c, secret);
        store.Write(s =>
        {
            if (s.Get<SecretEntity>("secret", name) is not null) throw new AwsException("ResourceExistsException", $"The operation failed because the secret {name} already exists.");
            s.Put("secret", name, secret);
        });
        return Created(secret, version);
    }

    private void ProbeKey(AwsContext c, SecretEntity secret)
    {
        try { Keys.Encrypt(c.Principal, secret.Account, secret.Region, secret.KmsKeyId, [0], ContextOf(secret, "probe"), out _); }
        catch (AwsException e) { throw KeyFailure(e, "EncryptionFailure"); }
    }

    private static JsonObject Created(SecretEntity secret, SecretVersion? version)
    {
        var body = new JsonObject { ["ARN"] = secret.Arn, ["Name"] = secret.Name };
        if (version is not null) body["VersionId"] = version.Id;
        return body;
    }

    private JsonObject PutSecretValue(AwsContext c)
    {
        var id = Required(c, "SecretId");
        var token = Token(c);
        var (bytes, binary) = ValueOf(c);
        if (bytes is null) throw Parameter("You must provide either SecretString or SecretBinary.");
        var stages = StagesIn(c);
        var found = Use(c, id, "PutSecretValue");
        SecretVersion version = null!;
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            if (secret.Deleted is not null) throw Invalid("You can't perform this operation on the secret because it was marked for deletion.");
            version = AddVersion(c, secret, token, bytes, binary, stages);
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name, ["VersionId"] = version.Id, ["VersionStages"] = Strings(version.Stages) };
    }

    private JsonObject UpdateSecret(AwsContext c)
    {
        var id = Required(c, "SecretId");
        var token = Token(c);
        var (bytes, binary) = ValueOf(c);
        var found = Use(c, id, "UpdateSecret");
        var description = c.Json.Text("Description");
        if (description is { Length: > 2048 }) throw Parameter("Description may have 2048 characters at most.");
        var newKey = c.Json.Text("KmsKeyId");
        SecretVersion? version = null;
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            if (secret.Deleted is not null) throw Invalid("You can't perform this operation on the secret because it was marked for deletion.");
            if (description is not null) secret.Description = description;
            if (newKey is not null && newKey != secret.KmsKeyId)
            {
                // The versions in use are sealed again with the new key; the others stay as they were.
                var open = secret.Versions.Values.Where(x => x.Stages.Count > 0).Select(x => (Version: x, Clear: Open(c.Principal, secret, x))).ToList();
                secret.KmsKeyId = newKey;
                foreach (var (v, clear) in open)
                {
                    var again = Seal(c, secret, v.Id, clear, v.Binary, [.. v.Stages]);
                    v.Sealed = again.Sealed;
                    v.KeyId = again.KeyId;
                }
            }
            if (bytes is not null) version = AddVersion(c, secret, token, bytes, binary, [Current]);
            secret.Changed = c.Now;
            s.Put("secret", secret.Name, secret);
        });
        return Created(found.Secret, version);
    }

    private JsonObject UpdateStage(AwsContext c)
    {
        var id = Required(c, "SecretId");
        var stage = Label(Required(c, "VersionStage"));
        var moveTo = c.Json.Text("MoveToVersionId");
        var removeFrom = c.Json.Text("RemoveFromVersionId");
        var found = Use(c, id, "UpdateSecretVersionStage", [("secretsmanager:VersionStage", stage)]);
        if (moveTo is null && removeFrom is null) throw Parameter("You must specify MoveToVersionId, RemoveFromVersionId or both.");
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            if (secret.Deleted is not null) throw Invalid("You can't perform this operation on the secret because it was marked for deletion.");
            if (removeFrom is not null && (!secret.Versions.TryGetValue(removeFrom, out var from) || !from.Stages.Contains(stage)))
                throw Parameter($"The staging label {stage} is not attached to the version {removeFrom}.");
            if (moveTo is not null && !secret.Versions.ContainsKey(moveTo)) throw Parameter($"The version {moveTo} does not exist.");
            var holder = secret.Versions.Values.FirstOrDefault(v => v.Stages.Contains(stage));
            if (moveTo is not null && holder is not null && holder.Id != moveTo && removeFrom is null)
                throw Parameter($"The staging label {stage} is attached to version {holder.Id}, so you must specify it as RemoveFromVersionId.");
            if (moveTo is not null && removeFrom is not null && removeFrom != moveTo) secret.Versions[removeFrom].Stages.Remove(stage);
            if (moveTo is not null)
            {
                // Attach handles the AWSPREVIOUS bookkeeping when AWSCURRENT moves; the explicit removal above already cleared the holder.
                if (stage == Current && removeFrom is not null && removeFrom != moveTo)
                {
                    foreach (var other in secret.Versions.Values.Where(v => v.Stages.Contains(Previous))) other.Stages.Remove(Previous);
                    secret.Versions[removeFrom].Stages.Add(Previous);
                    secret.Versions[moveTo].Stages.Add(Current);
                }
                else Attach(secret, moveTo, stage);
            }
            else if (removeFrom is not null) secret.Versions[removeFrom].Stages.Remove(stage);
            secret.Changed = c.Now;
            Trim(secret);
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name };
    }

    // ---- reading ----

    private JsonObject ValueBody(Principal caller, SecretEntity secret, SecretVersion version)
    {
        var bytes = Open(caller, secret, version);
        var body = new JsonObject
        {
            ["ARN"] = secret.Arn, ["Name"] = secret.Name, ["VersionId"] = version.Id, ["VersionStages"] = Strings(version.Stages),
            ["CreatedDate"] = Wire.Epoch(version.Created),
        };
        if (version.Binary) body["SecretBinary"] = Convert.ToBase64String(bytes);
        else body["SecretString"] = Encoding.UTF8.GetString(bytes);
        return body;
    }

    private void Touch(AwsContext c, Found found, SecretVersion version)
    {
        var day = new DateTimeOffset(c.Now.UtcDateTime.Date, TimeSpan.Zero);
        found.Store.Write(s =>
        {
            if (s.Get<SecretEntity>("secret", found.Secret.Name) is not { } secret) return;
            secret.LastAccessed = day;
            if (secret.Versions.TryGetValue(version.Id, out var v)) v.LastAccessed = day;
            s.Put("secret", secret.Name, secret);
        });
    }

    private JsonObject GetSecretValue(AwsContext c)
    {
        var id = Required(c, "SecretId");
        var versionId = c.Json.Text("VersionId");
        var stage = c.Json.Text("VersionStage");
        if (versionId is { Length: > 64 } || versionId is { Length: < 32 }) throw Parameter("VersionId must have between 32 and 64 characters.");
        var found = Use(c, id, "GetSecretValue", [("secretsmanager:VersionStage", stage ?? Current), ("secretsmanager:VersionId", versionId ?? "")]);
        var version = Pick(found.Secret, versionId, stage);
        var body = ValueBody(c.Principal, found.Secret, version);
        Touch(c, found, version);
        return body;
    }

    private JsonObject BatchGetSecretValue(AwsContext c)
    {
        var ids = c.Json.Array("SecretIdList");
        var filters = c.Json.Array("Filters");
        if (ids is null == (filters is null)) throw Parameter("You must specify either SecretIdList or Filters, and not both.");
        c.Authorize("secretsmanager:BatchGetSecretValue", "*");
        var values = new JsonArray();
        var errors = new JsonArray();
        string? next = null;
        List<string> targets;
        if (ids is not null)
        {
            if (ids.Count is < 1 or > 20) throw Parameter("SecretIdList must have between 1 and 20 entries.");
            if (c.Json.TryGetPropertyValue("MaxResults", out _)) throw Parameter("MaxResults can't be used with SecretIdList.");
            targets = ids.Select(n => n?.GetValue<string>() ?? "").ToList();
        }
        else
        {
            var all = Store(c.AccountId, c.Region).Read(s => s.List<SecretEntity>("secret")).Where(x => x.Deleted is null && Matches(x, filters!)).OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
            var marker = Marker(c);
            var rest = marker is null ? all : all.Where(x => string.CompareOrdinal(x.Name, marker) > 0).ToList();
            var page = rest.Take(Max(c, 20, 20)).ToList();
            if (rest.Count > page.Count) next = PageToken(page[^1].Name);
            targets = page.Select(x => x.Arn).ToList();
        }
        foreach (var id in targets)
        {
            try
            {
                var found = Use(c, id, "GetSecretValue", [("secretsmanager:VersionStage", Current)]);
                var version = Pick(found.Secret, null, Current);
                values.Add(ValueBody(c.Principal, found.Secret, version));
                Touch(c, found, version);
            }
            catch (AwsException e)
            {
                errors.Add(new JsonObject { ["SecretId"] = id, ["ErrorCode"] = e.Code, ["Message"] = e.Message });
            }
        }
        var body = new JsonObject { ["SecretValues"] = values, ["Errors"] = errors };
        if (next is not null) body["NextToken"] = next;
        return body;
    }

    private JsonObject ListVersions(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "ListSecretVersionIds");
        var includeDeprecated = c.Json.Flag("IncludeDeprecated") == true;
        var marker = Marker(c);
        var all = found.Secret.Versions.Values.Where(v => includeDeprecated || v.Stages.Count > 0).OrderBy(v => v.Created).ThenBy(v => v.Id, StringComparer.Ordinal).ToList();
        var start = marker is null ? 0 : all.FindIndex(v => v.Id == marker) + 1;
        var page = all.Skip(start).Take(Max(c, 100, 100)).ToList();
        var body = new JsonObject
        {
            ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name,
            ["Versions"] = new JsonArray(page.Select(v =>
            {
                var o = new JsonObject { ["VersionId"] = v.Id, ["VersionStages"] = Strings(v.Stages), ["CreatedDate"] = Wire.Epoch(v.Created), ["KmsKeyIds"] = Strings([v.KeyId]) };
                if (v.LastAccessed is { } a) o["LastAccessedDate"] = Wire.Epoch(a);
                return (JsonNode)o;
            }).ToArray()),
        };
        if (start + page.Count < all.Count) body["NextToken"] = PageToken(page[^1].Id);
        return body;
    }
}
