using System.Globalization;
using System.Xml.Linq;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Iam;

public enum IamKind { User, Group, Role }

public sealed record IamEntry(string Name, string Id, string Arn, string Created, string Path, string Extra)
{
    public override string ToString() => $"{Name}|{Id}|{Arn}|{Extra}";
}

public sealed record PolicyRef(string Name, string Arn);
public sealed record PolicyVersionInfo(string Id, bool Default, string Created);
public sealed record AccessKeyInfo(string Id, string Status, string Created);
public sealed record NewAccessKey(string Id, string Secret);
public sealed record Decision(string Action, string Resource, string Result, IReadOnlyList<string> Matched);

/// <summary>Identity calls against the engine. No drawing in here, so the checks can run them without a window.</summary>
public sealed class IamOps(EngineClient client)
{
    private const string Version = "2010-05-08";

    private Task<XElement> Call(string action, params (string Key, string Value)[] parameters) =>
        client.QueryAsync("iam", action, Version, parameters.Select(p => new KeyValuePair<string, string>(p.Key, p.Value)));

    private static string Text(XElement e, string name) => e.Element(name)?.Value ?? "";
    private static string KindName(IamKind kind) => kind.ToString();

    public static string Decode(string document) => Uri.UnescapeDataString(document.Replace("+", "%20"));

    private static List<IamEntry> Entries(XElement root, string nameElement, string idElement, string extra = "") =>
        root.Descendants("member").Where(m => m.Element(nameElement) is not null && m.Element(idElement) is not null)
            .Select(m => new IamEntry(Text(m, nameElement), Text(m, idElement), Text(m, "Arn"), Text(m, "CreateDate"), Text(m, "Path"), extra.Length == 0 ? "" : Text(m, extra)))
            .OrderBy(e => e.Name, StringComparer.Ordinal).ToList();

    // ---- lists ----------------------------------------------------------------------------------------------

    public async Task<List<IamEntry>> UsersAsync() => Entries(await Call("ListUsers"), "UserName", "UserId", "PasswordLastUsed");
    public async Task<List<IamEntry>> GroupsAsync() => Entries(await Call("ListGroups"), "GroupName", "GroupId");
    public async Task<List<IamEntry>> RolesAsync() => Entries(await Call("ListRoles"), "RoleName", "RoleId", "Description");
    public async Task<List<IamEntry>> PoliciesAsync(string scope = "All") => Entries(await Call("ListPolicies", ("Scope", scope)), "PolicyName", "PolicyId", "AttachmentCount");
    public async Task<List<IamEntry>> InstanceProfilesAsync() => Entries(await Call("ListInstanceProfiles"), "InstanceProfileName", "InstanceProfileId");

    public Task<List<IamEntry>> ListAsync(IamKind kind) => kind switch { IamKind.User => UsersAsync(), IamKind.Group => GroupsAsync(), _ => RolesAsync() };

    // ---- create and delete ----------------------------------------------------------------------------------

    public Task CreateUserAsync(string name, string path = "/") => Call("CreateUser", ("UserName", name), ("Path", path));
    public Task CreateGroupAsync(string name, string path = "/") => Call("CreateGroup", ("GroupName", name), ("Path", path));
    public Task CreateRoleAsync(string name, string trustPolicy, string description = "", int maxSessionSeconds = 3600, string path = "/")
    {
        var p = new List<(string, string)> { ("RoleName", name), ("AssumeRolePolicyDocument", trustPolicy), ("Path", path), ("MaxSessionDuration", maxSessionSeconds.ToString(CultureInfo.InvariantCulture)) };
        if (description.Length > 0) p.Add(("Description", description));
        return Call("CreateRole", p.ToArray());
    }

    public Task CreatePolicyAsync(string name, string document, string description = "") =>
        description.Length == 0 ? Call("CreatePolicy", ("PolicyName", name), ("PolicyDocument", document)) : Call("CreatePolicy", ("PolicyName", name), ("PolicyDocument", document), ("Description", description));

    public Task CreateInstanceProfileAsync(string name) => Call("CreateInstanceProfile", ("InstanceProfileName", name));
    public Task DeleteInstanceProfileAsync(string name) => Call("DeleteInstanceProfile", ("InstanceProfileName", name));

    public Task DeleteAsync(IamKind kind, string name) => Call("Delete" + KindName(kind), (KindName(kind) + "Name", name));
    public Task DeletePolicyAsync(string arn) => Call("DeletePolicy", ("PolicyArn", arn));

    // ---- details --------------------------------------------------------------------------------------------

    public async Task<XElement> GetAsync(IamKind kind, string name)
    {
        var root = await Call("Get" + KindName(kind), (KindName(kind) + "Name", name));
        return root.Descendants(KindName(kind)).FirstOrDefault() ?? root;
    }

