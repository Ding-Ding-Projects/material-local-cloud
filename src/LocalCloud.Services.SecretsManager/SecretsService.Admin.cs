using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.SecretsManager;

public sealed partial class SecretsService
{
    // ---- describe and list ----

    private static JsonObject Describe(SecretEntity s, bool forList)
    {
        var o = new JsonObject { ["ARN"] = s.Arn, ["Name"] = s.Name, ["CreatedDate"] = Wire.Epoch(s.Created), ["LastChangedDate"] = Wire.Epoch(s.Changed) };
        if (s.Description is not null) o["Description"] = s.Description;
        if (s.KmsKeyId is not null) o["KmsKeyId"] = s.KmsKeyId;
        if (s.RotationLambda is not null || s.RotationEnabled)
        {
            o["RotationEnabled"] = s.RotationEnabled;
            if (s.RotationLambda is not null) o["RotationLambdaARN"] = s.RotationLambda;
            var rules = new JsonObject();
            if (s.RotationDays is { } d) rules["AutomaticallyAfterDays"] = d;
            if (s.RotationSchedule is not null) rules["ScheduleExpression"] = s.RotationSchedule;
            if (s.RotationDuration is not null) rules["Duration"] = s.RotationDuration;
            if (rules.Count > 0) o["RotationRules"] = rules;
            if (s.RotationEnabled && s.NextRotation is { } n) o["NextRotationDate"] = Wire.Epoch(n);
        }
        if (s.LastRotated is { } r) o["LastRotatedDate"] = Wire.Epoch(r);
        if (s.LastAccessed is { } a) o["LastAccessedDate"] = Wire.Epoch(a);
        if (s.Deleted is { } del) o["DeletedDate"] = Wire.Epoch(del);
        if (s.Tags.Count > 0) o["Tags"] = new JsonArray(s.Tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => (JsonNode)new JsonObject { ["Key"] = t.Key, ["Value"] = t.Value }).ToArray());
        var staged = new JsonObject();
        foreach (var v in s.Versions.Values.Where(v => v.Stages.Count > 0).OrderBy(v => v.Created)) staged[v.Id] = Strings(v.Stages);
        o[forList ? "SecretVersionsToStages" : "VersionIdsToStages"] = staged;
        return o;
    }

    private JsonObject DescribeSecret(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "DescribeSecret", allowDeleted: true);
        return Describe(found.Secret, false);
    }

    private static bool Matches(SecretEntity s, JsonArray filters)
    {
        foreach (var node in filters)
        {
            var filter = node as JsonObject ?? throw Parameter("Every filter must be an object.");
            var key = filter.Text("Key") ?? throw Parameter("A filter needs a Key.");
            var values = (filter.Array("Values") ?? throw Parameter("A filter needs Values.")).Select(v => v?.GetValue<string>() ?? "").ToList();
            if (values.Count is < 1 or > 10) throw Parameter("A filter needs between 1 and 10 values.");
            if (key is not ("description" or "name" or "tag-key" or "tag-value" or "primary-region" or "owning-service" or "all")) throw Parameter($"The filter key {key} is not valid.");
            var negate = values.Select(v => v.StartsWith('!')).ToList();
            bool Prefix(string text, string v) => text.StartsWith(v, StringComparison.OrdinalIgnoreCase);
            bool One(string value)
            {
                var v = value.TrimStart('!');
                return key switch
                {
                    "description" => s.Description is { } d && Prefix(d, v),
                    "name" => Prefix(s.Name, v),
                    "tag-key" => s.Tags.Keys.Any(k => Prefix(k, v)),
                    "tag-value" => s.Tags.Values.Any(t => Prefix(t, v)),
                    "primary-region" => Prefix(s.Region, v),
                    "owning-service" => false,
                    _ => Prefix(s.Name, v) || s.Description is { } d2 && Prefix(d2, v) || s.Tags.Any(t => Prefix(t.Key, v) || Prefix(t.Value, v)),
                };
            }
            var positives = values.Where(v => !v.StartsWith('!')).ToList();
            var negatives = values.Where(v => v.StartsWith('!')).ToList();
            if (positives.Count > 0 && !positives.Any(One)) return false;
            if (negatives.Any(One)) return false;
        }
        return true;
    }

    private JsonObject ListSecrets(AwsContext c)
    {
        c.Authorize("secretsmanager:ListSecrets", "*");
        var order = c.Json.Text("SortOrder") ?? "asc";
        if (order is not ("asc" or "desc")) throw Parameter("SortOrder must be asc or desc.");
        var includeDeleted = c.Json.Flag("IncludePlannedDeletion") == true;
        var filters = c.Json.Array("Filters") ?? [];
        var all = Store(c.AccountId, c.Region).Read(s => s.List<SecretEntity>("secret"))
            .Where(s => (includeDeleted || s.Deleted is null) && Matches(s, filters))
            .OrderBy(s => s.Name, StringComparer.Ordinal).ToList();
        if (order == "desc") all.Reverse();
        var marker = Marker(c);
        var start = marker is null ? 0 : all.FindIndex(s => s.Name == marker) + 1;
        var page = all.Skip(start).Take(Max(c, 100, 100)).ToList();
        var body = new JsonObject { ["SecretList"] = new JsonArray(page.Select(s => (JsonNode)Describe(s, true)).ToArray()) };
        if (start + page.Count < all.Count) body["NextToken"] = PageToken(page[^1].Name);
        return body;
    }

    // ---- delete and restore ----

    private JsonObject DeleteSecret(AwsContext c)
    {
        var id = Required(c, "SecretId");
        var window = c.Json.Number("RecoveryWindowInDays");
        var force = c.Json.Flag("ForceDeleteWithoutRecovery") == true;
        if (force && window is not null) throw Parameter("You can't use ForceDeleteWithoutRecovery in conjunction with RecoveryWindowInDays.");
        if (window is not null && (window < 7 || window > 30)) throw Parameter("RecoveryWindowInDays must be between 7 and 30.");
        var found = Use(c, id, "DeleteSecret", [("secretsmanager:RecoveryWindowInDays", (window ?? 30).ToString(CultureInfo.InvariantCulture)), ("secretsmanager:ForceDeleteWithoutRecovery", force ? "true" : "false")], allowDeleted: true);
        DateTimeOffset date = c.Now;
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            if (force) { s.Delete("secret", secret.Name); return; }
            if (secret.Deleted is { } already) { date = already; return; }
            date = c.Now.AddDays(window ?? 30);
            secret.Deleted = date;
            secret.RotationEnabled = false;
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name, ["DeletionDate"] = Wire.Epoch(date) };
    }

    private JsonObject RestoreSecret(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "RestoreSecret", allowDeleted: true);
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            if (secret.Deleted is null) return;
            secret.Deleted = null;
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name };
    }

    // ---- tags ----

    private JsonObject TagResource(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "TagResource");
        var added = TagsIn(c.Json, found.Secret.Tags);
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            secret.Tags = added;
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject();
    }

    private JsonObject UntagResource(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "UntagResource");
        var keys = (c.Json.Array("TagKeys") ?? throw Parameter("TagKeys is required.")).Select(k => k?.GetValue<string>() ?? "").ToList();
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            foreach (var k in keys) secret.Tags.Remove(k);
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject();
    }

    // ---- resource policies ----

    private static AwsException Malformed(string message) => new("MalformedPolicyDocumentException", message);

    private static Policy ParsePolicy(string json, string secretArn)
    {
        if (json.Length > 20480) throw Malformed("The resource policy may have 20480 characters at most.");
        Policy policy;
        try { policy = Policy.Parse("secret policy", json); }
        catch (AwsException e) { throw Malformed(e.Message); }
        foreach (var s in policy.Statements)
        {
            if (s.Principals is null) throw Malformed("Policy statement must contain a principal.");
            if (s.Resources.Count == 0 || s.Resources.Any(r => r != "*" && r != secretArn && !Wildcard.MatchArn(r, secretArn))) throw Malformed("Policy statement has a resource that does not match the secret.");
        }
        return policy;
    }

    private static bool IsPublic(Policy policy) => policy.Statements.Any(s =>
        s.Allow && !s.NotPrincipal && s.Conditions.Count == 0 && s.Principals is not null
        && s.Principals.Any(p => p.Key is "*" or "AWS" && p.Value.Any(v => v == "*")));

    private JsonObject PutPolicy(AwsContext c)
    {
        var text = Required(c, "ResourcePolicy");
        var found = Use(c, Required(c, "SecretId"), "PutResourcePolicy");
        var parsed = ParsePolicy(text, found.Secret.Arn);
        if (c.Json.Flag("BlockPublicPolicy") == true && IsPublic(parsed))
            throw new AwsException("PublicPolicyException", "This resource policy contains a wildcard principal with no condition, which is blocked by BlockPublicPolicy.");
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            secret.Policy = text;
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name };
    }

    private JsonObject GetPolicy(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "GetResourcePolicy");
        var body = new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name };
        if (found.Secret.Policy is { } policy) body["ResourcePolicy"] = policy;
        return body;
    }

    private JsonObject DeletePolicy(AwsContext c)
    {
        var found = Use(c, Required(c, "SecretId"), "DeleteResourcePolicy");
        found.Store.Write(s =>
        {
            var secret = s.Get<SecretEntity>("secret", found.Secret.Name) ?? throw NotFound();
            secret.Policy = null;
            s.Put("secret", secret.Name, secret);
        });
        return new JsonObject { ["ARN"] = found.Secret.Arn, ["Name"] = found.Secret.Name };
    }

    private JsonObject ValidatePolicy(AwsContext c)
    {
        var text = Required(c, "ResourcePolicy");
        string arn = "*";
        if (c.Json.Text("SecretId") is { } id) arn = Use(c, id, "ValidateResourcePolicy").Secret.Arn;
        else c.Authorize("secretsmanager:ValidateResourcePolicy", "*");
        var errors = new JsonArray();
        var parsed = ParsePolicy(text, arn);
        if (IsPublic(parsed)) errors.Add(new JsonObject { ["CheckName"] = "PUBLIC_PRINCIPAL", ["ErrorMessage"] = "The policy grants access to every principal with no condition." });
        return new JsonObject { ["PolicyValidationPassed"] = errors.Count == 0, ["ValidationErrors"] = errors };
    }

    // ---- random passwords ----

    private JsonObject RandomPassword(AwsContext c)
    {
        c.Authorize("secretsmanager:GetRandomPassword", "*");
        var length = c.Json.Number("PasswordLength") ?? 32;
        if (length is < 1 or > 4096) throw Parameter("PasswordLength must be between 1 and 4096.");
        var excluded = c.Json.Text("ExcludeCharacters") ?? "";
        if (excluded.Length > 4096) throw Parameter("ExcludeCharacters may have 4096 characters at most.");
        var classes = new List<string>();
        if (c.Json.Flag("ExcludeLowercase") != true) classes.Add("abcdefghijklmnopqrstuvwxyz");
        if (c.Json.Flag("ExcludeUppercase") != true) classes.Add("ABCDEFGHIJKLMNOPQRSTUVWXYZ");
        if (c.Json.Flag("ExcludeNumbers") != true) classes.Add("0123456789");
        if (c.Json.Flag("ExcludePunctuation") != true) classes.Add("!\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~");
        if (c.Json.Flag("IncludeSpace") == true) classes.Add(" ");
        classes = classes.Select(k => new string(k.Where(ch => !excluded.Contains(ch)).ToArray())).Where(k => k.Length > 0).ToList();
        if (classes.Count == 0) throw Invalid("The password can't be generated because every character is excluded.");
        var require = c.Json.Flag("RequireEachIncludedType") != false;
        if (require && length < classes.Count) throw Parameter("PasswordLength is shorter than the number of required character types.");
        var all = string.Concat(classes);
        var chars = new char[length];
        for (var i = 0; i < length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
        if (require)
        {
            // Place one character of every type at distinct random positions.
            var slots = Enumerable.Range(0, (int)length).OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).Take(classes.Count).ToList();
            for (var i = 0; i < classes.Count; i++) chars[slots[i]] = classes[i][RandomNumberGenerator.GetInt32(classes[i].Length)];
        }
        return new JsonObject { ["RandomPassword"] = new string(chars) };
    }
}
