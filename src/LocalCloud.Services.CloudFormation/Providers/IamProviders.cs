using System.Text.Json.Nodes;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.CloudFormation.Providers;

/// <summary>Shared work of the IAM entity types: inline policies, managed policy attachments, tags and boundaries.</summary>
public abstract class IamEntityProvider(string kind) : ResourceProvider
{
    protected string Kind => kind;
    protected string NameProp => kind + "Name";

    protected static List<KeyValuePair<string, string>> L(params (string, string?)[] values) => values.Where(v => v.Item2 is not null).Select(v => new KeyValuePair<string, string>(v.Item1, v.Item2!)).ToList();

    protected string NameOf(ProviderContext c) => c.Text(NameProp) ?? c.NameHint;

    protected async Task Sync(ProviderContext c, string name, JsonObject? previous)
    {
        var managed = Added(previous?.Array("ManagedPolicyArns"), c.Array("ManagedPolicyArns"));
        foreach (var arn in Removed(previous?.Array("ManagedPolicyArns"), c.Array("ManagedPolicyArns")))
            await c.Query("iam", $"Detach{kind}Policy", L((NameProp, name), ("PolicyArn", Template.Evaluator.Text(arn))));
        foreach (var arn in managed) await c.Query("iam", $"Attach{kind}Policy", L((NameProp, name), ("PolicyArn", Template.Evaluator.Text(arn))));
        var oldPolicies = previous?.Array("Policies")?.OfType<JsonObject>().ToDictionary(p => Template.Evaluator.Text(p["PolicyName"]), p => p) ?? [];
        var newPolicies = c.Array("Policies")?.OfType<JsonObject>().ToDictionary(p => Template.Evaluator.Text(p["PolicyName"]), p => p) ?? [];
        foreach (var gone in oldPolicies.Keys.Except(newPolicies.Keys)) await c.Query("iam", $"Delete{kind}Policy", L((NameProp, name), ("PolicyName", gone)));
        foreach (var (policyName, p) in newPolicies)
            if (!oldPolicies.TryGetValue(policyName, out var old) || !Same(old["PolicyDocument"], p["PolicyDocument"]))
                await c.Query("iam", $"Put{kind}Policy", L((NameProp, name), ("PolicyName", policyName), ("PolicyDocument", Document(p["PolicyDocument"]))));
    }

    protected async Task SyncTags(ProviderContext c, string name, JsonObject? previous)
    {
        if (kind == "Group") return;
        var removed = Removed(previous?.Array("Tags"), c.Array("Tags")).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Key"])).Except((c.Array("Tags") ?? []).OfType<JsonObject>().Select(t => Template.Evaluator.Text(t["Key"]))).ToList();
        if (removed.Count > 0)
        {
            var parameters = L((NameProp, name));
            Members(parameters, "TagKeys", removed);
            await c.Query("iam", $"Untag{kind}", parameters);
        }
        if (Added(previous?.Array("Tags"), c.Array("Tags")).Count > 0)
        {
            var parameters = L((NameProp, name));
            QueryTags(parameters, "Tags", c.Array("Tags"));
            await c.Query("iam", $"Tag{kind}", parameters);
        }
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try
        {
            var attached = await c.Query("iam", $"ListAttached{kind}Policies", L((NameProp, physical)));
            foreach (var arn in attached.Descendants().Where(e => e.Name.LocalName == "PolicyArn")) await c.Query("iam", $"Detach{kind}Policy", L((NameProp, physical), ("PolicyArn", arn.Value)));
            var inline = await c.Query("iam", $"List{kind}Policies", L((NameProp, physical)));
            foreach (var n in inline.Descendants().Where(e => e.Name.LocalName == "member" && !e.HasElements).Select(e => e.Value).ToList())
                await c.Query("iam", $"Delete{kind}Policy", L((NameProp, physical), ("PolicyName", n)));
            await Cleanup(c, physical);
            await c.Query("iam", $"Delete{kind}", L((NameProp, physical)));
        }
        catch (AwsException e) when (Missing(e)) { }
    }