    /// <summary>The trust policy of a role as JSON text.</summary>
    public async Task<string> TrustAsync(string role) => Decode(Text(await GetAsync(IamKind.Role, role), "AssumeRolePolicyDocument"));
    public Task SetTrustAsync(string role, string document) => Call("UpdateAssumeRolePolicy", ("RoleName", role), ("PolicyDocument", document));
    public Task UpdateRoleAsync(string role, string description, int maxSessionSeconds) => Call("UpdateRole", ("RoleName", role), ("Description", description), ("MaxSessionDuration", maxSessionSeconds.ToString(CultureInfo.InvariantCulture)));

    // ---- permissions ----------------------------------------------------------------------------------------

    public async Task<List<PolicyRef>> AttachedAsync(IamKind kind, string name)
    {
        var root = await Call("ListAttached" + KindName(kind) + "Policies", (KindName(kind) + "Name", name));
        return root.Descendants("member").Where(m => m.Element("PolicyArn") is not null).Select(m => new PolicyRef(Text(m, "PolicyName"), Text(m, "PolicyArn"))).OrderBy(p => p.Name, StringComparer.Ordinal).ToList();
    }

    public Task AttachAsync(IamKind kind, string name, string policyArn) => Call("Attach" + KindName(kind) + "Policy", (KindName(kind) + "Name", name), ("PolicyArn", policyArn));
    public Task DetachAsync(IamKind kind, string name, string policyArn) => Call("Detach" + KindName(kind) + "Policy", (KindName(kind) + "Name", name), ("PolicyArn", policyArn));

    public async Task<List<string>> InlineNamesAsync(IamKind kind, string name)
    {
        var root = await Call("List" + KindName(kind) + "Policies", (KindName(kind) + "Name", name));
        return root.Descendants("PolicyNames").Descendants("member").Select(m => m.Value).Order(StringComparer.Ordinal).ToList();
    }

    public async Task<string> InlineAsync(IamKind kind, string name, string policy) =>
        Decode((await Call("Get" + KindName(kind) + "Policy", (KindName(kind) + "Name", name), ("PolicyName", policy))).Descendants("PolicyDocument").FirstOrDefault()?.Value ?? "");

    public Task PutInlineAsync(IamKind kind, string name, string policy, string document) => Call("Put" + KindName(kind) + "Policy", (KindName(kind) + "Name", name), ("PolicyName", policy), ("PolicyDocument", document));
    public Task DeleteInlineAsync(IamKind kind, string name, string policy) => Call("Delete" + KindName(kind) + "Policy", (KindName(kind) + "Name", name), ("PolicyName", policy));

    public async Task<string?> BoundaryAsync(IamKind kind, string name) =>
        (await GetAsync(kind, name)).Descendants("PermissionsBoundaryArn").FirstOrDefault()?.Value is { Length: > 0 } arn ? arn : null;

    public Task SetBoundaryAsync(IamKind kind, string name, string? policyArn) =>
        policyArn is null ? Call("Delete" + KindName(kind) + "PermissionsBoundary", (KindName(kind) + "Name", name)) : Call("Put" + KindName(kind) + "PermissionsBoundary", (KindName(kind) + "Name", name), ("PermissionsBoundary", policyArn));

    // ---- tags -----------------------------------------------------------------------------------------------

    public async Task<Dictionary<string, string>> TagsAsync(IamKind kind, string name)
    {
        var root = await Call("List" + KindName(kind) + "Tags", (KindName(kind) + "Name", name));
        return root.Descendants("member").Where(m => m.Element("Key") is not null).ToDictionary(m => Text(m, "Key"), m => Text(m, "Value"), StringComparer.Ordinal);
    }

