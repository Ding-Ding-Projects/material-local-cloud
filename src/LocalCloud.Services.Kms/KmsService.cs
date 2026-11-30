using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Kms;

/// <summary>Key Management Service: keys, aliases, policies, grants, rotation and the cryptographic operations.</summary>
public sealed partial class KmsService : IAwsService, IKeyService, IBackgroundWork
{
    private static readonly string[] ManagedAliases = ["alias/aws/secretsmanager", "alias/aws/ssm", "alias/aws/s3", "alias/aws/lambda", "alias/aws/sqs", "alias/aws/sns", "alias/aws/dynamodb", "alias/aws/ebs", "alias/aws/rds"];

    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonObject>> _operations;
    private readonly SemaphoreSlim _wake = new(0);

    public KmsService(EngineServices engine)
    {
        _engine = engine;
        engine.KeyService = this;
        engine.Clock.Moved += () => { if (_wake.CurrentCount == 0) _wake.Release(); };
        _operations = new(StringComparer.Ordinal)
        {
            ["CreateKey"] = CreateKey,
            ["DescribeKey"] = DescribeKey,
            ["ListKeys"] = ListKeys,
            ["CreateAlias"] = CreateAlias,
            ["UpdateAlias"] = UpdateAlias,
            ["DeleteAlias"] = DeleteAlias,
            ["ListAliases"] = ListAliases,
            ["EnableKey"] = c => SetEnabled(c, true),
            ["DisableKey"] = c => SetEnabled(c, false),
            ["ScheduleKeyDeletion"] = ScheduleDeletion,
            ["CancelKeyDeletion"] = CancelDeletion,
            ["TagResource"] = TagResource,
            ["UntagResource"] = UntagResource,
            ["ListResourceTags"] = ListResourceTags,
            ["GetKeyPolicy"] = GetKeyPolicy,
            ["PutKeyPolicy"] = PutKeyPolicy,
            ["ListKeyPolicies"] = ListKeyPolicies,
            ["Encrypt"] = Encrypt,
            ["Decrypt"] = Decrypt,
            ["ReEncrypt"] = ReEncrypt,
            ["GenerateDataKey"] = c => DataKey(c, true),
            ["GenerateDataKeyWithoutPlaintext"] = c => DataKey(c, false),
            ["GenerateDataKeyPair"] = c => DataKeyPair(c, true),
            ["GenerateDataKeyPairWithoutPlaintext"] = c => DataKeyPair(c, false),
            ["GenerateRandom"] = GenerateRandom,
            ["Sign"] = Sign,
            ["Verify"] = Verify,
            ["GenerateMac"] = GenerateMac,
            ["VerifyMac"] = VerifyMac,
            ["GetPublicKey"] = GetPublicKey,
            ["DeriveSharedSecret"] = DeriveSharedSecret,
            ["CreateGrant"] = CreateGrant,
            ["ListGrants"] = ListGrants,
            ["ListRetirableGrants"] = ListRetirableGrants,
            ["RevokeGrant"] = RevokeGrant,
            ["RetireGrant"] = RetireGrant,
            ["EnableKeyRotation"] = c => SetRotation(c, true),
            ["DisableKeyRotation"] = c => SetRotation(c, false),
            ["GetKeyRotationStatus"] = RotationStatus,
            ["RotateKeyOnDemand"] = RotateOnDemand,
            ["ListKeyRotations"] = ListRotations,
            ["GetParametersForImport"] = ImportParametersFor,
            ["ImportKeyMaterial"] = ImportMaterial,
            ["DeleteImportedKeyMaterial"] = DeleteMaterial,
        };
    }

