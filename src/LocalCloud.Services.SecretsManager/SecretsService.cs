using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.SecretsManager;

/// <summary>Secrets Manager: secrets and their versions, staging labels, rotation, policies and tags.</summary>
public sealed partial class SecretsService : IAwsService, IBackgroundWork
{
    public const string Current = "AWSCURRENT";
    public const string Previous = "AWSPREVIOUS";
    public const string Pending = "AWSPENDING";
    private const int MaxValue = 65536;
    private const int MaxVersions = 100;
    private const int MaxStagesPerVersion = 20;

    private static readonly Regex NamePattern = new("^[A-Za-z0-9/_+=.@-]{1,512}$", RegexOptions.Compiled | RegexOptions.NonBacktracking);
    private static readonly Regex SuffixPattern = new("-[A-Za-z0-9]{6}$", RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonObject>> _operations;
    private readonly SemaphoreSlim _wake = new(0);

    public SecretsService(EngineServices engine)
    {
        _engine = engine;
        engine.Clock.Moved += () => { if (_wake.CurrentCount == 0) _wake.Release(); };
        engine.Share<Func<AwsContext, string, (string Name, string Arn, string VersionId, string Value, DateTimeOffset Created)>>(Read);
        _operations = new(StringComparer.Ordinal)
        {
            ["CreateSecret"] = CreateSecret,
            ["DescribeSecret"] = DescribeSecret,
            ["ListSecrets"] = ListSecrets,
            ["GetSecretValue"] = GetSecretValue,
            ["BatchGetSecretValue"] = BatchGetSecretValue,
            ["PutSecretValue"] = PutSecretValue,
            ["UpdateSecret"] = UpdateSecret,
            ["UpdateSecretVersionStage"] = UpdateStage,
            ["ListSecretVersionIds"] = ListVersions,
            ["DeleteSecret"] = DeleteSecret,
            ["RestoreSecret"] = RestoreSecret,
            ["TagResource"] = TagResource,
            ["UntagResource"] = UntagResource,
            ["PutResourcePolicy"] = PutPolicy,
            ["GetResourcePolicy"] = GetPolicy,
            ["DeleteResourcePolicy"] = DeletePolicy,
            ["ValidateResourcePolicy"] = ValidatePolicy,
            ["GetRandomPassword"] = RandomPassword,
            ["RotateSecret"] = RotateSecret,
            ["CancelRotateSecret"] = CancelRotation,
        };
    }

    public string Name => "secretsmanager";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Json];
    public IReadOnlyList<string> Targets { get; } = ["secretsmanager"];
    public string XmlNamespace => "";
    public IReadOnlyCollection<string> Operations => _operations.Keys;

    public Task HandleAsync(AwsContext c)
    {
        if (!_operations.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("secretsmanager", c.Operation);
        return c.WriteJsonAsync(handler(c));
    }

    // ---- errors and helpers ----

    private static AwsException NotFound() => new("ResourceNotFoundException", "Secrets Manager can't find the specified secret.");
    private static AwsException Invalid(string message) => new("InvalidRequestException", message);
    private static AwsException Parameter(string message) => new("InvalidParameterException", message);

    private ServiceStore Store(string account, string region) => _engine.Stores.Get(account, region, Name);

    private static string Required(AwsContext c, string name) => c.Json.Text(name) is { Length: > 0 } v ? v : throw new AwsException("ValidationException", $"{name} is required.");

    private static string NewSuffix()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var chars = new char[6];
        for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }

    private static string Token(AwsContext c)
    {
        var token = c.Json.Text("ClientRequestToken");
        if (token is null) return Guid.NewGuid().ToString();
        if (token.Length is < 32 or > 64) throw Parameter("ClientRequestToken must have between 32 and 64 characters.");
        return token;
    }

    private static string Label(string label)
    {
        if (label.Length is < 1 or > 256) throw Parameter("A staging label must have between 1 and 256 characters.");
        return label;
    }