    protected virtual Task Cleanup(ProviderContext c, string physical) => Task.CompletedTask;

    /// <summary>A generated name that already exists means an earlier attempt created it before the engine stopped.</summary>
    protected async Task<ProviderResult> Existing(ProviderContext c, string name, AwsException original) =>
        await ReadAsync(c, name, c.Properties) ?? throw original;

    protected static string Field(XElement response, string name) => response.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";
}

public sealed class IamRoleProvider : IamEntityProvider
{
    public IamRoleProvider() : base("Role") { }
    public override string Type => "AWS::IAM::Role";
    public override IReadOnlyCollection<string> Attributes => ["Arn", "RoleId"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("AssumeRolePolicyDocument", true), P("RoleName", false, true), P("Path", false, true), P("Description"), P("MaxSessionDuration"),
        P("ManagedPolicyArns"), P("Policies"), P("PermissionsBoundary"), P("Tags"));

    private static ProviderResult Result(string name, XElement role) => new() { Physical = name, Attributes = { ["Arn"] = Field(role, "Arn"), ["RoleId"] = Field(role, "RoleId") } };

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = NameOf(c);
        var p = L(("RoleName", name), ("AssumeRolePolicyDocument", Document(c.Properties["AssumeRolePolicyDocument"])), ("Path", c.Text("Path")), ("Description", c.Text("Description")),
            ("MaxSessionDuration", c.Text("MaxSessionDuration")), ("PermissionsBoundary", c.Text("PermissionsBoundary")));
        QueryTags(p, "Tags", c.Array("Tags"));
        XElement role;
        try { role = await c.Query("iam", "CreateRole", p); }
        catch (AwsException e) when (e.Code == "EntityAlreadyExists" && c.Text("RoleName") is null) { return await Existing(c, name, e); }
        await Sync(c, name, null);
        return Result(name, role);
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        if (!Same(previous["AssumeRolePolicyDocument"], c.Properties["AssumeRolePolicyDocument"]))
            await c.Query("iam", "UpdateAssumeRolePolicy", L(("RoleName", physical), ("PolicyDocument", Document(c.Properties["AssumeRolePolicyDocument"]))));
        if (!Same(previous["Description"], c.Properties["Description"]) || !Same(previous["MaxSessionDuration"], c.Properties["MaxSessionDuration"]))
            await c.Query("iam", "UpdateRole", L(("RoleName", physical), ("Description", c.Text("Description") ?? ""), ("MaxSessionDuration", c.Text("MaxSessionDuration") ?? "3600")));
        if (!Same(previous["PermissionsBoundary"], c.Properties["PermissionsBoundary"]))
        {
            if (c.Text("PermissionsBoundary") is { } boundary) await c.Query("iam", "PutRolePermissionsBoundary", L(("RoleName", physical), ("PermissionsBoundary", boundary)));
            else await c.Query("iam", "DeleteRolePermissionsBoundary", L(("RoleName", physical)));
        }
        await Sync(c, physical, previous);
        await SyncTags(c, physical, previous);
        return (await ReadAsync(c, physical, c.Properties))!;
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => Result(physical, await c.Query("iam", "GetRole", L(("RoleName", physical)))));

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var role = await Absent(() => c.Query("iam", "GetRole", L(("RoleName", physical))));
        if (role is null) return null;
        var actual = new JsonObject
        {
            ["AssumeRolePolicyDocument"] = JsonNode.Parse(Uri.UnescapeDataString(Field(role, "AssumeRolePolicyDocument"))),
            ["Path"] = Field(role, "Path"), ["MaxSessionDuration"] = Field(role, "MaxSessionDuration"),
        };
        if (properties["Description"] is not null) actual["Description"] = Field(role, "Description");
        if (properties["ManagedPolicyArns"] is not null)
            actual["ManagedPolicyArns"] = new JsonArray((await c.Query("iam", "ListAttachedRolePolicies", L(("RoleName", physical)))).Descendants().Where(e => e.Name.LocalName == "PolicyArn").Select(e => (JsonNode?)e.Value).ToArray());
        return actual;
    }
}