    public string Name => "kms";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Json];
    public IReadOnlyList<string> Targets { get; } = ["TrentService"];
    public string XmlNamespace => "";
    public IReadOnlyCollection<string> Operations => _operations.Keys;

    public Task HandleAsync(AwsContext c)
    {
        if (!_operations.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("kms", c.Operation);
        return c.WriteJsonAsync(handler(c));
    }

    // ---- errors and small helpers ----

    private static AwsException NotFound(string message) => new("NotFoundException", message);
    private static AwsException InvalidState(string message) => new("KMSInvalidStateException", message);
    private static AwsException Usage(string message) => new("InvalidKeyUsageException", message);
    private static AwsException Unsupported(string message) => new("UnsupportedOperationException", message);

    private ServiceStore Store(string account, string region) => _engine.Stores.Get(account, region, "kms");

    private static JsonArray Array(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

    private static string Required(AwsContext c, string name) => c.Json.Text(name) is { Length: > 0 } v ? v : throw AwsException.Invalid($"{name} is required.");

    private static byte[] Blob(AwsContext c, string name, int min = 1, int max = 6144)
    {
        var text = c.Json.Text(name) ?? throw AwsException.Invalid($"{name} is required.");
        var bytes = Convert.FromBase64String(text);
        if (bytes.Length < min || bytes.Length > max) throw AwsException.Invalid($"{name} must be between {min} and {max} bytes.");
        return bytes;
    }

    private static string B64(byte[] bytes) => Convert.ToBase64String(bytes);

    private static Dictionary<string, string> ContextOf(JsonObject json, string name = "EncryptionContext")
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (json.Object(name) is { } o)
            foreach (var (k, v) in o)
            {
                if (v is not JsonValue value || !value.TryGetValue<string>(out var text)) throw AwsException.Invalid("Every encryption context value must be a string.");
                result[k] = text;
            }
        if (KmsCrypto.Canonical(result).Length > 8192) throw AwsException.Invalid("The encryption context is too large.");
        return result;
    }

    private static (List<T> Page, bool Truncated, string? Next) Page<T>(IReadOnlyList<T> sorted, Func<T, string> keyOf, string? marker, int limit)
    {
        var rest = marker is null ? sorted : sorted.Where(i => string.CompareOrdinal(keyOf(i), marker) > 0).ToList();
        var page = rest.Take(limit).ToList();
        var more = rest.Count > page.Count;
        return (page, more, more ? keyOf(page[^1]) : null);
    }

    private static int Limit(AwsContext c, int fallback, int max)
    {
        if (c.Json.Number("Limit") is not { } limit) return fallback;
        return limit >= 1 && limit <= max ? (int)limit : throw AwsException.Invalid($"Limit must be between 1 and {max}.");
    }

    private static JsonObject Paged<T>(AwsContext c, string element, IReadOnlyList<T> sorted, Func<T, string> keyOf, Func<T, JsonNode> render, int fallback, int max)
    {
        var (page, truncated, next) = Page(sorted, keyOf, c.Json.Text("Marker"), Limit(c, fallback, max));
        var body = new JsonObject { [element] = new JsonArray(page.Select(render).ToArray()), ["Truncated"] = truncated };
        if (next is not null) body["NextMarker"] = next;
        return body;
    }

    // ---- finding and loading keys ----

    private readonly record struct KeyRef(ServiceStore Store, string Account, string Region, string Id)
    {
        public string Arn => $"arn:aws:kms:{Region}:{Account}:key/{Id}";
    }

    private KeyRef Locate(string account, string region, string identifier, bool create = false)
    {
        string? alias = null, keyId = null;
        if (identifier.StartsWith("arn:", StringComparison.Ordinal))
        {
            var parts = identifier.Split(':', 6);
            if (parts.Length != 6 || parts[1] != "aws" || parts[2] != "kms" || parts[3].Length == 0 || parts[4].Length == 0) throw new AwsException("InvalidArnException", $"{identifier} is not a valid ARN.");
            (region, account) = (parts[3], parts[4]);
            if (parts[5].StartsWith("key/", StringComparison.Ordinal)) keyId = parts[5][4..];
            else if (parts[5].StartsWith("alias/", StringComparison.Ordinal)) alias = parts[5];
            else throw new AwsException("InvalidArnException", $"{identifier} is not a valid ARN.");
        }
        else if (identifier.StartsWith("alias/", StringComparison.Ordinal)) alias = identifier;
        else keyId = identifier;

        var store = Store(account, region);
        if (alias is not null)
        {
            var found = store.Read(s => s.Get<AliasEntity>("alias", alias));
            if (found is null && create && ManagedAliases.Contains(alias)) found = EnsureManaged(account, region, alias);
            keyId = found?.KeyId ?? throw NotFound($"Alias arn:aws:kms:{region}:{account}:{alias} is not found.");
        }
        if (!Guid.TryParseExact(keyId, "D", out _)) throw NotFound($"Key '{identifier}' does not exist");
        return new KeyRef(store, account, region, keyId!);
    }

    private static KeyEntity Load(KeyRef r) =>
        r.Store.Read(s => s.Get<KeyEntity>("key", r.Id)) ?? throw NotFound($"Key '{r.Arn}' does not exist");

    private AliasEntity EnsureManaged(string account, string region, string alias) => Store(account, region).Write(s =>
    {
        if (s.Get<AliasEntity>("alias", alias) is { } existing) return existing;
        var service = alias["alias/aws/".Length..];
        var now = _engine.Clock.Now;
        var key = new KeyEntity
        {
            Id = Guid.NewGuid().ToString(), Account = account, Region = region, Manager = "AWS", Created = now,
            Description = $"Default key that protects data for {service} when no other key is defined",
            Policy = ManagedPolicy(account, region, service),
        };
        SetMaterial(key, now);
        s.Put("key", key.Id, key);
        var entity = new AliasEntity { Name = alias, KeyId = key.Id, Created = now, Updated = now };
        s.Put("alias", alias, entity);
        return entity;
    });

    private static string ManagedPolicy(string account, string region, string service)
    {
        var via = service == "ssm" ? "ssm" : service;
        return new JsonObject
        {
            ["Version"] = "2012-10-17",
            ["Id"] = "auto-" + service,
            ["Statement"] = new JsonArray(
                new JsonObject
                {
                    ["Sid"] = "Allow access through the service for all principals in the account that are authorized to use the service",
                    ["Effect"] = "Allow", ["Principal"] = new JsonObject { ["AWS"] = "*" },
                    ["Action"] = Array(["kms:Encrypt", "kms:Decrypt", "kms:ReEncrypt*", "kms:GenerateDataKey*", "kms:CreateGrant", "kms:DescribeKey"]),
                    ["Resource"] = "*",
                    ["Condition"] = new JsonObject
                    {
                        ["StringEquals"] = new JsonObject { ["kms:CallerAccount"] = account, ["kms:ViaService"] = $"{via}.{region}.amazonaws.com" },
                    },
                },
                new JsonObject
                {
                    ["Sid"] = "Allow direct access to key metadata to the account",
                    ["Effect"] = "Allow", ["Principal"] = new JsonObject { ["AWS"] = $"arn:aws:iam::{account}:root" },
                    ["Action"] = Array(["kms:Describe*", "kms:Get*", "kms:List*", "kms:RevokeGrant"]),
                    ["Resource"] = "*",
                }),
        }.ToJsonString();
    }

    /// <summary>Creates the key material a new key needs for its spec.</summary>
    private void SetMaterial(KeyEntity key, DateTimeOffset now)
    {
        if (key.Origin == "EXTERNAL") { key.State = "PendingImport"; return; }
        byte[] material;
        if (KmsSpecs.IsSymmetric(key.Spec)) material = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        else if (KmsSpecs.IsHmac(key.Spec)) material = System.Security.Cryptography.RandomNumberGenerator.GetBytes(KmsSpecs.HmacKeyBytes(key.Spec));
        else
        {
            var (priv, pub) = KmsCrypto.NewAsymmetric(key.Spec);
            material = priv;
            key.PublicKey = B64(pub);
        }
        key.Versions = [new KeyVersion { Version = 1, Sealed = _engine.Keys.Seal(material, Purpose(key.Id, 1)), Created = now }];
        key.CurrentVersion = 1;
    }

    private static string Purpose(string keyId, int version) => $"kms:{keyId}:{version}";

    private byte[] Material(KeyEntity key, int version)
    {
        var v = key.Versions.FirstOrDefault(x => x.Version == version) ?? throw new AwsException("InvalidCiphertextException", "The key version of this ciphertext is not available.");
        return _engine.Keys.Open(v.Sealed, Purpose(key.Id, version));
    }

    private static void CheckUsable(KeyEntity key)
    {
        switch (key.State)
        {
            case "Enabled": return;
            case "Disabled": throw new AwsException("DisabledException", $"{key.Arn} is disabled.");
            case "PendingDeletion": throw InvalidState($"{key.Arn} is pending deletion.");
            case "PendingImport": throw InvalidState($"{key.Arn} is pending import.");
            default: throw InvalidState($"{key.Arn} is unavailable.");
        }
    }

    // ---- authorization ----

    private static bool Covers(Policy.Statement s, string action) => s.Actions.Any(a => Wildcard.Match(a, action, true)) != s.NotAction;

    /// <summary>
    /// Builds the resource policy that decides one request. A statement naming the key's own account root only
    /// delegates to identity policies, so it is removed and reported separately. Grants held by the caller become statements.
    /// </summary>
    private static (Policy Policy, bool Delegates) Effective(KeyEntity key, IReadOnlyList<GrantEntity> grants, Principal caller, string op, IReadOnlyDictionary<string, string> context)
    {
        var action = "kms:" + op;
        var parsed = Policy.Parse("key policy", key.Policy);
        var root = $"arn:aws:iam::{key.Account}:root";
        var delegates = false;
        var statements = new List<Policy.Statement>();
        foreach (var s in parsed.Statements)
        {
            if (s.Allow && !s.NotPrincipal && s.Principals is { } principals && principals.TryGetValue("AWS", out var aws) && aws.Any(v => v == root || v == key.Account))
            {
                if (Covers(s, action)) delegates = true;
                var rest = new Dictionary<string, IReadOnlyList<string>>(principals.Where(p => p.Key != "AWS")) { };
                var others = aws.Where(v => v != root && v != key.Account).ToList();
                if (others.Count > 0) rest["AWS"] = others;
                if (rest.Count > 0) statements.Add(s with { Principals = rest });
                continue;
            }
            statements.Add(s);
        }
        foreach (var g in grants)
        {
            if (!g.Operations.Contains(op) || !(g.Grantee == caller.Arn || g.Grantee == caller.RoleArn || g.Grantee == $"arn:aws:iam::{caller.AccountId}:root")) continue;
            if (g.ContextEquals is { } exact && TakesContext(op) && !(exact.Count == context.Count && exact.All(p => context.TryGetValue(p.Key, out var v) && v == p.Value))) continue;
            if (g.ContextSubset is { } subset && TakesContext(op) && !subset.All(p => context.TryGetValue(p.Key, out var v) && v == p.Value)) continue;
            statements.Add(new Policy.Statement("grant " + g.Id, true, [action], false, ["*"], false, new Dictionary<string, IReadOnlyList<string>> { ["AWS"] = [g.Grantee] }, false, []));
        }
        return (new Policy { Name = "key policy", Statements = statements }, delegates);
    }

    private static bool TakesContext(string op) => op is "Encrypt" or "Decrypt" or "ReEncryptFrom" or "ReEncryptTo" or "GenerateDataKey" or "GenerateDataKeyWithoutPlaintext" or "GenerateDataKeyPair" or "GenerateDataKeyPairWithoutPlaintext";

    private static List<(string Key, string Value)> KmsConditions(Principal caller, IReadOnlyDictionary<string, string> context, string? via, IEnumerable<(string, string)>? extra = null)
    {
        var list = new List<(string, string)> { ("kms:CallerAccount", caller.AccountId) };
        foreach (var (k, v) in context) { list.Add(("kms:EncryptionContext:" + k, v)); list.Add(("kms:EncryptionContextKeys", k)); }
        if (via is not null) list.Add(("kms:ViaService", via));
        if (extra is not null) list.AddRange(extra);
        return list;
    }

    private static IReadOnlyList<GrantEntity> GrantsOf(KeyRef r) => r.Store.Read(s => s.List<GrantEntity>("grant", r.Id + "/"));

    /// <summary>Checks one operation on one key for an API request.</summary>
    private void AuthorizeKey(AwsContext c, KeyEntity key, string op, IReadOnlyDictionary<string, string>? context = null, IEnumerable<(string, string)>? extra = null)
    {
        context ??= new Dictionary<string, string>();
        var (policy, delegates) = Effective(key, GrantsOf(new KeyRef(Store(key.Account, key.Region), key.Account, key.Region, key.Id)), c.Principal, op, context);
        c.Authorize("kms:" + op, key.Arn, policy, key.Account, KmsConditions(c.Principal, context, null, extra), resourcePolicyRequired: !delegates);
    }

    /// <summary>Checks one operation for another service acting on behalf of a caller.</summary>
    private void AuthorizeDirect(Principal caller, KeyEntity key, string op, IReadOnlyDictionary<string, string> context, string region)
    {
        var mode = _engine.Options.IamMode;
        if (mode == IamMode.Off) return;
        var via = context.ContainsKey("SecretARN") ? $"secretsmanager.{region}.amazonaws.com" : context.ContainsKey("PARAMETER_ARN") ? $"ssm.{region}.amazonaws.com" : null;
        var (policy, delegates) = Effective(key, GrantsOf(new KeyRef(Store(key.Account, key.Region), key.Account, key.Region, key.Id)), caller, op, context);
        var values = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Add(string k, string? v) { if (v is null) return; if (!values.TryGetValue(k, out var l)) values[k] = l = []; l.Add(v); }
        Add("aws:CurrentTime", _engine.Clock.Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        Add("aws:RequestedRegion", region);
        Add("aws:PrincipalArn", caller.RoleArn ?? caller.Arn);
        Add("aws:PrincipalAccount", caller.AccountId);
        foreach (var (k, v) in caller.Tags) Add("aws:PrincipalTag/" + k, v);
        foreach (var (k, v) in KmsConditions(caller, context, via)) Add(k, v);
        var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest
        {
            Principal = caller, Action = "kms:" + op, Resource = key.Arn, ResourcePolicy = policy, ResourceAccount = key.Account, ResourcePolicyRequired = !delegates,
            Context = values.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.OrdinalIgnoreCase),
        });
        if (decision.Allowed || mode == IamMode.Log) return;
        throw new AwsException("AccessDeniedException", $"User: {caller.Arn} is not authorized to perform: kms:{op} on resource: {key.Arn}");
    }

    /// <summary>Finds a key, checks the caller and returns it.</summary>
    private KeyEntity Use(AwsContext c, string identifier, string op, IReadOnlyDictionary<string, string>? context = null, IEnumerable<(string, string)>? extra = null, bool createManaged = false)
    {
        var key = Load(Locate(c.AccountId, c.Region, identifier, createManaged));
        AuthorizeKey(c, key, op, context, extra);
        return key;
    }

    private static void DryRun(AwsContext c)
    {
        if (c.Json.Flag("DryRun") == true) throw new AwsException("DryRunOperationException", "The request would have succeeded, but the DryRun option is set.");
    }

    // ---- key service for other services ----

    public byte[] Encrypt(Principal caller, string account, string region, string? keyId, byte[] plaintext, IReadOnlyDictionary<string, string> context, out string keyArn)
    {
        if (string.IsNullOrEmpty(keyId)) throw AwsException.Invalid("A key is required.");
        var key = Load(Locate(account, region, keyId, create: true));
        AuthorizeDirect(caller, key, "Encrypt", context, region);
        CheckUsable(key);
        keyArn = key.Arn;
        return EncryptWith(key, plaintext, context, null);
    }

    public byte[] Decrypt(Principal caller, string account, string region, byte[] ciphertext, IReadOnlyDictionary<string, string> context)
    {
        if (!KmsCrypto.TryHeader(ciphertext, out var id, out var version)) throw new AwsException("InvalidCiphertextException", "The ciphertext is not valid.");
        var key = Load(Locate(account, region, id));
        AuthorizeDirect(caller, key, "Decrypt", context, region);
        CheckUsable(key);
        return KmsCrypto.OpenCiphertext(Material(key, version), ciphertext, context);
    }

    private byte[] EncryptWith(KeyEntity key, byte[] plaintext, IReadOnlyDictionary<string, string> context, string? algorithm)
    {
        if (key.Usage != "ENCRYPT_DECRYPT") throw Usage($"{key.Arn} key usage is {key.Usage}, which does not allow encryption.");
        if (KmsSpecs.IsSymmetric(key.Spec))
        {
            if (algorithm is not (null or "SYMMETRIC_DEFAULT")) throw Usage($"The algorithm {algorithm} does not match the key spec.");
            return KmsCrypto.SealCiphertext(Material(key, key.CurrentVersion), key.Id, key.CurrentVersion, plaintext, context);
        }
        if (context.Count > 0) throw Usage("An encryption context cannot be used with an asymmetric key.");
        if (algorithm is null or "SYMMETRIC_DEFAULT") throw Usage("An asymmetric key needs an RSAES_OAEP encryption algorithm.");
        return KmsCrypto.RsaEncrypt(Convert.FromBase64String(key.PublicKey!), algorithm, plaintext);
    }

    // ---- background work: deletion, rotation, expiry ----

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { Sweep(); }
            catch (Exception e) when (e is not OperationCanceledException) { _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "kms", "sweep-error", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, [])); }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(2), stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Deletes keys whose waiting period ended, rotates due keys and drops expired imported material.</summary>
    public void Sweep()
    {
        foreach (var (account, region) in _engine.Stores.Locations("kms"))
        {
            var store = Store(account, region);
            var now = _engine.Clock.Now;
            bool Due(KeyEntity k) =>
                k.State == "PendingDeletion" && k.DeletionDate <= now
                || k.RotationEnabled && k.State == "Enabled" && k.NextRotation <= now
                || k.ExpirationModel == "KEY_MATERIAL_EXPIRES" && k.ValidTo <= now && k.Versions.Count > 0;
            if (!store.Read(s => s.List<KeyEntity>("key")).Any(Due)) continue;
            store.Write(s =>
            {
                foreach (var key in s.List<KeyEntity>("key").Where(Due))
                {
                    if (key.State == "PendingDeletion")
                    {
                        s.Delete("key", key.Id);
                        foreach (var alias in s.List<AliasEntity>("alias").Where(a => a.KeyId == key.Id)) s.Delete("alias", alias.Name);
                        foreach (var grant in s.List<GrantEntity>("grant", key.Id + "/")) s.Delete("grant", key.Id + "/" + grant.Id);
                        continue;
                    }
                    if (key.ExpirationModel == "KEY_MATERIAL_EXPIRES" && key.ValidTo <= now && key.Versions.Count > 0)
                    {
                        key.Versions = [];
                        key.State = "PendingImport";
                    }
                    else AddVersion(key, now, "AUTOMATIC");
                    s.Put("key", key.Id, key);
                }
            });
        }
    }

    private void AddVersion(KeyEntity key, DateTimeOffset now, string type)
    {
        var next = key.Versions.Count == 0 ? 1 : key.Versions.Max(v => v.Version) + 1;
        key.Versions.Add(new KeyVersion { Version = next, Sealed = _engine.Keys.Seal(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32), Purpose(key.Id, next)), Created = now });
        key.CurrentVersion = next;
        key.Rotations.Add(new RotationRecord { Date = now, Type = type });
        if (key.RotationEnabled) key.NextRotation = now.AddDays(key.RotationPeriod);
    }
}
