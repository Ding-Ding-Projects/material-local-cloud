using System.Text.RegularExpressions;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.Iam;

public sealed partial class StsService : IAwsService
{
    private readonly CredentialStore _credentials;

    public StsService(EngineServices engine)
    {
        _credentials = engine.Shared<CredentialStore>() ?? new CredentialStore(engine);
        engine.Share(_credentials);
    }

    public string Name => "sts";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Query];
    public IReadOnlyList<string> Targets { get; } = [];
    public string XmlNamespace => "https://sts.amazonaws.com/doc/2011-06-15/";
    public IReadOnlyCollection<string> Operations { get; } = ["GetCallerIdentity", "AssumeRole", "GetSessionToken", "GetFederationToken", "GetAccessKeyInfo"];

    public Task HandleAsync(AwsContext c) => c.WriteQueryAsync(c.Operation, c.Operation switch
    {
        "GetCallerIdentity" => [new XElement("Arn", c.Principal.Arn), new XElement("UserId", c.Principal.UserId), new XElement("Account", c.AccountId)],
        "AssumeRole" => AssumeRole(c),
        "GetSessionToken" => SessionToken(c),
        "GetFederationToken" => Federation(c),
        "GetAccessKeyInfo" => [new XElement("Account", c.Engine.Credentials!.Resolve(c.Query.Required("AccessKeyId"))?.Principal.AccountId ?? throw new AwsException("ValidationError", "The access key is unknown."))],
        _ => throw AwsException.NotBuilt("sts", c.Operation),
    });

    private static XElement Credentials(SessionKey key, string secret, string token) => new("Credentials",
        new XElement("AccessKeyId", key.Id), new XElement("SecretAccessKey", secret), new XElement("SessionToken", token),
        new XElement("Expiration", key.Expires.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")));

    private static int Duration(AwsContext c, int fallback, int max)
    {
        if (c.Query["DurationSeconds"] is not { } text) return fallback;
        return int.TryParse(text, out var d) && d >= 900 && d <= max ? d : throw new AwsException("ValidationError", $"DurationSeconds must be between 900 and {max}.");
    }

    private List<string>? Inline(AwsContext c, string account)
    {
        var list = new List<string>();
        if (c.Query["Policy"] is { } policy) { Policy.Parse("session", policy); list.Add(policy); }
        foreach (var p in c.Query.Structures("PolicyArns"))
            list.Add(_credentials.Document(account, p.Required("arn")) ?? throw new AwsException("NoSuchEntity", "A session policy does not exist.", 404));
        return list.Count == 0 ? null : list;
    }

    private object?[] AssumeRole(AwsContext c)
    {
        var arn = c.Query.Required("RoleArn");
        var match = RolePattern().Match(arn);
        if (!match.Success) throw new AwsException("ValidationError", "RoleArn is invalid.");
        var session = c.Query.Required("RoleSessionName");
        if (!SessionPattern().IsMatch(session)) throw new AwsException("ValidationError", "RoleSessionName is invalid.");
        if (c.Principal.IsRoot) throw new AwsException("AccessDenied", "Roles may not be assumed by root accounts.", 403);
        var account = match.Groups[1].Value;
        var name = match.Groups[2].Value[(match.Groups[2].Value.LastIndexOf('/') + 1)..];
        var role = _credentials.Account(account).Read(s => s.Get<RoleEntity>("role", name));
        if (role is null || $"arn:aws:iam::{account}:role{role.Path}{role.Name}" != arn) throw AwsException.Denied($"User: {c.Principal.Arn} is not authorized to perform: sts:AssumeRole on resource: {arn}");
        var tags = c.Query.Structures("Tags").ToDictionary(t => t.Required("Key"), t => t["Value"] ?? "");
        var conditions = new List<(string, string)> { ("sts:RoleSessionName", session) };
        if (c.Query["ExternalId"] is { } external) conditions.Add(("sts:ExternalId", external));
        foreach (var (k, v) in tags) { conditions.Add(("aws:RequestTag/" + k, v)); conditions.Add(("aws:TagKeys", k)); }
        c.Authorize("sts:AssumeRole", arn, Policy.Parse("trust", role.Trust), account, conditions, resourcePolicyRequired: true);
        // Trusting a whole account only delegates: the caller's own policies must allow the call as well.
        if (c.Engine.Options.IamMode == IamMode.Enforce && !NamesCaller(role.Trust, c.Principal)) c.Authorize("sts:AssumeRole", arn, conditions: conditions);
        if (tags.Count > 0) c.Authorize("sts:TagSession", arn, Policy.Parse("trust", role.Trust), account, conditions, resourcePolicyRequired: true);

        var key = new SessionKey
        {
            Account = account, Role = name, Arn = $"arn:aws:sts::{account}:assumed-role/{name}/{session}", UserId = role.Id + ":" + session,
            Expires = c.Now.AddSeconds(Duration(c, 3600, c.Principal.RoleArn is null ? role.MaxSession : 3600)), SessionPolicies = Inline(c, account), Tags = tags,
        };
        var (stored, secret, token) = _credentials.AddSession(key);
        return [Credentials(stored, secret, token), new XElement("AssumedRoleUser", new XElement("AssumedRoleId", key.UserId), new XElement("Arn", key.Arn))];
    }

    private static bool NamesCaller(string trust, Principal caller) => Policy.Parse("trust", trust).Statements
        .Where(s => s.Allow && s.Principals is not null).SelectMany(s => s.Principals!).Where(p => p.Key == "AWS").SelectMany(p => p.Value)
        .Any(v => v == caller.Arn || v == caller.RoleArn);

    private object?[] SessionToken(AwsContext c)
    {
        if (c.Principal.RoleArn is not null || c.Signature!.SessionToken is not null) throw AwsException.Denied("Cannot call GetSessionToken with session credentials");
        var key = new SessionKey { Account = c.AccountId, Arn = c.Principal.Arn, UserId = c.Principal.UserId, User = c.Principal.UserName, Root = c.Principal.IsRoot, Expires = c.Now.AddSeconds(Duration(c, c.Principal.IsRoot ? 3600 : 43200, 129600)) };
        var (stored, secret, token) = _credentials.AddSession(key);
        return [Credentials(stored, secret, token)];
    }

    private object?[] Federation(AwsContext c)
    {
        if (c.Principal.UserName is null) throw AwsException.Denied("GetFederationToken needs the credentials of a user.");
        var name = c.Query.Required("Name");
        if (!SessionPattern().IsMatch(name)) throw new AwsException("ValidationError", "Name is invalid.");
        c.Authorize("sts:GetFederationToken", $"arn:aws:sts::{c.AccountId}:federated-user/{name}");
        // Without a session policy a federated user has no permissions of its own.
        var policies = Inline(c, c.AccountId) ?? ["""{"Version":"2012-10-17","Statement":[]}"""];
        var key = new SessionKey { Account = c.AccountId, Arn = $"arn:aws:sts::{c.AccountId}:federated-user/{name}", UserId = c.AccountId + ":" + name, User = c.Principal.UserName, SessionPolicies = policies, Expires = c.Now.AddSeconds(Duration(c, 43200, 129600)) };
        var (stored, secret, token) = _credentials.AddSession(key);
        return [Credentials(stored, secret, token), new XElement("FederatedUser", new XElement("FederatedUserId", key.UserId), new XElement("Arn", key.Arn))];
    }

    [GeneratedRegex(@"^arn:aws:iam::(\d{12}):role/(.+)$")]
    private static partial Regex RolePattern();
    [GeneratedRegex(@"^[\w+=,.@-]{2,64}$")]
    private static partial Regex SessionPattern();
}