public sealed class IamUserProvider : IamEntityProvider
{
    public IamUserProvider() : base("User") { }
    public override string Type => "AWS::IAM::User";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("UserName", false, true), P("Path", false, true), P("Groups"), P("ManagedPolicyArns"), P("Policies"), P("PermissionsBoundary"), P("Tags"));

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = NameOf(c);
        var p = L(("UserName", name), ("Path", c.Text("Path")), ("PermissionsBoundary", c.Text("PermissionsBoundary")));
        QueryTags(p, "Tags", c.Array("Tags"));
        XElement user;
        try { user = await c.Query("iam", "CreateUser", p); }
        catch (AwsException e) when (e.Code == "EntityAlreadyExists" && c.Text("UserName") is null) { return await Existing(c, name, e); }
        await Sync(c, name, null);
        foreach (var g in c.Array("Groups") ?? []) await c.Query("iam", "AddUserToGroup", L(("GroupName", Template.Evaluator.Text(g)), ("UserName", name)));
        return new ProviderResult { Physical = name, Attributes = { ["Arn"] = Field(user, "Arn") } };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        foreach (var g in Removed(previous.Array("Groups"), c.Array("Groups"))) await c.Query("iam", "RemoveUserFromGroup", L(("GroupName", Template.Evaluator.Text(g)), ("UserName", physical)));
        foreach (var g in Added(previous.Array("Groups"), c.Array("Groups"))) await c.Query("iam", "AddUserToGroup", L(("GroupName", Template.Evaluator.Text(g)), ("UserName", physical)));
        if (!Same(previous["PermissionsBoundary"], c.Properties["PermissionsBoundary"]))
        {
            if (c.Text("PermissionsBoundary") is { } boundary) await c.Query("iam", "PutUserPermissionsBoundary", L(("UserName", physical), ("PermissionsBoundary", boundary)));
            else await c.Query("iam", "DeleteUserPermissionsBoundary", L(("UserName", physical)));
        }
        await Sync(c, physical, previous);
        await SyncTags(c, physical, previous);
        return (await ReadAsync(c, physical, c.Properties))!;
    }

    protected override async Task Cleanup(ProviderContext c, string physical)
    {
        var groups = await c.Query("iam", "ListGroupsForUser", L(("UserName", physical)));
        foreach (var g in groups.Descendants().Where(e => e.Name.LocalName == "GroupName").Select(e => e.Value).ToList()) await c.Query("iam", "RemoveUserFromGroup", L(("GroupName", g), ("UserName", physical)));
        var keys = await c.Query("iam", "ListAccessKeys", L(("UserName", physical)));
        foreach (var k in keys.Descendants().Where(e => e.Name.LocalName == "AccessKeyId").Select(e => e.Value).ToList()) await c.Query("iam", "DeleteAccessKey", L(("UserName", physical), ("AccessKeyId", k)));
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => new ProviderResult { Physical = physical, Attributes = { ["Arn"] = Field(await c.Query("iam", "GetUser", L(("UserName", physical))), "Arn") } });

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var user = await Absent(() => c.Query("iam", "GetUser", L(("UserName", physical))));
        if (user is null) return null;
        var actual = new JsonObject { ["Path"] = Field(user, "Path") };
        if (properties["ManagedPolicyArns"] is not null)
            actual["ManagedPolicyArns"] = new JsonArray((await c.Query("iam", "ListAttachedUserPolicies", L(("UserName", physical)))).Descendants().Where(e => e.Name.LocalName == "PolicyArn").Select(e => (JsonNode?)e.Value).ToArray());
        return actual;
    }
}

public sealed class IamGroupProvider : IamEntityProvider
{
    public IamGroupProvider() : base("Group") { }
    public override string Type => "AWS::IAM::Group";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("GroupName", false, true), P("Path", false, true), P("ManagedPolicyArns"), P("Policies"));

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = NameOf(c);
        XElement group;
        try { group = await c.Query("iam", "CreateGroup", L(("GroupName", name), ("Path", c.Text("Path")))); }
        catch (AwsException e) when (e.Code == "EntityAlreadyExists" && c.Text("GroupName") is null) { return await Existing(c, name, e); }
        await Sync(c, name, null);
        return new ProviderResult { Physical = name, Attributes = { ["Arn"] = Field(group, "Arn") } };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Sync(c, physical, previous);
        return (await ReadAsync(c, physical, c.Properties))!;
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => new ProviderResult { Physical = physical, Attributes = { ["Arn"] = Field(await c.Query("iam", "GetGroup", L(("GroupName", physical))), "Arn") } });
}

