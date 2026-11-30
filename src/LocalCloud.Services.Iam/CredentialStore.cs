using System.Security.Cryptography;
using System.Text;
using LocalCloud.Core;

namespace LocalCloud.Services.Iam;

public sealed class CredentialStore : ICredentialStore
{
    private readonly EngineServices _engine;
    private readonly ServiceStore _index;

    public CredentialStore(EngineServices engine)
    {
        _engine = engine;
        _index = engine.Stores.Get("shared", "global", "credentials");
        engine.Credentials = this;
    }

    public ServiceStore Account(string account) => _engine.Stores.Get(account, "global", "iam");

    /// <summary>The root key of an account, created on first use.</summary>
    public (string Id, string Secret) RootKey(string account) => _index.Write(s =>
    {
        var known = s.Get<KeyLocation>("root", account);
        if (known?.Sealed is { } sealedKey)
        {
            var parts = Encoding.UTF8.GetString(_engine.Keys.Open(sealedKey, "root:" + account)).Split(':', 2);
            return (parts[0], parts[1]);
        }
        var id = NewId("AKIA");
        var secret = NewSecret();
        var location = new KeyLocation { Account = account, Kind = "root", Sealed = _engine.Keys.Seal(Encoding.UTF8.GetBytes(id + ":" + secret), "root:" + account) };
        s.Put("root", account, location);
        s.Put("key", id, location);
        return (id, secret);
    });

    public void AddUserKey(string account, AccessKey key)
    {
        Account(account).Write(s => s.Put("accesskey", key.Id, key));
        _index.Write(s => s.Put("key", key.Id, new KeyLocation { Account = account, Kind = "user" }));
    }

    public void Forget(string id) => _index.Write(s => s.Delete("key", id));

    public (SessionKey Key, string Secret, string Token) AddSession(SessionKey key)
    {
        var secret = NewSecret();
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(96));
        key.Id = NewId("ASIA");
        key.Sealed = _engine.Keys.Seal(Encoding.UTF8.GetBytes(secret), "key:" + key.Id);
        key.SealedToken = _engine.Keys.Seal(Encoding.UTF8.GetBytes(token), "token:" + key.Id);
        Account(key.Account).Write(s =>
        {
            foreach (var old in s.List<SessionKey>("session").Where(k => k.Expires < _engine.Clock.Now)) s.Delete("session", old.Id);
            s.Put("session", key.Id, key);
        });
        _index.Write(s => s.Put("key", key.Id, new KeyLocation { Account = key.Account, Kind = "session" }));
        return (key, secret, token);
    }

    public ResolvedCredential? Resolve(string accessKeyId)
    {
        var location = _index.Read(s => s.Get<KeyLocation>("key", accessKeyId));
        if (location is null) return null;
        if (location.Kind == "root")
        {
            var (id, secret) = RootKey(location.Account);
            return id == accessKeyId ? new ResolvedCredential(secret, null, Principal.Root(location.Account)) : null;
        }
        var store = Account(location.Account);
        if (location.Kind == "user")
        {
            var key = store.Read(s => s.Get<AccessKey>("accesskey", accessKeyId));
            if (key is not { Active: true }) return null;
            var user = store.Read(s => s.Get<UserEntity>("user", key.User));
            return user is null ? null : new ResolvedCredential(Open(key.Sealed, key.Id), null, ForUser(location.Account, user));
        }
        var session = store.Read(s => s.Get<SessionKey>("session", accessKeyId));
        if (session is null || session.Expires < _engine.Clock.Now) return null;
        var principal = ForSession(session);
        if (principal is null) return null;
        var token = Encoding.UTF8.GetString(_engine.Keys.Open(session.SealedToken, "token:" + session.Id));
        return new ResolvedCredential(Open(session.Sealed, session.Id), token, principal);
    }

    private string Open(string value, string id) => Encoding.UTF8.GetString(_engine.Keys.Open(value, "key:" + id));
    public string Seal(string secret, string id) => _engine.Keys.Seal(Encoding.UTF8.GetBytes(secret), "key:" + id);

    public Principal ForUser(string account, UserEntity user)
    {
        var policies = Policies(account, user);
        foreach (var name in user.Groups)
            if (Account(account).Read(s => s.Get<GroupEntity>("group", name)) is { } group) policies.AddRange(Policies(account, group));
        return new Principal
        {
            AccountId = account, Arn = $"arn:aws:iam::{account}:user{user.Path}{user.Name}", UserId = user.Id, UserName = user.Name,
            IdentityPolicies = policies, Boundary = Boundary(account, user), Tags = user.Tags,
        };
    }

    public Principal? ForSession(SessionKey session)
    {
        if (session.Root) return Principal.Root(session.Account);
        var sessionPolicies = session.SessionPolicies?.Select((p, i) => Policy.Parse($"session-{i}", p)).ToList();
        if (session.User is { } userName)
        {
            var user = Account(session.Account).Read(s => s.Get<UserEntity>("user", userName));
            if (user is null) return null;
            return ForUser(session.Account, user) with { Arn = session.Arn, UserId = session.UserId, SessionPolicies = sessionPolicies };
        }
        var role = session.Role is null ? null : Account(session.Account).Read(s => s.Get<RoleEntity>("role", session.Role));
        if (role is null) return null;
        var tags = new Dictionary<string, string>(role.Tags);
        foreach (var (k, v) in session.Tags) tags[k] = v;
        return new Principal
        {
            AccountId = session.Account, Arn = session.Arn, UserId = session.UserId, RoleArn = $"arn:aws:iam::{session.Account}:role{role.Path}{role.Name}",
            IdentityPolicies = Policies(session.Account, role), Boundary = Boundary(session.Account, role), SessionPolicies = sessionPolicies, Tags = tags,
        };
    }

    public List<Policy> Policies(string account, Entity entity)
    {
        var list = entity.Inline.Select(p => Policy.Parse(entity.Name + "/" + p.Key, p.Value)).ToList();
        foreach (var arn in entity.Attached)
            if (Document(account, arn) is { } document) list.Add(Policy.Parse(arn[(arn.LastIndexOf('/') + 1)..], document));
        return list;
    }

    private Policy? Boundary(string account, Entity entity) =>
        entity.Boundary is null ? null : Document(account, entity.Boundary) is { } d ? Policy.Parse(entity.Boundary, d)
        // A missing boundary must never widen access.
        : new Policy { Name = entity.Boundary, Statements = [] };

    public string? Document(string account, string arn) =>
        BuiltInPolicies.Find(arn) ?? Account(account).Read(s => s.Get<ManagedPolicy>("policy", arn))?.Document;

    public static string NewId(string prefix) => prefix + RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567", 16);
    public static string NewSecret() => RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/", 40);
}