    /// <summary>The value of a request: text or binary, exactly one of them, or neither.</summary>
    private static (byte[]? Bytes, bool Binary) ValueOf(AwsContext c)
    {
        var text = c.Json.Text("SecretString");
        var binary = c.Json.Text("SecretBinary");
        if (text is not null && binary is not null) throw Parameter("You can't specify both SecretString and SecretBinary.");
        if (text is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length == 0) throw Parameter("SecretString must not be empty.");
            if (bytes.Length > MaxValue) throw Parameter($"The secret value may have {MaxValue} bytes at most.");
            return (bytes, false);
        }
        if (binary is null) return (null, false);
        byte[] raw;
        try { raw = Convert.FromBase64String(binary); }
        catch (FormatException) { throw Parameter("SecretBinary is not valid base64."); }
        if (raw.Length == 0) throw Parameter("SecretBinary must not be empty.");
        if (raw.Length > MaxValue) throw Parameter($"The secret value may have {MaxValue} bytes at most.");
        return (raw, true);
    }

    private static Dictionary<string, string> TagsIn(JsonObject json, Dictionary<string, string>? existing = null)
    {
        var tags = existing is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(existing, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in json.Array("Tags") ?? [])
        {
            var tag = node as JsonObject ?? throw Parameter("Every tag must be an object.");
            var key = tag.Text("Key") ?? throw Parameter("A tag needs a Key.");
            var value = tag.Text("Value") ?? "";
            if (key.Length is < 1 or > 128 || value.Length > 256) throw Parameter("A tag key may have 128 and a value 256 characters at most.");
            if (key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw Parameter("Tag keys that start with aws: are reserved.");
            if (!seen.Add(key)) throw Parameter("A tag key appears twice in the request.");
            tags[key] = value;
        }
        if (tags.Count > 50) throw new AwsException("LimitExceededException", "A secret may have 50 tags at most.");
        return tags;
    }

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

    private static string PageToken(string name) => Convert.ToBase64String(Encoding.UTF8.GetBytes(name));

    private static string? Marker(AwsContext c)
    {
        if (c.Json.Text("NextToken") is not { } token) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(token)); }
        catch (FormatException) { throw new AwsException("InvalidNextTokenException", "The NextToken value is not valid."); }
    }

    private static int Max(AwsContext c, int fallback, int top)
    {
        if (c.Json.Number("MaxResults") is not { } n) return fallback;
        return n >= 1 && n <= top ? (int)n : throw Parameter($"MaxResults must be between 1 and {top}.");
    }

    // ---- locating secrets ----

    private readonly record struct Found(ServiceStore Store, SecretEntity Secret);

    /// <summary>Finds a secret by name, full ARN or partial ARN. A partial ARN works unless the name ends in a hyphen and six characters.</summary>
    private Found Locate(AwsContext c, string id, bool allowDeleted = false)
    {
        var account = c.AccountId;
        var region = c.Region;
        var name = id;
        string? fullArn = null;
        if (id.StartsWith("arn:", StringComparison.Ordinal))
        {
            var parts = id.Split(':', 7);
            if (parts.Length != 7 || parts[1] != "aws" || parts[2] != "secretsmanager" || parts[3].Length == 0 || parts[4].Length == 0 || parts[5] != "secret" || parts[6].Length == 0)
                throw Parameter($"Invalid ARN: {id}");
            (region, account, name) = (parts[3], parts[4], parts[6]);
            fullArn = id;
        }
        var store = Store(account, region);
        var secrets = store.Read(s => s.List<SecretEntity>("secret"));
        SecretEntity? hit = null;
        if (fullArn is not null) hit = secrets.FirstOrDefault(s => s.Arn == fullArn);
        if (hit is null && (fullArn is null || !SuffixPattern.IsMatch(name))) hit = secrets.FirstOrDefault(s => s.Name == name);
        if (hit is null) throw NotFound();
        if (hit.Deleted is not null && !allowDeleted)
            throw Invalid("You can't perform this operation on the secret because it was marked for deletion.");
        return new Found(store, hit);
    }

    private static Policy? PolicyOf(SecretEntity secret) => secret.Policy is null ? null : Policy.Parse("secret policy", secret.Policy);

    private static IEnumerable<(string, string)> TagConditions(SecretEntity secret, IEnumerable<(string, string)>? extra = null)
    {
        foreach (var (k, v) in secret.Tags)
        {
            yield return ("aws:ResourceTag/" + k, v);
            yield return ("secretsmanager:ResourceTag/" + k, v);
        }
        yield return ("secretsmanager:SecretId", secret.Name);
        foreach (var e in extra ?? []) yield return e;
    }

    private Found Use(AwsContext c, string id, string op, IEnumerable<(string, string)>? extra = null, bool allowDeleted = false)
    {
        var found = Locate(c, id, allowDeleted);
        c.Authorize("secretsmanager:" + op, found.Secret.Arn, PolicyOf(found.Secret), found.Secret.Account, TagConditions(found.Secret, extra));
        return found;
    }

    // ---- sealing values with the key service ----

    private static Dictionary<string, string> ContextOf(SecretEntity secret, string versionId) =>
        new() { ["SecretARN"] = secret.Arn, ["SecretVersionId"] = versionId };

    private IKeyService Keys => _engine.KeyService ?? throw new AwsException("EncryptionFailure", "No key service is available.");

    private static AwsException KeyFailure(AwsException e, string code) => e.Code switch
    {
        "AccessDeniedException" or "AccessDenied" => e,
        "KMSInvalidStateException" or "DisabledException" => Invalid("Secrets Manager can't use the encryption key because it is not in a usable state."),
        "NotFoundException" => new AwsException("ResourceNotFoundException", "Secrets Manager can't find the encryption key."),
        "InvalidCiphertextException" => new AwsException(code, "Secrets Manager can't decrypt the protected secret text."),
        _ => new AwsException(code, e.Message),
    };

    private SecretVersion Seal(AwsContext c, SecretEntity secret, string versionId, byte[] bytes, bool binary, string[] stages)
    {
        byte[] sealedBytes;
        string keyArn;
        try { sealedBytes = Keys.Encrypt(c.Principal, secret.Account, secret.Region, secret.KmsKeyId ?? "alias/aws/secretsmanager", bytes, ContextOf(secret, versionId), out keyArn); }
        catch (AwsException e) { throw KeyFailure(e, "EncryptionFailure"); }
        return new SecretVersion { Id = versionId, Sealed = Convert.ToBase64String(sealedBytes), Binary = binary, Stages = [.. stages], Created = c.Now, KeyId = keyArn };
    }

    private byte[] Open(Principal caller, SecretEntity secret, SecretVersion version)
    {
        if (version.Sealed.Length == 0) throw new AwsException("ResourceNotFoundException", "Secrets Manager can't find a value for this version.");
        try { return Keys.Decrypt(caller, secret.Account, secret.Region, Convert.FromBase64String(version.Sealed), ContextOf(secret, version.Id)); }
        catch (AwsException e) { throw KeyFailure(e, "DecryptionFailure"); }
    }

    // ---- shared reading for other services ----

    /// <summary>Used by Parameter Store to resolve a reference to a secret with the caller's own permissions.</summary>
    public (string Name, string Arn, string VersionId, string Value, DateTimeOffset Created) Read(AwsContext c, string idAndStage)
    {
        var id = idAndStage;
        string? stage = null;
        var at = idAndStage.LastIndexOf(':');
        var separators = idAndStage.Count(ch => ch == ':');
        if (at > 0 && separators > (idAndStage.StartsWith("arn:", StringComparison.Ordinal) ? 6 : 0))
        {
            id = idAndStage[..at];
            stage = idAndStage[(at + 1)..];
        }
        var found = Use(c, id, "GetSecretValue", [("secretsmanager:VersionStage", stage ?? Current)]);
        var version = Pick(found.Secret, null, string.IsNullOrEmpty(stage) ? Current : stage);
        var bytes = Open(c.Principal, found.Secret, version);
        return (found.Secret.Name, found.Secret.Arn, version.Id, version.Binary ? Convert.ToBase64String(bytes) : Encoding.UTF8.GetString(bytes), version.Created);
    }

    private static SecretVersion Pick(SecretEntity secret, string? versionId, string? stage)
    {
        SecretVersion? version;
        if (versionId is not null)
        {
            if (!secret.Versions.TryGetValue(versionId, out version) || stage is not null && !version.Stages.Contains(stage))
                throw new AwsException("ResourceNotFoundException", "Secrets Manager can't find the specified secret value for VersionId: " + versionId);
            return version;
        }
        stage ??= Current;
        version = secret.Versions.Values.FirstOrDefault(v => v.Stages.Contains(stage));
        return version ?? throw new AwsException("ResourceNotFoundException", "Secrets Manager can't find the specified secret value for staging label: " + stage);
    }

    // ---- background: deletion windows and the rotation schedule ----

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { Sweep(); }
            catch (Exception e) when (e is not OperationCanceledException) { _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "secretsmanager", "sweep-error", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, [])); }
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(2), stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Removes secrets whose recovery window ended and starts every rotation that came due.</summary>
    public void Sweep()
    {
        foreach (var (account, region) in _engine.Stores.Locations(Name))
        {
            var store = Store(account, region);
            var now = _engine.Clock.Now;
            var all = store.Read(s => s.List<SecretEntity>("secret"));
            if (all.Any(s => s.Deleted <= now))
                store.Write(s =>
                {
                    foreach (var gone in s.List<SecretEntity>("secret").Where(x => x.Deleted <= now)) s.Delete("secret", gone.Name);
                });
            foreach (var due in all.Where(s => s.Deleted is null && s.RotationEnabled && s.RotationLambda is not null && s.NextRotation <= now))
                RunRotation(account, region, due.Name, Guid.NewGuid().ToString(), due.Arn);
        }
    }
}