/// <summary>AWS::IAM::InstanceProfile: a container for one role that instances can assume.</summary>
public sealed class IamInstanceProfileProvider : ResourceProvider
{
    public override string Type => "AWS::IAM::InstanceProfile";
    public override IReadOnlyCollection<string> Attributes => ["Arn"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("Roles", true), P("InstanceProfileName", false, true), P("Path", false, true));

    private static List<KeyValuePair<string, string>> L(params (string, string?)[] values) => values.Where(v => v.Item2 is not null).Select(v => new KeyValuePair<string, string>(v.Item1, v.Item2!)).ToList();

    private static ProviderResult Result(string name, XElement profile) => new()
    {
        Physical = name, Attributes = { ["Arn"] = profile.Descendants().FirstOrDefault(e => e.Name.LocalName == "Arn")?.Value ?? "" },
    };

    private static List<string> RolesOf(JsonObject properties) => (properties.Array("Roles") ?? []).Select(r => Template.Evaluator.Text(r)).ToList();

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("InstanceProfileName") ?? c.NameHint;
        XElement profile;
        try { profile = await c.Query("iam", "CreateInstanceProfile", L(("InstanceProfileName", name), ("Path", c.Text("Path")))); }
        catch (AwsException e) when (e.Code == "EntityAlreadyExists" && c.Text("InstanceProfileName") is null) { return await ReadAsync(c, name, c.Properties) ?? throw new AwsException(e.Code, e.Message, e.Status); }
        await Sync(c, name, []);
        return Result(name, profile);
    }

    private static async Task Sync(ProviderContext c, string name, List<string> before)
    {
        var now = RolesOf(c.Properties);
        foreach (var role in before.Except(now)) await c.Query("iam", "RemoveRoleFromInstanceProfile", L(("InstanceProfileName", name), ("RoleName", role)));
        foreach (var role in now.Except(before)) await c.Query("iam", "AddRoleToInstanceProfile", L(("InstanceProfileName", name), ("RoleName", role)));
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await Sync(c, physical, RolesOf(previous));
        return (await ReadAsync(c, physical, c.Properties))!;
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        try
        {
            foreach (var role in RolesOf(properties)) 
            {
                try { await c.Query("iam", "RemoveRoleFromInstanceProfile", L(("InstanceProfileName", physical), ("RoleName", role))); }
                catch (AwsException e) when (Missing(e)) { }
            }
            await c.Query("iam", "DeleteInstanceProfile", L(("InstanceProfileName", physical)));
        }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => Result(physical, await c.Query("iam", "GetInstanceProfile", L(("InstanceProfileName", physical)))));

    public override async Task<JsonObject?> ActualAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var profile = await Absent(() => c.Query("iam", "GetInstanceProfile", L(("InstanceProfileName", physical))));
        if (profile is null) return null;
        var roles = profile.Descendants().Where(e => e.Name.LocalName == "Roles").SelectMany(r => r.Elements()).Select(m => m.Elements().FirstOrDefault(x => x.Name.LocalName == "RoleName")?.Value ?? "").Where(x => x.Length > 0).ToList();
        return new JsonObject { ["Roles"] = new JsonArray(roles.Order(StringComparer.Ordinal).Select(r => (JsonNode?)r).ToArray()) };
    }
}

