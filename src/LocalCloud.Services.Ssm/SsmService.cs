using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.Ssm;

/// <summary>Systems Manager Parameter Store. Every other Systems Manager area is not built.</summary>
public sealed partial class SsmService : IAwsService, IBackgroundWork
{
    private const string ReferencePrefix = "/aws/reference/secretsmanager/";
    private const int MaxVersions = 100;

    private static readonly Regex NamePattern = new(@"^[a-zA-Z0-9_.\-/]+$", RegexOptions.Compiled | RegexOptions.NonBacktracking);
    private static readonly Regex LabelPattern = new(@"^[a-zA-Z0-9_.\-]{1,100}$", RegexOptions.Compiled | RegexOptions.NonBacktracking);
    private static readonly Regex ImagePattern = new(@"^ami-[0-9a-f]{8}([0-9a-f]{9})?$", RegexOptions.Compiled | RegexOptions.NonBacktracking);

    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonObject>> _operations;
    private readonly SemaphoreSlim _wake = new(0);

    public SsmService(EngineServices engine)
    {
        _engine = engine;
        engine.Clock.Moved += () => { if (_wake.CurrentCount == 0) _wake.Release(); };
        _operations = new(StringComparer.Ordinal)
        {
            ["PutParameter"] = PutParameter,
            ["GetParameter"] = GetParameter,
            ["GetParameters"] = GetParameters,
            ["GetParametersByPath"] = GetParametersByPath,
            ["GetParameterHistory"] = GetHistory,
            ["DescribeParameters"] = DescribeParameters,
            ["DeleteParameter"] = DeleteParameter,
            ["DeleteParameters"] = DeleteParameters,
            ["LabelParameterVersion"] = LabelVersion,
            ["UnlabelParameterVersion"] = UnlabelVersion,
            ["AddTagsToResource"] = AddTags,
            ["RemoveTagsFromResource"] = RemoveTags,
            ["ListTagsForResource"] = ListTags,
        };
    }

