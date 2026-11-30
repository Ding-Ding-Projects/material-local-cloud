using System.Xml.Linq;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Iam;

public sealed record IamEntry(string Name, string Id, string Arn, string Created, string Extra);
public sealed record Decision(string Action, string Resource, string Result);

/// <summary>Identity calls against the engine. No drawing in here.</summary>
public sealed class IamOps(EngineClient client)
{
    private const string Version = "2010-05-08";

    private Task<XElement> Call(string action, params (string Key, string Value)[] parameters) =>
        client.QueryAsync("iam", action, Version, parameters.Select(p => new KeyValuePair<string, string>(p.Key, p.Value)));

    private static string Text(XElement e, string name) => e.Element(name)?.Value ?? "";

    private static List<IamEntry> Entries(XElement root, string nameElement, string idElement, string extraElement = "") =>
        root.Descendants("member").Where(m => m.Element(nameElement) is not null).Select(m => new IamEntry(Text(m, nameElement), Text(m, idElement), Text(m, "Arn"), Text(m, "CreateDate"), extraElement.Length == 0 ? "" : Text(m, extraElement))).OrderBy(e => e.Name, StringComparer.Ordinal).ToList();

    public async Task<List<IamEntry>> UsersAsync() => Entries(await Call("ListUsers"), "UserName", "UserId");
    public async Task<List<IamEntry>> RolesAsync() => Entries(await Call("ListRoles"), "RoleName", "RoleId");
    public async Task<List<IamEntry>> PoliciesAsync() => Entries(await Call("ListPolicies", ("Scope", "Local")), "PolicyName", "PolicyId", "AttachmentCount");

    public Task CreateUserAsync(string name) => Call("CreateUser", ("UserName", name));
    public Task DeleteUserAsync(string name) => Call("DeleteUser", ("UserName", name));
    public Task CreateRoleAsync(string name, string trustPolicy) => Call("CreateRole", ("RoleName", name), ("AssumeRolePolicyDocument", trustPolicy));
    public Task DeleteRoleAsync(string name) => Call("DeleteRole", ("RoleName", name));
    public Task CreatePolicyAsync(string name, string document) => Call("CreatePolicy", ("PolicyName", name), ("PolicyDocument", document));
    public Task DeletePolicyAsync(string arn) => Call("DeletePolicy", ("PolicyArn", arn));

    /// <summary>Asks the engine how it would decide each action on each resource for the principal.</summary>
    public async Task<List<Decision>> SimulateAsync(string principalArn, IReadOnlyList<string> actions, IReadOnlyList<string> resources)
    {
        var p = new List<(string, string)> { ("PolicySourceArn", principalArn) };
        for (var i = 0; i < actions.Count; i++) p.Add(($"ActionNames.member.{i + 1}", actions[i]));
        for (var i = 0; i < resources.Count; i++) p.Add(($"ResourceArns.member.{i + 1}", resources[i]));
        var root = await Call("SimulatePrincipalPolicy", p.ToArray());
        return root.Descendants("member").Where(m => m.Element("EvalActionName") is not null)
            .Select(m => new Decision(Text(m, "EvalActionName"), Text(m, "EvalResourceName"), Text(m, "EvalDecision"))).ToList();
    }

    public static string DefaultTrust(string account) => "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"arn:aws:iam::" + account + ":root\"},\"Action\":\"sts:AssumeRole\"}]}";
    public const string DefaultPolicy = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"s3:GetObject\",\"Resource\":\"*\"}]}";
}
