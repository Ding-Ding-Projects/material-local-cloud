using System.Text.RegularExpressions;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.Iam;

public sealed partial class IamService : IAwsService
{
    private readonly CredentialStore _credentials;
    private readonly Dictionary<string, Func<AwsContext, object?[]>> _operations;

    public IamService(EngineServices engine)
    {
        _credentials = engine.Shared<CredentialStore>() ?? new CredentialStore(engine);
        engine.Share(_credentials);
        _operations = new(StringComparer.Ordinal)
        {
            ["CreateUser"] = c => Create(c, "user", "User", new UserEntity(), "AIDA"),
            ["GetUser"] = GetUser,
            ["DeleteUser"] = DeleteUser,
            ["ListUsers"] = c => ListAll<UserEntity>(c, "user", "Users"),
            ["CreateGroup"] = c => Create(c, "group", "Group", new GroupEntity(), "AGPA"),
            ["GetGroup"] = GetGroup,
            ["DeleteGroup"] = c => DeleteEntity<GroupEntity>(c, "group", "Group"),
            ["ListGroups"] = c => ListAll<GroupEntity>(c, "group", "Groups"),
            ["AddUserToGroup"] = c => Membership(c, true),
            ["RemoveUserFromGroup"] = c => Membership(c, false),
            ["ListGroupsForUser"] = GroupsForUser,
            ["CreateRole"] = CreateRole,
            ["GetRole"] = c => [Get<RoleEntity>(c, "role", "Role")],
            ["DeleteRole"] = c => DeleteEntity<RoleEntity>(c, "role", "Role"),
            ["ListRoles"] = c => ListAll<RoleEntity>(c, "role", "Roles"),
            ["UpdateAssumeRolePolicy"] = UpdateTrust,
            ["UpdateRole"] = UpdateRole,
            ["CreatePolicy"] = CreatePolicy,
            ["GetPolicy"] = GetPolicy,
            ["GetPolicyVersion"] = GetPolicyVersion,
            ["ListPolicies"] = ListPolicies,
            ["ListPolicyVersions"] = ListPolicyVersions,
            ["CreatePolicyVersion"] = CreatePolicyVersion,
            ["DeletePolicyVersion"] = DeletePolicyVersion,
            ["SetDefaultPolicyVersion"] = SetDefaultVersion,
            ["DeletePolicy"] = DeletePolicy,
            ["CreateAccessKey"] = CreateAccessKey,
            ["DeleteAccessKey"] = DeleteAccessKey,
            ["UpdateAccessKey"] = UpdateAccessKey,
            ["ListAccessKeys"] = ListAccessKeys,
            ["GetAccountSummary"] = AccountSummary,
            ["SimulateCustomPolicy"] = c => Simulate(c, false),
            ["SimulatePrincipalPolicy"] = c => Simulate(c, true),
        };
        foreach (var kind in new[] { "User", "Group", "Role" })
        {
            _operations[$"Put{kind}Policy"] = c => Inline(c, kind, "put");
            _operations[$"Get{kind}Policy"] = c => Inline(c, kind, "get");
            _operations[$"Delete{kind}Policy"] = c => Inline(c, kind, "delete");
            _operations[$"List{kind}Policies"] = c => Inline(c, kind, "list");
            _operations[$"Attach{kind}Policy"] = c => Attach(c, kind, "attach");
            _operations[$"Detach{kind}Policy"] = c => Attach(c, kind, "detach");
            _operations[$"ListAttached{kind}Policies"] = c => Attach(c, kind, "list");
            if (kind == "Group") continue;
            _operations[$"Tag{kind}"] = c => Tags(c, kind, "tag");
            _operations[$"Untag{kind}"] = c => Tags(c, kind, "untag");
            _operations[$"List{kind}Tags"] = c => Tags(c, kind, "list");
            _operations[$"Put{kind}PermissionsBoundary"] = c => BoundaryChange(c, kind, true);
            _operations[$"Delete{kind}PermissionsBoundary"] = c => BoundaryChange(c, kind, false);
        }
        RegisterInstanceProfiles();
    }