/// <summary>AWS::IAM::Policy: an inline policy put on roles, users and groups. Its identifier is the policy name.</summary>
public sealed class IamInlinePolicyProvider : ResourceProvider
{
    public override string Type => "AWS::IAM::Policy";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("PolicyName", true, true), P("PolicyDocument", true), P("Roles"), P("Users"), P("Groups"));

    private static readonly (string Property, string Kind)[] Targets = [("Roles", "Role"), ("Users", "User"), ("Groups", "Group")];

    private static List<KeyValuePair<string, string>> L(params (string, string)[] values) => values.Select(v => new KeyValuePair<string, string>(v.Item1, v.Item2)).ToList();

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("PolicyName")!;
        if ((c.Array("Roles")?.Count ?? 0) + (c.Array("Users")?.Count ?? 0) + (c.Array("Groups")?.Count ?? 0) == 0) throw new AwsException("ValidationError", "AWS::IAM::Policy needs at least one of Roles, Users or Groups.");
        foreach (var (property, kind) in Targets)
            foreach (var t in c.Array(property) ?? [])
                await c.Query("iam", $"Put{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(t)), ("PolicyName", name), ("PolicyDocument", Document(c.Properties["PolicyDocument"]))));
        return new ProviderResult { Physical = name };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        foreach (var (property, kind) in Targets)
        {
            foreach (var gone in Removed(previous.Array(property), c.Array(property)))
                await Absent(async () => { await c.Query("iam", $"Delete{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(gone)), ("PolicyName", physical))); return new object(); });
            var documentChanged = !Same(previous["PolicyDocument"], c.Properties["PolicyDocument"]);
            foreach (var t in documentChanged ? (c.Array(property) ?? []).ToList() : Added(previous.Array(property), c.Array(property)))
                await c.Query("iam", $"Put{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(t)), ("PolicyName", physical), ("PolicyDocument", Document(c.Properties["PolicyDocument"]))));
        }
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        foreach (var (property, kind) in Targets)
            foreach (var t in properties.Array(property) ?? [])
                await Absent(async () => { await c.Query("iam", $"Delete{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(t)), ("PolicyName", physical))); return new object(); });
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        foreach (var (property, kind) in Targets)
            foreach (var t in c.Array(property) ?? [])
                if (await Absent(() => c.Query("iam", $"Get{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(t)), ("PolicyName", physical))))  is null) return null;
        return new ProviderResult { Physical = physical };
    }
}

public sealed class IamManagedPolicyProvider : ResourceProvider
{
    public override string Type => "AWS::IAM::ManagedPolicy";
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("PolicyDocument", true), P("ManagedPolicyName", false, true), P("Path", false, true), P("Description", false, true), P("Roles"), P("Users"), P("Groups"));

    private static readonly (string Property, string Kind)[] Targets = [("Roles", "Role"), ("Users", "User"), ("Groups", "Group")];
    private static List<KeyValuePair<string, string>> L(params (string, string?)[] values) => values.Where(v => v.Item2 is not null).Select(v => new KeyValuePair<string, string>(v.Item1, v.Item2!)).ToList();

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var name = c.Text("ManagedPolicyName") ?? c.NameHint;
        var created = await c.Query("iam", "CreatePolicy", L(("PolicyName", name), ("PolicyDocument", Document(c.Properties["PolicyDocument"])), ("Path", c.Text("Path")), ("Description", c.Text("Description"))));
        var arn = created.Descendants().First(e => e.Name.LocalName == "Arn").Value;
        foreach (var (property, kind) in Targets)
            foreach (var t in c.Array(property) ?? []) await c.Query("iam", $"Attach{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(t)), ("PolicyArn", arn)));
        return new ProviderResult { Physical = arn };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        if (!Same(previous["PolicyDocument"], c.Properties["PolicyDocument"]))
        {
            var versions = await c.Query("iam", "ListPolicyVersions", L(("PolicyArn", physical)));
            var old = versions.Descendants().Where(e => e.Name.LocalName == "member" && e.Element(e.Name.Namespace + "IsDefaultVersion")?.Value == "false").Select(e => e.Element(e.Name.Namespace + "VersionId")!.Value).ToList();
            if (versions.Descendants().Count(e => e.Name.LocalName == "VersionId") >= 5 && old.Count > 0) await c.Query("iam", "DeletePolicyVersion", L(("PolicyArn", physical), ("VersionId", old[0])));
            await c.Query("iam", "CreatePolicyVersion", L(("PolicyArn", physical), ("PolicyDocument", Document(c.Properties["PolicyDocument"])), ("SetAsDefault", "true")));
        }
        foreach (var (property, kind) in Targets)
        {
            foreach (var gone in Removed(previous.Array(property), c.Array(property))) await c.Query("iam", $"Detach{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(gone)), ("PolicyArn", physical)));
            foreach (var t in Added(previous.Array(property), c.Array(property))) await c.Query("iam", $"Attach{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(t)), ("PolicyArn", physical)));
        }
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties)
    {
        foreach (var (property, kind) in Targets)
            foreach (var t in properties.Array(property) ?? [])
                await Absent(async () => { await c.Query("iam", $"Detach{kind}Policy", L(($"{kind}Name", Template.Evaluator.Text(t)), ("PolicyArn", physical))); return new object(); });
        try
        {
            var versions = await c.Query("iam", "ListPolicyVersions", L(("PolicyArn", physical)));
            foreach (var v in versions.Descendants().Where(e => e.Name.LocalName == "member" && e.Element(e.Name.Namespace + "IsDefaultVersion")?.Value == "false").Select(e => e.Element(e.Name.Namespace + "VersionId")!.Value).ToList())
                await c.Query("iam", "DeletePolicyVersion", L(("PolicyArn", physical), ("VersionId", v)));
            await c.Query("iam", "DeletePolicy", L(("PolicyArn", physical)));
        }
        catch (AwsException e) when (Missing(e)) { }
    }

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Query("iam", "GetPolicy", L(("PolicyArn", physical))); return new ProviderResult { Physical = physical }; });
}

public sealed class IamAccessKeyProvider : ResourceProvider
{
    public override string Type => "AWS::IAM::AccessKey";
    public override IReadOnlyCollection<string> Attributes => ["SecretAccessKey"];
    public override IReadOnlyCollection<string> Sensitive => ["SecretAccessKey"];
    public override IReadOnlyDictionary<string, Prop> Properties { get; } = Schema(P("UserName", true, true), P("Status"), P("Serial", false, true));

    private static List<KeyValuePair<string, string>> L(params (string, string)[] values) => values.Select(v => new KeyValuePair<string, string>(v.Item1, v.Item2)).ToList();

    public override async Task<ProviderResult> CreateAsync(ProviderContext c)
    {
        var user = c.Text("UserName")!;
        var created = await c.Query("iam", "CreateAccessKey", L(("UserName", user)));
        string Get(string n) => created.Descendants().First(e => e.Name.LocalName == n).Value;
        var id = Get("AccessKeyId");
        if (c.Text("Status") is "Inactive") await c.Query("iam", "UpdateAccessKey", L(("UserName", user), ("AccessKeyId", id), ("Status", "Inactive")));
        return new ProviderResult { Physical = id, Attributes = { ["SecretAccessKey"] = Get("SecretAccessKey") } };
    }

    public override async Task<ProviderResult> UpdateAsync(ProviderContext c, JsonObject previous, string physical)
    {
        await c.Query("iam", "UpdateAccessKey", L(("UserName", c.Text("UserName")!), ("AccessKeyId", physical), ("Status", c.Text("Status") ?? "Active")));
        return new ProviderResult { Physical = physical };
    }

    public override async Task DeleteAsync(ProviderContext c, string physical, JsonObject properties) =>
        await Absent(async () => { await c.Query("iam", "DeleteAccessKey", L(("UserName", Template.Evaluator.Text(properties["UserName"])), ("AccessKeyId", physical))); return new object(); });

    public override async Task<ProviderResult?> ReadAsync(ProviderContext c, string physical, JsonObject properties)
    {
        var keys = await Absent(() => c.Query("iam", "ListAccessKeys", L(("UserName", Template.Evaluator.Text(properties["UserName"])))));
        return keys is not null && keys.Descendants().Any(e => e.Name.LocalName == "AccessKeyId" && e.Value == physical) ? new ProviderResult { Physical = physical } : null;
    }
}
