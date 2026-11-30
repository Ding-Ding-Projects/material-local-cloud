using LocalCloud.Desktop.Pages.Iam;
using LocalCloud.Desktop.Pages.Kit;

namespace LocalCloud.Desktop.PageChecks;

internal static class IamChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new IamOps(run.Root);
        var account = run.Connection.Account;
        T.Check("trust and policy templates pass the structure check", PolicyCheck.Validate(IamOps.DefaultTrust(account), PolicyKind.Trust).Count == 0 && PolicyCheck.Validate(IamOps.DefaultPolicy).All(i => !i.IsError) && PolicyCheck.Validate(IamOps.ServiceTrust("ec2.amazonaws.com"), PolicyKind.Trust).Count == 0);

        // Users and keys.
        await ops.CreateUserAsync("alice");
        await ops.CreateUserAsync("bob", "/team/");
        var users = await ops.UsersAsync();
        T.Check("created users are listed with ARNs", users.Any(u => u.Name == "alice" && u.Arn.EndsWith(":user/alice", StringComparison.Ordinal)) && users.Any(u => u.Name == "bob" && u.Path == "/team/"));
        T.Check("a duplicate user is refused", await T.Throws(() => ops.CreateUserAsync("alice"), "EntityAlreadyExists"));
        T.Check("a bad user name is refused", await T.Throws(() => ops.CreateUserAsync("bad name")));
        var key = await ops.CreateAccessKeyAsync("alice");
        T.Check("a new access key shows its secret once", key.Id.StartsWith("AKIA", StringComparison.Ordinal) && key.Secret.Length >= 30);
        var keys = await ops.AccessKeysAsync("alice");
        T.Check("the key is listed active without its secret", keys.Single().Id == key.Id && keys.Single().Status == "Active");
        await ops.SetAccessKeyStatusAsync("alice", key.Id, false);
        T.Check("a key can be deactivated", (await ops.AccessKeysAsync("alice")).Single().Status == "Inactive");
        await ops.SetAccessKeyStatusAsync("alice", key.Id, true);

        // Groups.
        await ops.CreateGroupAsync("admins");
        await ops.AddToGroupAsync("alice", "admins");
        T.Check("a user joins a group", (await ops.GroupsForUserAsync("alice")).Contains("admins") && (await ops.MembersAsync("admins")).Contains("alice"));
        await ops.RemoveFromGroupAsync("alice", "admins");
        T.Check("a user leaves a group", (await ops.MembersAsync("admins")).Count == 0);

        // Policies and versions.
        await ops.CreatePolicyAsync("reader", IamOps.DefaultPolicy, "Reads objects");
        var policy = (await ops.PoliciesAsync("Local")).Single(p => p.Name == "reader");
        T.Check("a managed policy is created", policy.Arn.EndsWith(":policy/reader", StringComparison.Ordinal));
        T.Check("built-in managed policies are listed too", (await ops.PoliciesAsync("All")).Count > (await ops.PoliciesAsync("Local")).Count);
        T.Check("the default version holds the document", (await ops.VersionsAsync(policy.Arn)).Single().Default && (await ops.VersionDocumentAsync(policy.Arn, "v1")).Contains("s3:GetObject", StringComparison.Ordinal));
        await ops.NewVersionAsync(policy.Arn, IamOps.DefaultPolicy.Replace("s3:GetObject", "s3:PutObject"), false);
        var versions = await ops.VersionsAsync(policy.Arn);
        T.Check("a second version is not the default", versions.Count == 2 && !versions.Single(v => v.Id == "v2").Default);
        await ops.SetDefaultVersionAsync(policy.Arn, "v2");
        T.Check("the default can move", (await ops.VersionsAsync(policy.Arn)).Single(v => v.Id == "v2").Default);
        T.Check("the default version cannot be deleted", await T.Throws(() => ops.DeleteVersionAsync(policy.Arn, "v2")));
        await ops.DeleteVersionAsync(policy.Arn, "v1");
        T.Check("another version can be deleted", (await ops.VersionsAsync(policy.Arn)).Count == 1);
        T.Check("a broken policy document is refused", await T.Throws(() => ops.CreatePolicyAsync("broken", "{nope")));

        // Attach, inline, boundary, tags.
        foreach (var (kind, name) in new[] { (IamKind.User, "alice"), (IamKind.Group, "admins") })
        {
            await ops.AttachAsync(kind, name, policy.Arn);
            T.Check($"{kind}: a managed policy attaches", (await ops.AttachedAsync(kind, name)).Any(p => p.Arn == policy.Arn));
            await ops.PutInlineAsync(kind, name, "inline-one", IamOps.DefaultPolicy);
            T.Check($"{kind}: an inline policy is stored and read back", (await ops.InlineNamesAsync(kind, name)).Contains("inline-one") && (await ops.InlineAsync(kind, name, "inline-one")).Contains("s3:GetObject", StringComparison.Ordinal));
            await ops.DeleteInlineAsync(kind, name, "inline-one");
            T.Check($"{kind}: an inline policy is deleted", (await ops.InlineNamesAsync(kind, name)).Count == 0);
        }
        T.Check("deleting a policy that is attached is refused", await T.Throws(() => ops.DeletePolicyAsync(policy.Arn), "DeleteConflict"));
        await ops.SetTagsAsync(IamKind.User, "alice", [("team", "shop"), ("env", "dev")]);
        T.Check("user tags are stored", (await ops.TagsAsync(IamKind.User, "alice")).Count == 2);
        await ops.SetTagsAsync(IamKind.User, "alice", [("env", "dev")]);
        T.Check("a removed tag is untagged", (await ops.TagsAsync(IamKind.User, "alice")).Keys.SequenceEqual(["env"]));
        await ops.SetBoundaryAsync(IamKind.User, "alice", policy.Arn);
        T.Check("a boundary is set and read back", await ops.BoundaryAsync(IamKind.User, "alice") == policy.Arn);
        await ops.SetBoundaryAsync(IamKind.User, "alice", null);
        T.Check("a boundary is removed", await ops.BoundaryAsync(IamKind.User, "alice") is null);

        // Roles.
        await ops.CreateRoleAsync("deployer", IamOps.ServiceTrust("ec2.amazonaws.com"), "Deploys things", 7200);
        var role = (await ops.RolesAsync()).Single(r => r.Name == "deployer");
        T.Check("a role is created", role.Arn.EndsWith(":role/deployer", StringComparison.Ordinal));
        T.Check("the trust policy reads back as JSON", (await ops.TrustAsync("deployer")).Contains("ec2.amazonaws.com", StringComparison.Ordinal));
        await ops.SetTrustAsync("deployer", IamOps.DefaultTrust(account));
        T.Check("the trust policy can be replaced", (await ops.TrustAsync("deployer")).Contains(":root", StringComparison.Ordinal));
        T.Check("a trust policy with no statement is refused", await T.Throws(() => ops.SetTrustAsync("deployer", "{\"Version\":\"2012-10-17\"}")));
        await ops.UpdateRoleAsync("deployer", "Edited", 3600);
        T.Check("role settings can change", (await ops.GetAsync(IamKind.Role, "deployer")).Descendants("Description").First().Value == "Edited");

        // Instance profiles.
        await ops.CreateInstanceProfileAsync("deploy-profile");
        await ops.AddRoleToProfileAsync("deploy-profile", "deployer");
        T.Check("a role joins an instance profile", (await ops.ProfileRolesAsync("deploy-profile")).Single() == "deployer" && (await ops.InstanceProfilesAsync()).Any(p => p.Name == "deploy-profile"));
        await ops.RemoveRoleFromProfileAsync("deploy-profile", "deployer");
        await ops.DeleteInstanceProfileAsync("deploy-profile");
        T.Check("an instance profile is deleted", (await ops.InstanceProfilesAsync()).All(p => p.Name != "deploy-profile"));

        // Simulation.
        var alice = users.Single(u => u.Name == "alice").Arn;
        var allowed = await ops.SimulateAsync(alice, ["s3:PutObject"], ["*"]);
        T.Check("a permitted action is allowed", allowed.Single().Result == "allowed");
        var implicitDeny = await ops.SimulateAsync(alice, ["sqs:SendMessage"], ["*"]);
        T.Check("an unlisted action is an implicit deny", implicitDeny.Single().Result == "implicitDeny");
        var explicitDeny = await ops.SimulateAsync(alice, ["s3:PutObject"], ["*"], "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Deny\",\"Action\":\"s3:*\",\"Resource\":\"*\"}]}");
        T.Check("an extra deny wins over an allow", explicitDeny.Single().Result == "explicitDeny" && explicitDeny.Single().Matched.Count > 0);
        T.Check("simulating for a missing user fails", await T.Throws(() => ops.SimulateAsync($"arn:aws:iam::{account}:user/nobody-here", ["s3:GetObject"], ["*"]), "NoSuchEntity"));

        // Delete.
        await ops.DetachAsync(IamKind.User, "alice", policy.Arn); await ops.DetachAsync(IamKind.Group, "admins", policy.Arn);
        await ops.DeleteAccessKeyAsync("alice", key.Id);
        await ops.DeleteAsync(IamKind.User, "alice"); await ops.DeleteAsync(IamKind.User, "bob"); await ops.DeleteAsync(IamKind.Group, "admins"); await ops.DeleteAsync(IamKind.Role, "deployer"); await ops.DeletePolicyAsync(policy.Arn);
        T.Check("everything created can be deleted", (await ops.UsersAsync()).Count == 0 && (await ops.GroupsAsync()).Count == 0 && (await ops.RolesAsync()).Count == 0 && (await ops.PoliciesAsync("Local")).Count == 0);
        T.Check("deleting a missing user fails", await T.Throws(() => ops.DeleteAsync(IamKind.User, "alice"), "NoSuchEntity"));

        // Denied.
        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new IamOps(nobody).UsersAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code);
    }
}