    public string Name => "iam";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Query];
    public IReadOnlyList<string> Targets { get; } = [];
    public string XmlNamespace => "https://iam.amazonaws.com/doc/2010-05-08/";
    public IReadOnlyCollection<string> Operations => _operations.Keys;

    public Task HandleAsync(AwsContext c)
    {
        if (!_operations.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("iam", c.Operation);
        return c.WriteQueryAsync(c.Operation, handler(c));
    }

    private static ServiceStore Store(AwsContext c) => c.Engine.Stores.Get(c.AccountId, "global", "iam");
    private static AwsException Missing(string what) => new("NoSuchEntity", $"{what} cannot be found.", 404);
    private static AwsException Conflict(string message) => new("EntityAlreadyExists", message, 409);
    private static AwsException InUse(string message) => new("DeleteConflict", message, 409);
    private static string ArnOf(AwsContext c, string kind, string path, string name) => $"arn:aws:iam::{c.AccountId}:{kind}{path}{name}";
    private static XElement Date(string name, DateTimeOffset time) => new(name, time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"));

    private static string CheckName(string value, int max = 64) =>
        value.Length <= max && NamePattern().IsMatch(value) ? value : throw new AwsException("ValidationError", "The name contains unsupported characters or is too long.");

    private static string CheckPath(string? path)
    {
        path = string.IsNullOrEmpty(path) ? "/" : path;
        return path.Length <= 512 && PathPattern().IsMatch(path) ? path : throw new AwsException("ValidationError", "The path is invalid.");
    }

    private static void Grant(AwsContext c, string resource, params (string, string)[] conditions) => c.Authorize("iam:" + c.Operation, resource, conditions: conditions);

    private object?[] Create<T>(AwsContext c, string kind, string label, T entity, string prefix) where T : Entity
    {
        entity.Name = CheckName(c.Query.Required(label + "Name"), kind == "group" ? 128 : 64);
        entity.Path = CheckPath(c.Query["Path"]);
        entity.Boundary = c.Query["PermissionsBoundary"];
        Grant(c, ArnOf(c, kind, entity.Path, entity.Name));
        entity.Id = CredentialStore.NewId(prefix);
        entity.Created = c.Now;
        foreach (var t in c.Query.Structures("Tags")) entity.Tags[t.Required("Key")] = t["Value"] ?? "";
        if (entity.Boundary is { } boundary && _credentials.Document(c.AccountId, boundary) is null) throw Missing("The permissions boundary");
        Store(c).Write(s =>
        {
            if (Find<T>(s, kind, entity.Name) is not null) throw Conflict($"{label} with name {entity.Name} already exists.");
            s.Put(kind, entity.Name, entity);
        });
        return [Describe(c, kind, label, entity)];
    }

    // Names are unique without regard to case.
    private static T? Find<T>(ServiceStore.Session s, string kind, string name) where T : Entity =>
        s.Get<T>(kind, name) ?? s.List<T>(kind).FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    private static T Load<T>(AwsContext c, string kind, string label) where T : Entity
    {
        var name = c.Query.Required(label + "Name");
        return Store(c).Read(s => s.Get<T>(kind, name)) ?? throw Missing($"The {kind} with name {name}");
    }

    private static XElement Describe(AwsContext c, string kind, string element, Entity e)
    {
        var label = char.ToUpperInvariant(kind[0]) + kind[1..];
        var x = new XElement(element, new XElement("Path", e.Path), new XElement(label + "Name", e.Name), new XElement(label + "Id", e.Id),
            new XElement("Arn", ArnOf(c, kind, e.Path, e.Name)), Date("CreateDate", e.Created));
        if (e is RoleEntity r)
        {
            x.Add(new XElement("AssumeRolePolicyDocument", Uri.EscapeDataString(r.Trust)), new XElement("MaxSessionDuration", r.MaxSession));
            if (r.Description is not null) x.Add(new XElement("Description", r.Description));
        }
        if (e.Boundary is not null) x.Add(new XElement("PermissionsBoundary", new XElement("PermissionsBoundaryType", "Policy"), new XElement("PermissionsBoundaryArn", e.Boundary)));
        if (e.Tags.Count > 0) x.Add(TagList(e.Tags));
        return x;
    }

    private static XElement TagList(Dictionary<string, string> tags) => new("Tags", tags.Select(t => new XElement("member", new XElement("Key", t.Key), new XElement("Value", t.Value))));

    private static object?[] Page<T>(AwsContext c, string element, IReadOnlyList<T> items, Func<T, XElement> render)
    {
        var start = 0;
        if (c.Query["Marker"] is { } marker && !int.TryParse(marker, out start)) throw new AwsException("ValidationError", "The marker is invalid.");
        var size = int.TryParse(c.Query["MaxItems"], out var m) && m is >= 1 and <= 1000 ? m : 100;
        var page = items.Skip(start).Take(size).ToList();
        var more = start + page.Count < items.Count;
        return [new XElement(element, page.Select(render)), new XElement("IsTruncated", more ? "true" : "false"), more ? new XElement("Marker", start + page.Count) : null];
    }

    private object?[] ListAll<T>(AwsContext c, string kind, string element) where T : Entity
    {
        Grant(c, $"arn:aws:iam::{c.AccountId}:{kind}/*");
        var prefix = c.Query["PathPrefix"] ?? "/";
        return Page(c, element, Store(c).Read(s => s.List<T>(kind)).Where(e => e.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList(), e => Describe(c, kind, "member", e));
    }

    private static XElement Get<T>(AwsContext c, string kind, string label) where T : Entity
    {
        var e = Load<T>(c, kind, label);
        Grant(c, ArnOf(c, kind, e.Path, e.Name));
        return Describe(c, kind, label, e);
    }

    private object?[] GetUser(AwsContext c)
    {
        if (c.Query["UserName"] is null)
        {
            if (c.Principal.IsRoot)
                return [new XElement("User", new XElement("UserId", c.AccountId), new XElement("Arn", c.Principal.Arn), Date("CreateDate", c.Now))];
            if (c.Principal.UserName is null) throw new AwsException("ValidationError", "Must specify userName when calling with non-User credentials");
            var self = Store(c).Read(s => s.Get<UserEntity>("user", c.Principal.UserName)) ?? throw Missing("The user");
            Grant(c, ArnOf(c, "user", self.Path, self.Name));
            return [Describe(c, "user", "User", self)];
        }
        return [Get<UserEntity>(c, "user", "User")];
    }

    private object?[] DeleteUser(AwsContext c)
    {
        var user = Load<UserEntity>(c, "user", "User");
        Grant(c, ArnOf(c, "user", user.Path, user.Name));
        Store(c).Write(s =>
        {
            var current = s.Get<UserEntity>("user", user.Name) ?? throw Missing("The user");
            if (current.Groups.Count > 0) throw InUse("Cannot delete entity, must remove users from group first.");
            if (current.Inline.Count > 0 || current.Attached.Count > 0) throw InUse("Cannot delete entity, must detach all policies first.");
            if (s.List<AccessKey>("accesskey").Any(k => k.User == user.Name)) throw InUse("Cannot delete entity, must delete access keys first.");
            s.Delete("user", user.Name);
        });
        return [];
    }

    private object?[] DeleteEntity<T>(AwsContext c, string kind, string label) where T : Entity
    {
        var entity = Load<T>(c, kind, label);
        Grant(c, ArnOf(c, kind, entity.Path, entity.Name));
        Store(c).Write(s =>
        {
            var current = s.Get<T>(kind, entity.Name) ?? throw Missing("The " + kind);
            if (current.Inline.Count > 0 || current.Attached.Count > 0) throw InUse("Cannot delete entity, must detach all policies first.");
            if (kind == "group" && s.List<UserEntity>("user").Any(u => u.Groups.Contains(entity.Name))) throw InUse("Cannot delete entity, must remove users from group first.");
            s.Delete(kind, entity.Name);
        });
        return [];
    }

    private object?[] GetGroup(AwsContext c)
    {
        var x = Get<GroupEntity>(c, "group", "Group");
        var name = c.Query.Required("GroupName");
        var users = Store(c).Read(s => s.List<UserEntity>("user")).Where(u => u.Groups.Contains(name)).ToList();
        return [x, .. Page(c, "Users", users, u => Describe(c, "user", "member", u))];
    }

    private object?[] Membership(AwsContext c, bool add)
    {
        var group = Load<GroupEntity>(c, "group", "Group");
        Grant(c, ArnOf(c, "group", group.Path, group.Name));
        Store(c).Write(s =>
        {
            var user = s.Get<UserEntity>("user", c.Query.Required("UserName")) ?? throw Missing("The user");
            if (add) user.Groups.Add(group.Name);
            else if (!user.Groups.Remove(group.Name)) throw Missing("The membership");
            s.Put("user", user.Name, user);
        });
        return [];
    }

    private object?[] GroupsForUser(AwsContext c)
    {
        var user = Load<UserEntity>(c, "user", "User");
        Grant(c, ArnOf(c, "user", user.Path, user.Name));
        var groups = Store(c).Read(s => user.Groups.Select(g => s.Get<GroupEntity>("group", g)).OfType<GroupEntity>().ToList());
        return Page(c, "Groups", groups, g => Describe(c, "group", "member", g));
    }

    private static string Trust(string document)
    {
        var policy = Policy.Parse("trust", document);
        if (policy.Statements.Any(s => s.Principals is null || s.Resources.Count > 0))
            throw new AwsException("MalformedPolicyDocument", "A trust policy needs a principal and no resource.");
        return document;
    }

    private object?[] CreateRole(AwsContext c)
    {
        var role = new RoleEntity { Trust = Trust(c.Query.Required("AssumeRolePolicyDocument")), Description = c.Query["Description"] };
        if (int.TryParse(c.Query["MaxSessionDuration"], out var max)) role.MaxSession = CheckDuration(max);
        return Create(c, "role", "Role", role, "AROA");
    }

    private static int CheckDuration(int seconds) => seconds is >= 3600 and <= 43200 ? seconds : throw new AwsException("ValidationError", "MaxSessionDuration must be between 3600 and 43200.");

    private object?[] UpdateTrust(AwsContext c) => ChangeRole(c, r => r.Trust = Trust(c.Query.Required("PolicyDocument")));

    private object?[] UpdateRole(AwsContext c) => ChangeRole(c, r =>
    {
        if (c.Query["Description"] is { } d) r.Description = d;
        if (int.TryParse(c.Query["MaxSessionDuration"], out var max)) r.MaxSession = CheckDuration(max);
    });

    private object?[] ChangeRole(AwsContext c, Action<RoleEntity> change)
    {
        var role = Load<RoleEntity>(c, "role", "Role");
        Grant(c, ArnOf(c, "role", role.Path, role.Name));
        Store(c).Write(s =>
        {
            var current = s.Get<RoleEntity>("role", role.Name) ?? throw Missing("The role");
            change(current);
            s.Put("role", current.Name, current);
        });
        return [];
    }

    private object?[] Change(AwsContext c, string kind, Func<ServiceStore.Session, Entity, object?[]> work, bool write, params (string, string)[] conditions)
    {
        var key = kind.ToLowerInvariant();
        Entity Pick(ServiceStore.Session s)
        {
            var name = c.Query.Required(kind + "Name");
            Entity? e = key switch { "user" => s.Get<UserEntity>(key, name), "group" => s.Get<GroupEntity>(key, name), _ => s.Get<RoleEntity>(key, name) };
            return e ?? throw Missing($"The {key} with name {name}");
        }
        var known = Store(c).Read(Pick);
        Grant(c, ArnOf(c, key, known.Path, known.Name), conditions);
        if (!write) return Store(c).Read(s => work(s, Pick(s)));
        return Store(c).Write(s =>
        {
            var entity = Pick(s);
            var result = work(s, entity);
            switch (entity)
            {
                case UserEntity u: s.Put(key, u.Name, u); break;
                case GroupEntity g: s.Put(key, g.Name, g); break;
                case RoleEntity r: s.Put(key, r.Name, r); break;
            }
            return result;
        });
    }

    private object?[] Inline(AwsContext c, string kind, string action) => Change(c, kind, (_, e) =>
    {
        switch (action)
        {
            case "put":
                var document = c.Query.Required("PolicyDocument");
                Policy.Parse("inline", document);
                e.Inline[CheckName(c.Query.Required("PolicyName"), 128)] = document;
                return [];
            case "delete":
                if (!e.Inline.Remove(c.Query.Required("PolicyName"))) throw Missing("The policy");
                return [];
            case "get":
                var name = c.Query.Required("PolicyName");
                if (!e.Inline.TryGetValue(name, out var found)) throw Missing("The policy");
                return [new XElement(kind + "Name", e.Name), new XElement("PolicyName", name), new XElement("PolicyDocument", Uri.EscapeDataString(found))];
            default:
                return Page(c, "PolicyNames", e.Inline.Keys.ToList(), n => new XElement("member", n));
        }
    }, action is "put" or "delete");

    private object?[] Attach(AwsContext c, string kind, string action) => Change(c, kind, (s, e) =>
    {
        if (action == "list")
            return Page(c, "AttachedPolicies", e.Attached.ToList(), a => new XElement("member", new XElement("PolicyName", a[(a.LastIndexOf('/') + 1)..]), new XElement("PolicyArn", a)));
        var arn = c.Query.Required("PolicyArn");
        if (action == "attach")
        {
            if (BuiltInPolicies.Find(arn) is null && s.Get<ManagedPolicy>("policy", arn) is null) throw Missing($"Policy {arn}");
            e.Attached.Add(arn);
        }
        else if (!e.Attached.Remove(arn)) throw Missing($"Policy {arn}");
        return [];
    }, action != "list", c.Query["PolicyArn"] is { } p ? [("iam:PolicyARN", p)] : []);

    private object?[] Tags(AwsContext c, string kind, string action) => Change(c, kind, (_, e) =>
    {
        if (action == "tag") foreach (var t in c.Query.Structures("Tags")) e.Tags[t.Required("Key")] = t["Value"] ?? "";
        if (action == "untag") foreach (var k in c.Query.List("TagKeys")) e.Tags.Remove(k);
        if (e.Tags.Count > 50) throw new AwsException("LimitExceeded", "An entity can have at most 50 tags.", 409);
        return action == "list" ? [TagList(e.Tags), new XElement("IsTruncated", "false")] : [];
    }, action != "list");

    private object?[] BoundaryChange(AwsContext c, string kind, bool put) => Change(c, kind, (s, e) =>
    {
        if (!put) { e.Boundary = null; return []; }
        var arn = c.Query.Required("PermissionsBoundary");
        if (BuiltInPolicies.Find(arn) is null && s.Get<ManagedPolicy>("policy", arn) is null) throw Missing($"Policy {arn}");
        e.Boundary = arn;
        return [];
    }, true);

    // Managed policies

    private static XElement DescribePolicy(string element, string arn, ManagedPolicy p, int attachments) =>
        new(element, new XElement("PolicyName", p.Name), new XElement("PolicyId", p.Id), new XElement("Arn", arn), new XElement("Path", p.Path),
            new XElement("DefaultVersionId", "v" + p.Default), new XElement("AttachmentCount", attachments), new XElement("IsAttachable", "true"),
            p.Description is null ? null : new XElement("Description", p.Description), Date("CreateDate", p.Created), Date("UpdateDate", p.Updated));

    private static int Attachments(ServiceStore.Session s, string arn) =>
        s.List<UserEntity>("user").Count(e => e.Attached.Contains(arn)) + s.List<GroupEntity>("group").Count(e => e.Attached.Contains(arn)) + s.List<RoleEntity>("role").Count(e => e.Attached.Contains(arn));

    private static ManagedPolicy BuiltIn(string arn, string document) => new()
    {
        Name = arn[(arn.LastIndexOf('/') + 1)..], Id = "ANPALOCALBUILTIN0000", Path = arn.Contains("service-role/") ? "/service-role/" : "/",
        Created = DateTimeOffset.UnixEpoch, Updated = DateTimeOffset.UnixEpoch, Versions = { [1] = new PolicyVersion { Document = document, Created = DateTimeOffset.UnixEpoch } },
    };

    private (string Arn, ManagedPolicy Policy) LoadPolicy(AwsContext c)
    {
        var arn = c.Query.Required("PolicyArn");
        Grant(c, arn);
        if (BuiltInPolicies.Find(arn) is { } built) return (arn, BuiltIn(arn, built));
        return (arn, Store(c).Read(s => s.Get<ManagedPolicy>("policy", arn)) ?? throw Missing($"Policy {arn}"));
    }

    private object?[] CreatePolicy(AwsContext c)
    {
        var name = CheckName(c.Query.Required("PolicyName"), 128);
        var path = CheckPath(c.Query["Path"]);
        var arn = ArnOf(c, "policy", path, name);
        Grant(c, arn);
        var document = c.Query.Required("PolicyDocument");
        Policy.Parse(name, document);
        var policy = new ManagedPolicy { Name = name, Path = path, Id = CredentialStore.NewId("ANPA"), Description = c.Query["Description"], Created = c.Now, Updated = c.Now, Versions = { [1] = new PolicyVersion { Document = document, Created = c.Now } } };
        Store(c).Write(s =>
        {
            if (s.List<ManagedPolicy>("policy").Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) throw Conflict($"A policy called {name} already exists.");
            s.Put("policy", arn, policy);
        });
        return [DescribePolicy("Policy", arn, policy, 0)];
    }

    private object?[] GetPolicy(AwsContext c)
    {
        var (arn, policy) = LoadPolicy(c);
        return [DescribePolicy("Policy", arn, policy, Store(c).Read(s => Attachments(s, arn)))];
    }

    private static int VersionId(string id) => id.StartsWith('v') && int.TryParse(id[1..], out var n) ? n : throw new AwsException("ValidationError", "The version identifier is invalid.");

    private static XElement DescribeVersion(string element, ManagedPolicy p, int id, bool document) => new(element,
        document ? new XElement("Document", Uri.EscapeDataString(p.Versions[id].Document)) : null, new XElement("VersionId", "v" + id),
        new XElement("IsDefaultVersion", p.Default == id ? "true" : "false"), Date("CreateDate", p.Versions[id].Created));

    private object?[] GetPolicyVersion(AwsContext c)
    {
        var (_, policy) = LoadPolicy(c);
        var id = VersionId(c.Query.Required("VersionId"));
        if (!policy.Versions.ContainsKey(id)) throw Missing("The policy version");
        return [DescribeVersion("PolicyVersion", policy, id, true)];
    }

    private object?[] ListPolicyVersions(AwsContext c)
    {
        var (_, policy) = LoadPolicy(c);
        return Page(c, "Versions", policy.Versions.Keys.Reverse().ToList(), v => DescribeVersion("member", policy, v, false));
    }

    private object?[] ListPolicies(AwsContext c)
    {
        Grant(c, $"arn:aws:iam::{c.AccountId}:policy/*");
        var scope = c.Query["Scope"] ?? "All";
        var items = new List<(string Arn, ManagedPolicy Policy)>();
        if (scope != "AWS") items.AddRange(Store(c).Read(s => s.List<ManagedPolicy>("policy")).Select(p => (ArnOf(c, "policy", p.Path, p.Name), p)));
        if (scope != "Local") items.AddRange(BuiltInPolicies.All.Select(p => { var arn = "arn:aws:iam::aws:policy/" + p.Key; return (arn, BuiltIn(arn, p.Value)); }));
        var counts = Store(c).Read(s => items.ToDictionary(i => i.Arn, i => Attachments(s, i.Arn)));
        if (c.Query["OnlyAttached"] == "true") items.RemoveAll(i => counts[i.Arn] == 0);
        return Page(c, "Policies", items, i => DescribePolicy("member", i.Arn, i.Policy, counts[i.Arn]));
    }

    private object?[] EditPolicy(AwsContext c, Func<ManagedPolicy, object?[]> change)
    {
        var (arn, _) = LoadPolicy(c);
        if (BuiltInPolicies.Find(arn) is not null) throw new AwsException("AccessDenied", "Built-in policies cannot be changed.", 403);
        return Store(c).Write(s =>
        {
            var policy = s.Get<ManagedPolicy>("policy", arn) ?? throw Missing($"Policy {arn}");
            var result = change(policy);
            policy.Updated = c.Now;
            s.Put("policy", arn, policy);
            return result;
        });
    }

    private object?[] CreatePolicyVersion(AwsContext c) => EditPolicy(c, p =>
    {
        var document = c.Query.Required("PolicyDocument");
        Policy.Parse(p.Name, document);
        if (p.Versions.Count >= 5) throw new AwsException("LimitExceeded", "A managed policy can have up to 5 versions.", 409);
        var id = p.Next++;
        p.Versions[id] = new PolicyVersion { Document = document, Created = c.Now };
        if (c.Query["SetAsDefault"] == "true") p.Default = id;
        return [DescribeVersion("PolicyVersion", p, id, false)];
    });

    private object?[] DeletePolicyVersion(AwsContext c) => EditPolicy(c, p =>
    {
        var id = VersionId(c.Query.Required("VersionId"));
        if (id == p.Default) throw InUse("Cannot delete the default version of a policy.");
        if (!p.Versions.Remove(id)) throw Missing("The policy version");
        return [];
    });

    private object?[] SetDefaultVersion(AwsContext c) => EditPolicy(c, p =>
    {
        var id = VersionId(c.Query.Required("VersionId"));
        if (!p.Versions.ContainsKey(id)) throw Missing("The policy version");
        p.Default = id;
        return [];
    });

    private object?[] DeletePolicy(AwsContext c)
    {
        var (arn, _) = LoadPolicy(c);
        if (BuiltInPolicies.Find(arn) is not null) throw new AwsException("AccessDenied", "Built-in policies cannot be changed.", 403);
        Store(c).Write(s =>
        {
            var policy = s.Get<ManagedPolicy>("policy", arn) ?? throw Missing($"Policy {arn}");
            if (Attachments(s, arn) > 0) throw InUse("Cannot delete a policy attached to entities.");
            if (policy.Versions.Count > 1) throw InUse("This policy has more than one version. Before you delete a policy, you must delete the policy's versions.");
            s.Delete("policy", arn);
        });
        return [];
    }

    // Access keys

    private UserEntity KeyOwner(AwsContext c)
    {
        var name = c.Query["UserName"] ?? c.Principal.UserName ?? throw new AwsException("ValidationError", "UserName is required for this caller.");
        var user = Store(c).Read(s => s.Get<UserEntity>("user", name)) ?? throw Missing($"The user with name {name}");
        Grant(c, ArnOf(c, "user", user.Path, user.Name));
        return user;
    }

    private object?[] CreateAccessKey(AwsContext c)
    {
        var user = KeyOwner(c);
        var secret = CredentialStore.NewSecret();
        var key = new AccessKey { Id = CredentialStore.NewId("AKIA"), User = user.Name, Created = c.Now };
        key.Sealed = _credentials.Seal(secret, key.Id);
        if (Store(c).Read(s => s.List<AccessKey>("accesskey")).Count(k => k.User == user.Name) >= 2) throw new AwsException("LimitExceeded", "Cannot exceed quota for AccessKeysPerUser: 2", 409);
        _credentials.AddUserKey(c.AccountId, key);
        return [new XElement("AccessKey", new XElement("UserName", user.Name), new XElement("AccessKeyId", key.Id), new XElement("Status", "Active"), new XElement("SecretAccessKey", secret), Date("CreateDate", key.Created))];
    }

    private object?[] DeleteAccessKey(AwsContext c)
    {
        var user = KeyOwner(c);
        var id = c.Query.Required("AccessKeyId");
        Store(c).Write(s =>
        {
            if (s.Get<AccessKey>("accesskey", id)?.User != user.Name) throw Missing("The access key");
            s.Delete("accesskey", id);
        });
        _credentials.Forget(id);
        return [];
    }

    private object?[] UpdateAccessKey(AwsContext c)
    {
        var user = KeyOwner(c);
        var status = c.Query.Required("Status");
        if (status is not ("Active" or "Inactive")) throw new AwsException("ValidationError", "Status must be Active or Inactive.");
        Store(c).Write(s =>
        {
            var key = s.Get<AccessKey>("accesskey", c.Query.Required("AccessKeyId"));
            if (key?.User != user.Name) throw Missing("The access key");
            key.Active = status == "Active";
            s.Put("accesskey", key.Id, key);
        });
        return [];
    }

    private object?[] ListAccessKeys(AwsContext c)
    {
        var user = KeyOwner(c);
        var keys = Store(c).Read(s => s.List<AccessKey>("accesskey")).Where(k => k.User == user.Name).ToList();
        return Page(c, "AccessKeyMetadata", keys, k => new XElement("member", new XElement("UserName", k.User), new XElement("AccessKeyId", k.Id), new XElement("Status", k.Active ? "Active" : "Inactive"), Date("CreateDate", k.Created)));
    }

    private object?[] AccountSummary(AwsContext c)
    {
        Grant(c, "*");
        var rows = Store(c).Read(s => new (string, int)[]
        {
            ("Users", s.List<UserEntity>("user").Count), ("Groups", s.List<GroupEntity>("group").Count), ("Roles", s.List<RoleEntity>("role").Count), ("Policies", s.List<ManagedPolicy>("policy").Count),
        });
        return [new XElement("SummaryMap", rows.Select(r => new XElement("entry", new XElement("key", r.Item1), new XElement("value", r.Item2))))];
    }

    // Simulation

    private object?[] Simulate(AwsContext c, bool principal)
    {
        Grant(c, principal ? c.Query.Required("PolicySourceArn") : "*");
        var caller = Principal.Root(c.AccountId) with { IsRoot = false, Arn = $"arn:aws:iam::{c.AccountId}:user/simulated" };
        if (principal) caller = Source(c, c.Query.Required("PolicySourceArn"));
        var extra = c.Query.List("PolicyInputList").Select((d, i) => Policy.Parse($"PolicyInputList.{i + 1}", d)).ToList();
        caller = caller with { IdentityPolicies = [.. caller.IdentityPolicies, .. extra] };
        var boundary = c.Query.List("PermissionsBoundaryPolicyInputList").Select(d => Policy.Parse("boundary", d)).FirstOrDefault();
        if (boundary is not null) caller = caller with { Boundary = boundary };
        var resourcePolicy = c.Query["ResourcePolicy"] is { } rp ? Policy.Parse("ResourcePolicy", rp) : null;
        var context = c.Query.Structures("ContextEntries").ToDictionary(e => e.Required("ContextKeyName"), e => (IReadOnlyList<string>)e.List("ContextKeyValues"), StringComparer.OrdinalIgnoreCase);
        var resources = c.Query.List("ResourceArns") is { Count: > 0 } list ? list : ["*"];
        var results = new XElement("EvaluationResults");
        foreach (var action in c.Query.List("ActionNames"))
            foreach (var resource in resources)
            {
                var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest { Principal = caller, Action = action, Resource = resource, Context = context, ResourcePolicy = resourcePolicy });
                results.Add(new XElement("member", new XElement("EvalActionName", action), new XElement("EvalResourceName", resource),
                    new XElement("EvalDecision", decision.Effect switch { Effect.Allow => "allowed", Effect.ExplicitDeny => "explicitDeny", _ => "implicitDeny" }),
                    new XElement("MatchedStatements", decision.Trace.Where(t => t.Contains(" by ")).Select(t => new XElement("member", new XElement("SourcePolicyId", t)))),
                    new XElement("MissingContextValues")));
            }
        return [results, new XElement("IsTruncated", "false")];
    }

    private Principal Source(AwsContext c, string arn)
    {
        var name = arn[(arn.LastIndexOf('/') + 1)..];
        if (arn.Contains(":user/", StringComparison.Ordinal))
            return _credentials.ForUser(c.AccountId, Store(c).Read(s => s.Get<UserEntity>("user", name)) ?? throw Missing("The user"));
        var kind = arn.Contains(":role/", StringComparison.Ordinal) ? "role" : arn.Contains(":group/", StringComparison.Ordinal) ? "group" : throw new AwsException("InvalidInput", "The source must be a user, group or role.");
        Entity? entity = kind == "role" ? Store(c).Read(s => s.Get<RoleEntity>("role", name)) : Store(c).Read(s => s.Get<GroupEntity>("group", name));
        if (entity is null) throw Missing("The " + kind);
        return new Principal { AccountId = c.AccountId, Arn = arn, UserId = entity.Id, IdentityPolicies = _credentials.Policies(c.AccountId, entity) };
    }

    [GeneratedRegex(@"^[\w+=,.@-]+$")]
    private static partial Regex NamePattern();
    [GeneratedRegex(@"^(/|/[\x21-\x7e]+/)$")]
    private static partial Regex PathPattern();
}