    public async Task SetTagsAsync(IamKind kind, string name, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var current = await TagsAsync(kind, name);
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Keys.Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0) await Call("Untag" + KindName(kind), new[] { (KindName(kind) + "Name", name) }.Concat(remove.Select((k, i) => ($"TagKeys.member.{i + 1}", k))).ToArray());
        if (keep.Count > 0)
            await Call("Tag" + KindName(kind), new[] { (KindName(kind) + "Name", name) }.Concat(keep.SelectMany((t, i) => new[] { ($"Tags.member.{i + 1}.Key", t.Key), ($"Tags.member.{i + 1}.Value", t.Value) })).ToArray());
    }

    // ---- membership -----------------------------------------------------------------------------------------

    public async Task<List<string>> GroupsForUserAsync(string user) =>
        (await Call("ListGroupsForUser", ("UserName", user))).Descendants("member").Select(m => Text(m, "GroupName")).Where(n => n.Length > 0).Order(StringComparer.Ordinal).ToList();

    public async Task<List<string>> MembersAsync(string group) =>
        (await Call("GetGroup", ("GroupName", group))).Descendants("Users").Descendants("member").Select(m => Text(m, "UserName")).Where(n => n.Length > 0).Order(StringComparer.Ordinal).ToList();

    public Task AddToGroupAsync(string user, string group) => Call("AddUserToGroup", ("UserName", user), ("GroupName", group));
    public Task RemoveFromGroupAsync(string user, string group) => Call("RemoveUserFromGroup", ("UserName", user), ("GroupName", group));

    // ---- access keys ----------------------------------------------------------------------------------------

    public async Task<List<AccessKeyInfo>> AccessKeysAsync(string user) =>
        (await Call("ListAccessKeys", ("UserName", user))).Descendants("member").Where(m => m.Element("AccessKeyId") is not null).Select(m => new AccessKeyInfo(Text(m, "AccessKeyId"), Text(m, "Status"), Text(m, "CreateDate"))).ToList();

    public async Task<NewAccessKey> CreateAccessKeyAsync(string user)
    {
        var key = (await Call("CreateAccessKey", ("UserName", user))).Descendants("AccessKey").First();
        return new NewAccessKey(Text(key, "AccessKeyId"), Text(key, "SecretAccessKey"));
    }

    public Task SetAccessKeyStatusAsync(string user, string keyId, bool active) => Call("UpdateAccessKey", ("UserName", user), ("AccessKeyId", keyId), ("Status", active ? "Active" : "Inactive"));
    public Task DeleteAccessKeyAsync(string user, string keyId) => Call("DeleteAccessKey", ("UserName", user), ("AccessKeyId", keyId));

    // ---- managed policy versions ----------------------------------------------------------------------------

    public async Task<List<PolicyVersionInfo>> VersionsAsync(string arn) =>
        (await Call("ListPolicyVersions", ("PolicyArn", arn))).Descendants("member").Where(m => m.Element("VersionId") is not null)
            .Select(m => new PolicyVersionInfo(Text(m, "VersionId"), Text(m, "IsDefaultVersion") == "true", Text(m, "CreateDate"))).OrderByDescending(v => v.Id.Length).ThenByDescending(v => v.Id, StringComparer.Ordinal).ToList();

    public async Task<string> VersionDocumentAsync(string arn, string versionId) =>
        Decode((await Call("GetPolicyVersion", ("PolicyArn", arn), ("VersionId", versionId))).Descendants("Document").FirstOrDefault()?.Value ?? "");

    public Task NewVersionAsync(string arn, string document, bool makeDefault) => Call("CreatePolicyVersion", ("PolicyArn", arn), ("PolicyDocument", document), ("SetAsDefault", makeDefault ? "true" : "false"));
    public Task SetDefaultVersionAsync(string arn, string versionId) => Call("SetDefaultPolicyVersion", ("PolicyArn", arn), ("VersionId", versionId));
    public Task DeleteVersionAsync(string arn, string versionId) => Call("DeletePolicyVersion", ("PolicyArn", arn), ("VersionId", versionId));

    // ---- instance profiles ----------------------------------------------------------------------------------

    public async Task<List<string>> ProfileRolesAsync(string profile) =>
        (await Call("GetInstanceProfile", ("InstanceProfileName", profile))).Descendants("Roles").Descendants("member").Select(m => Text(m, "RoleName")).Where(n => n.Length > 0).Order(StringComparer.Ordinal).ToList();

    public Task AddRoleToProfileAsync(string profile, string role) => Call("AddRoleToInstanceProfile", ("InstanceProfileName", profile), ("RoleName", role));
    public Task RemoveRoleFromProfileAsync(string profile, string role) => Call("RemoveRoleFromInstanceProfile", ("InstanceProfileName", profile), ("RoleName", role));

    // ---- simulation -----------------------------------------------------------------------------------------

    /// <summary>Asks the engine how it would decide each action on each resource for the principal.</summary>
    public async Task<List<Decision>> SimulateAsync(string principalArn, IReadOnlyList<string> actions, IReadOnlyList<string> resources, string? extraPolicy = null, string? boundary = null)
    {
        var p = new List<(string, string)> { ("PolicySourceArn", principalArn) };
        for (var i = 0; i < actions.Count; i++) p.Add(($"ActionNames.member.{i + 1}", actions[i]));
        for (var i = 0; i < resources.Count; i++) p.Add(($"ResourceArns.member.{i + 1}", resources[i]));
        if (!string.IsNullOrWhiteSpace(extraPolicy)) p.Add(("PolicyInputList.member.1", extraPolicy));
        if (!string.IsNullOrWhiteSpace(boundary)) p.Add(("PermissionsBoundaryPolicyInputList.member.1", boundary));
        var root = await Call("SimulatePrincipalPolicy", p.ToArray());
        return root.Descendants("EvaluationResults").Descendants("member").Where(m => m.Element("EvalActionName") is not null)
            .Select(m => new Decision(Text(m, "EvalActionName"), Text(m, "EvalResourceName"), Text(m, "EvalDecision"), m.Descendants("SourcePolicyId").Select(x => x.Value).ToList())).ToList();
    }

    public static string DefaultTrust(string account) => "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"arn:aws:iam::" + account + ":root\"},\"Action\":\"sts:AssumeRole\"}]}";
    public const string DefaultPolicy = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"s3:GetObject\",\"Resource\":\"*\"}]}";
    public static string ServiceTrust(string service) => "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":{\"Service\":\"" + service + "\"},\"Action\":\"sts:AssumeRole\"}]}";
}