    public string Name => "ssm";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Json];
    public IReadOnlyList<string> Targets { get; } = ["AmazonSSM"];
    public string XmlNamespace => "";
    public IReadOnlyCollection<string> Operations => _operations.Keys;

    public Task HandleAsync(AwsContext c)
    {
        if (!_operations.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("ssm", c.Operation);
        return c.WriteJsonAsync(handler(c));
    }

    // ---- helpers ----

    private static AwsException Invalid(string code, string message) => new(code, message);
    private static AwsException Validation(string message) => new("ValidationException", message);
    private static AwsException NotFound() => new("ParameterNotFound", "Parameter not found.");

    private ServiceStore Store(string account, string region) => _engine.Stores.Get(account, region, Name);

    private static string Required(AwsContext c, string name) => c.Json.Text(name) is { Length: > 0 } v ? v : throw Validation($"{name} is required.");

    private static string ArnOf(string account, string region, string name) => $"arn:aws:ssm:{region}:{account}:parameter{(name.StartsWith('/') ? name : "/" + name)}";

    private static JsonArray Strings(IEnumerable<string> values) => new(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray());

    private static string PageToken(string name) => Convert.ToBase64String(Encoding.UTF8.GetBytes(name));

    private static string? Marker(AwsContext c)
    {
        if (c.Json.Text("NextToken") is not { } token) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(token)); }
        catch (FormatException) { throw new AwsException("InvalidNextToken", "The NextToken value is not valid."); }
    }

    private static int Max(AwsContext c, int fallback, int top)
    {
        if (c.Json.Number("MaxResults") is not { } n) return fallback;
        return n >= 1 && n <= top ? (int)n : throw Validation($"MaxResults must be between 1 and {top}.");
    }

    private static IEnumerable<(string, string)> TagConditions(ParameterEntity p)
    {
        foreach (var (k, v) in p.Tags) { yield return ("aws:ResourceTag/" + k, v); yield return ("ssm:resourceTag/" + k, v); }
    }

    private static void CheckName(string name)
    {
        if (name.Length > 1011) throw Validation("The parameter name may have 1011 characters at most.");
        if (!NamePattern.IsMatch(name)) throw Validation("Parameter name: can't be prefixed with letters other than a-z A-Z 0-9 and the symbols . - _ /");
        var bare = name.TrimStart('/');
        if (bare.StartsWith("aws", StringComparison.OrdinalIgnoreCase) || bare.StartsWith("ssm", StringComparison.OrdinalIgnoreCase))
            throw Validation("No access to reserved parameter name: " + name + ". Parameter names can't be prefixed with \"aws\" or \"ssm\" (case-insensitive).");
        if (name.StartsWith('/'))
        {
            if (name.EndsWith('/') || name.Contains("//", StringComparison.Ordinal)) throw Validation("Parameter name: a hierarchy can't have empty levels or end with a slash.");
            if (name.Count(ch => ch == '/') > 15) throw new AwsException("HierarchyLevelLimitExceededException", "A hierarchy can have a maximum of 15 levels.");
        }
        else if (name.Contains('/', StringComparison.Ordinal)) throw Validation("Parameter name: a name that contains a slash must start with a slash.");
    }

    // ---- finding parameters ----

    private readonly record struct Hit(ServiceStore Store, ParameterEntity Parameter);

    /// <summary>Splits an optional :version or :label selector off a name. ARNs contain colons of their own.</summary>
    private static (string Name, string? Selector) Split(string text)
    {
        var colons = text.Count(ch => ch == ':');
        var arn = text.StartsWith("arn:", StringComparison.Ordinal);
        if (colons > (arn ? 5 : 0)) { var at = text.LastIndexOf(':'); return (text[..at], text[(at + 1)..]); }
        return (text, null);
    }

    private Hit? TryFind(AwsContext c, string name)
    {
        var account = c.AccountId;
        var region = c.Region;
        if (name.StartsWith("arn:", StringComparison.Ordinal))
        {
            var parts = name.Split(':', 6);
            if (parts.Length != 6 || parts[2] != "ssm" || !parts[5].StartsWith("parameter/", StringComparison.Ordinal)) throw Validation($"Invalid ARN: {name}");
            (region, account, name) = (parts[3], parts[4], parts[5]["parameter".Length..]);
            var store = Store(account, region);
            var slash = store.Read(s => s.Get<ParameterEntity>("parameter", name));
            if (slash is not null) return new Hit(store, slash);
            var plain = store.Read(s => s.Get<ParameterEntity>("parameter", name[1..]));
            return plain is null ? null : new Hit(store, plain);
        }
        var st = Store(account, region);
        var found = st.Read(s => s.Get<ParameterEntity>("parameter", name));
        return found is null ? null : new Hit(st, found);
    }

    private Hit Find(AwsContext c, string name, string op, string? action = null)
    {
        var hit = TryFind(c, name);
        if (hit is null)
        {
            // Check the caller against the would-be resource so a denied caller learns nothing about what exists.
            c.Authorize("ssm:" + (action ?? op), name.StartsWith("arn:", StringComparison.Ordinal) ? name : ArnOf(c.AccountId, c.Region, name));
            throw NotFound();
        }
        c.Authorize("ssm:" + (action ?? op), hit.Value.Parameter.Arn, null, hit.Value.Parameter.Account, TagConditions(hit.Value.Parameter));
        return hit.Value;
    }

    // ---- values and encryption ----

    private IKeyService Keys => _engine.KeyService ?? throw new AwsException("InternalServerError", "No key service is available.");

    private static Dictionary<string, string> ContextOf(ParameterEntity p) => new() { ["PARAMETER_ARN"] = p.Arn };

    private static AwsException KeyFailure(AwsException e) => e.Code switch
    {
        "AccessDeniedException" or "AccessDenied" => e,
        "NotFoundException" => new AwsException("InvalidKeyId", "The KMS key could not be found."),
        "KMSInvalidStateException" or "DisabledException" => new AwsException("InvalidKeyId", "The KMS key is not in a usable state."),
        _ => new AwsException("InternalServerError", e.Message),
    };

    private string Plain(Principal caller, ParameterEntity p, ParameterVersion v, bool decrypt)
    {
        if (p.Type != "SecureString" || !decrypt) return v.Value;
        try { return Encoding.UTF8.GetString(Keys.Decrypt(caller, p.Account, p.Region, Convert.FromBase64String(v.Value), ContextOf(p))); }
        catch (AwsException e) { throw KeyFailure(e); }
    }

    private static JsonNode Time(DateTimeOffset t) => Wire.Epoch(t);

    private static JsonArray PolicyList(ParameterVersion v) => new(v.Policies.Select(p =>
        (JsonNode)new JsonObject { ["PolicyText"] = p.Text, ["PolicyType"] = p.Type, ["PolicyStatus"] = "Pending" }).ToArray());

    // ---- put ----

    private static List<PolicyEntry> ParsePolicies(string text)
    {
        JsonArray array;
        try { array = JsonNode.Parse(text) as JsonArray ?? throw Invalid("InvalidPolicyAttributeException", "Policies must be a JSON array."); }
        catch (System.Text.Json.JsonException) { throw Invalid("InvalidPolicyAttributeException", "Policies is not valid JSON."); }
        if (array.Count > 10) throw new AwsException("PoliciesLimitExceededException", "A parameter may have 10 policies at most.");
        var list = new List<PolicyEntry>();
        foreach (var node in array)
        {
            var o = node as JsonObject ?? throw Invalid("InvalidPolicyAttributeException", "Every policy must be an object.");
            var type = o.Text("Type");
            if (type is not ("Expiration" or "ExpirationNotification" or "NoChangeNotification")) throw new AwsException("InvalidPolicyTypeException", $"The policy type {type} is not supported.");
            if (list.Any(p => p.Type == type)) throw Invalid("InvalidPolicyAttributeException", $"A parameter can have one {type} policy at most.");
            var attributes = o.Object("Attributes") ?? throw Invalid("InvalidPolicyAttributeException", "A policy needs Attributes.");
            DateTimeOffset? expires = null;
            if (type == "Expiration")
            {
                if (!DateTimeOffset.TryParse(attributes.Text("Timestamp"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var when))
                    throw Invalid("InvalidPolicyAttributeException", "An Expiration policy needs a Timestamp.");
                expires = when;
            }
            else if ((attributes.Number("Before") ?? attributes.Number("After")) is null) throw Invalid("InvalidPolicyAttributeException", "A notification policy needs Before or After and a Unit.");
            list.Add(new PolicyEntry { Type = type!, Text = o.ToJsonString(), Expires = expires });
        }
        return list;
    }

    private JsonObject PutParameter(AwsContext c)
    {
        var name = Required(c, "Name");
        CheckName(name);
        var value = c.Json.Text("Value") is { Length: > 0 } v ? v : throw Validation("Value is required.");
        var type = c.Json.Text("Type");
        if (type is not (null or "String" or "StringList" or "SecureString")) throw Invalid("UnsupportedParameterType", $"The parameter type {type} is not supported.");
        var overwrite = c.Json.Flag("Overwrite") == true;
        var description = c.Json.Text("Description");
        if (description is { Length: > 1024 }) throw Validation("Description may have 1024 characters at most.");
        var pattern = c.Json.Text("AllowedPattern");
        if (pattern is { Length: > 1024 }) throw Validation("AllowedPattern may have 1024 characters at most.");
        var tier = c.Json.Text("Tier");
        if (tier is not (null or "Standard" or "Advanced" or "Intelligent-Tiering")) throw Validation($"The tier {tier} is not valid.");
        var dataType = c.Json.Text("DataType");
        if (dataType is not (null or "text" or "aws:ec2:image")) throw Validation($"The following data type is not supported: {dataType} (Data type names are all lowercase.)");
        if (c.Json.Array("Tags") is { Count: > 0 } && overwrite) throw Validation("Invalid request: tags and overwrite can't be used together. To create a parameter with tags, please remove overwrite. To update tags for an existing parameter, please use AddTagsToResource.");
        var tags = TagsIn(c.Json, null);
        var policies = c.Json.Text("Policies") is { } p ? ParsePolicies(p) : null;
        Regex? allowed = null;
        if (pattern is not null)
        {
            try { allowed = new Regex(pattern, RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(250)); }
            catch (Exception e) when (e is ArgumentException or NotSupportedException) { throw Invalid("InvalidAllowedPatternException", "The AllowedPattern is not a valid expression: " + e.Message); }
        }

        var store = Store(c.AccountId, c.Region);
        var existing = store.Read(s => s.Get<ParameterEntity>("parameter", name));
        var arn = ArnOf(c.AccountId, c.Region, name);
        c.Authorize("ssm:PutParameter", arn, null, c.AccountId, existing is null ? tags.SelectMany(t => new[] { ("aws:RequestTag/" + t.Key, t.Value), ("aws:TagKeys", t.Key) }) : TagConditions(existing));
        if (tags.Count > 0) c.Authorize("ssm:AddTagsToResource", arn);

        if (existing is null && type is null) throw Validation("1 validation error detected: Type must be specified for a new parameter.");
        if (existing is not null && !overwrite) throw new AwsException("ParameterAlreadyExists", "The parameter already exists. To overwrite this value, set the overwrite option in the request to true.");
        if (existing is not null && type is not null && type != existing.Type) throw Invalid("UnsupportedParameterType", "The parameter type can't be changed once the parameter exists.");
        type ??= existing?.Type ?? "String";
        if (type == "SecureString" && dataType is not (null or "text")) throw Validation("A SecureString parameter supports the text data type only.");
        if (c.Json.Text("KeyId") is not null && type != "SecureString") throw Invalid("InvalidKeyId", "KeyId can be used with the SecureString type only.");
        if (dataType == "aws:ec2:image" && (type != "String" || !ImagePattern.IsMatch(value))) throw Validation("The aws:ec2:image data type needs a String parameter whose value is an AMI id.");
        dataType ??= existing?.Latest.DataType ?? "text";

        var current = existing?.Latest;
        var chosenTier = tier ?? current?.Tier ?? "Standard";
        if (chosenTier == "Intelligent-Tiering") chosenTier = value.Length > 4096 || policies is { Count: > 0 } || current?.Tier == "Advanced" ? "Advanced" : "Standard";
        if (current?.Tier == "Advanced" && chosenTier == "Standard") throw Validation("You can't downgrade an advanced-tier parameter to a standard-tier parameter. To downgrade, delete the parameter and recreate it.");
        if (policies is { Count: > 0 } && chosenTier != "Advanced") throw Validation("Parameter policies are supported by the Advanced tier only.");
        var limit = chosenTier == "Advanced" ? 8192 : 4096;
        if (value.Length > limit) throw Validation($"Standard tier parameters support values of up to 4096 characters. This parameter value is too long ({value.Length}). To create a larger parameter value, upgrade the parameter to use the advanced-parameter tier.".Replace("Standard", chosenTier).Replace("4096", limit.ToString()));
        pattern ??= current?.AllowedPattern;
        if (allowed is null && pattern is not null) allowed = new Regex(pattern, RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(250));
        if (allowed is not null)
        {
            bool match;
            try { match = allowed.IsMatch(value); }
            catch (RegexMatchTimeoutException) { match = false; }
            if (!match) throw new AwsException("ParameterPatternMismatchException", type == "SecureString" ? $"Parameter value isn't valid. The value must match the pattern {pattern}." : $"Parameter value isn't valid. Value: {value}. Pattern: {pattern}.");
        }

        var keyId = type == "SecureString" ? c.Json.Text("KeyId") ?? existing?.KeyId ?? "alias/aws/ssm" : null;
        var holder = existing ?? new ParameterEntity { Name = name, Account = c.AccountId, Region = c.Region, Type = type, KeyId = keyId, Tags = tags };
        var stored = value;
        if (type == "SecureString")
        {
            try { stored = Convert.ToBase64String(Keys.Encrypt(c.Principal, c.AccountId, c.Region, keyId, Encoding.UTF8.GetBytes(value), ContextOf(holder), out _)); }
            catch (AwsException e) { throw KeyFailure(e); }
            holder.KeyId = keyId;
        }
        var version = new ParameterVersion
        {
            Value = stored, Modified = c.Now, ModifiedBy = c.Principal.Arn, Description = description ?? current?.Description, AllowedPattern = pattern,
            Tier = chosenTier, DataType = dataType, Policies = policies ?? current?.Policies ?? [],
        };
        if (policies is not null && policies.Count == 0) version.Policies = [];
        store.Write(s =>
        {
            var latest = s.Get<ParameterEntity>("parameter", name);
            if (latest is null != existing is null) throw new AwsException("ParameterAlreadyExists", "The parameter changed while this request ran. Try again.");
            if (latest is not null && !overwrite) throw new AwsException("ParameterAlreadyExists", "The parameter already exists. To overwrite this value, set the overwrite option in the request to true.");
            if (latest is null)
            {
                var count = s.List<ParameterEntity>("parameter").Count(x => x.Latest.Tier == chosenTier);
                if (count >= (chosenTier == "Advanced" ? 100000 : 10000)) throw new AwsException("ParameterLimitExceeded", "You have reached the parameter limit for this tier.");
                latest = holder;
            }
            version.Version = latest.Versions.Count == 0 ? 1 : latest.Versions[^1].Version + 1;
            if (latest.Versions.Count >= MaxVersions)
            {
                var oldest = latest.Versions[0];
                if (oldest.Labels.Count > 0)
                    throw new AwsException("ParameterMaxVersionLimitExceeded", $"You attempted to create a new version of {name} by calling the PutParameter API with the overwrite flag. Version {oldest.Version}, the oldest version, can't be deleted because it has a label associated with it. Move the label to another version of the parameter, and try again.");
                latest.Versions.RemoveAt(0);
            }
            if (type == "SecureString") latest.KeyId = keyId;
            latest.Versions.Add(version);
            s.Put("parameter", name, latest);
        });
        return new JsonObject { ["Version"] = version.Version, ["Tier"] = version.Tier };
    }

    private static Dictionary<string, string> TagsIn(JsonObject json, Dictionary<string, string>? existing)
    {
        var tags = existing is null ? new Dictionary<string, string>(StringComparer.Ordinal) : new Dictionary<string, string>(existing, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in json.Array("Tags") ?? [])
        {
            var tag = node as JsonObject ?? throw Validation("Every tag must be an object.");
            var key = tag.Text("Key") ?? throw Validation("A tag needs a Key.");
            var value = tag.Text("Value") ?? "";
            if (key.Length is < 1 or > 128 || value.Length > 256) throw Validation("A tag key may have 128 and a value 256 characters at most.");
            if (key.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw Validation("Tag keys that start with aws: are reserved.");
            if (!seen.Add(key)) throw Validation("A tag key appears twice in the request.");
            tags[key] = value;
        }
        if (tags.Count > 50) throw new AwsException("TooManyTagsError", "A parameter may have 50 tags at most.");
        return tags;
    }
}
