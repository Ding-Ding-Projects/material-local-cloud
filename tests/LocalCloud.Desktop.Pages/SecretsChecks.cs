using LocalCloud.Desktop.Pages.Secrets;

namespace LocalCloud.Desktop.PageChecks;

internal static class SecretsChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new SecretsOps(run.Root);
        var before = (await ops.ListAsync()).Count;
        var arn = await ops.CreateAsync("shop/db-password", "Database login", "hunter2", null, [("team", "shop")]);
        T.Check("a created secret has an ARN with the account", arn.StartsWith("arn:aws:secretsmanager:", StringComparison.Ordinal) && arn.Contains(run.Connection.Account, StringComparison.Ordinal) && arn.Contains(":secret:shop/db-password-", StringComparison.Ordinal));
        var list = await ops.ListAsync();
        T.Check("it is listed once", list.Count == before + 1 && list.Count(s => s.Name == "shop/db-password") == 1);
        var info = await ops.DescribeAsync("shop/db-password");
        T.Check("describe returns the description, the tag and the current version", info.Description == "Database login" && info.Tags.Any(t => t is ("team", "shop")) && info.Stages.Values.Any(s => s.Contains("AWSCURRENT")));
        T.Check("the value reads back", (await ops.GetValueAsync("shop/db-password")).Text == "hunter2");
        T.Check("a duplicate name is refused", await T.Throws(() => ops.CreateAsync("shop/db-password", "", "x", null), "ResourceExists"));
        T.Check("a name with a space is refused", await T.Throws(() => ops.CreateAsync("has space", "", "x", null)));

        // Versions and stages.
        var first = (await ops.GetValueAsync("shop/db-password")).VersionId;
        var second = await ops.PutValueAsync("shop/db-password", "correct horse");
        T.Check("a new value becomes current", (await ops.GetValueAsync("shop/db-password")).Text == "correct horse");
        T.Check("the old value is previous", (await ops.GetValueAsync("shop/db-password", stage: "AWSPREVIOUS")).Text == "hunter2");
        var versions = await ops.VersionsAsync("shop/db-password");
        T.Check("both versions are listed with their labels", versions.Count == 2 && versions.Single(v => v.Id == second).Stages.Contains("AWSCURRENT") && versions.Single(v => v.Id == first).Stages.Contains("AWSPREVIOUS"));
        await ops.MoveStageAsync("shop/db-password", "blue", first, null);
        T.Check("a custom label can be added", (await ops.GetValueAsync("shop/db-password", stage: "blue")).Text == "hunter2");
        await ops.MoveStageAsync("shop/db-password", "AWSCURRENT", first, second);
        T.Check("rolling back swaps current and previous", (await ops.GetValueAsync("shop/db-password")).Text == "hunter2" && (await ops.GetValueAsync("shop/db-password", stage: "AWSPREVIOUS")).Text == "correct horse");
        T.Check("moving a label that sits elsewhere without naming it is refused", await T.Throws(() => ops.MoveStageAsync("shop/db-password", "AWSCURRENT", second, null)));
        await ops.MoveStageAsync("shop/db-password", "blue", null, first);
        T.Check("a custom label can be removed", await T.Throws(() => ops.GetValueAsync("shop/db-password", stage: "blue"), "ResourceNotFound"));

        // Details, rotation, policy, tags.
        await ops.UpdateAsync("shop/db-password", "Database login (shop)", null);
        T.Check("the description can change", (await ops.DescribeAsync("shop/db-password")).Description == "Database login (shop)");
        const string function = "arn:aws:lambda:us-east-1:000000000000:function:rotator";
        await ops.RotateAsync("shop/db-password", function, 30, false);
        var rotating = await ops.DescribeAsync("shop/db-password");
        T.Check("rotation can be set with a function and a period", rotating.RotationEnabled && rotating.RotationFunction == function && rotating.RotationDays == 30);
        T.Check("a rotation function that is not an ARN is refused", await T.Throws(() => ops.RotateAsync("shop/db-password", "nope", 30, false)));
        await ops.CancelRotationAsync("shop/db-password");
        T.Check("rotation can be stopped", !(await ops.DescribeAsync("shop/db-password")).RotationEnabled);

        var policy = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"arn:aws:iam::" + run.Connection.Account + ":root\"},\"Action\":\"secretsmanager:GetSecretValue\",\"Resource\":\"*\"}]}";
        T.Check("a good policy has no findings", (await ops.ValidatePolicyAsync("shop/db-password", policy)).Count == 0);
        await ops.SetPolicyAsync("shop/db-password", policy, true);
        T.Check("the policy is stored", (await ops.PolicyAsync("shop/db-password")).Contains("GetSecretValue", StringComparison.Ordinal));
        const string open = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"secretsmanager:GetSecretValue\",\"Resource\":\"*\"}]}";
        T.Check("a policy open to everyone is reported", (await ops.ValidatePolicyAsync("shop/db-password", open)).Count > 0);
        T.Check("a policy open to everyone is blocked when asked", await T.Throws(() => ops.SetPolicyAsync("shop/db-password", open, true), "PublicPolicy"));
        await ops.DeletePolicyAsync("shop/db-password");
        T.Check("the policy can be removed", (await ops.PolicyAsync("shop/db-password")).Length == 0);

        await ops.SetTagsAsync("shop/db-password", await ops.DescribeAsync("shop/db-password"), [("env", "dev"), ("team", "shop")]);
        T.Check("tags can be replaced", (await ops.DescribeAsync("shop/db-password")).Tags.OrderBy(t => t.Key).SequenceEqual([("env", "dev"), ("team", "shop")]));

        // Passwords.
        var password = await ops.RandomPasswordAsync(40, false);
        T.Check("a generated password has the length and no punctuation", password.Length == 40 && password.All(char.IsLetterOrDigit));
        T.Check("a length that is too long is refused", await T.Throws(() => ops.RandomPasswordAsync(5000, true)));

        // Deletion.
        await ops.DeleteAsync("shop/db-password", 7, false);
        var gone = await ops.DescribeAsync("shop/db-password");
        T.Check("a deleted secret is marked with its date and cannot be read", gone.Deleted && gone.DeletionDate.Year > 2000 && await T.Throws(() => ops.GetValueAsync("shop/db-password"), "InvalidRequest"));
        T.Check("a window shorter than seven days is refused", await T.Throws(() => ops.DeleteAsync("shop/db-password", 3, false)));
        await ops.RestoreAsync("shop/db-password");
        T.Check("a secret can be restored", !(await ops.DescribeAsync("shop/db-password")).Deleted && (await ops.GetValueAsync("shop/db-password")).Text == "hunter2");
        await ops.DeleteAsync("shop/db-password", 7, true);
        T.Check("a forced delete leaves nothing", await T.Throws(() => ops.DescribeAsync("shop/db-password"), "ResourceNotFound"));
        T.Check("an unknown secret is not found", await T.Throws(() => ops.GetValueAsync("absent"), "ResourceNotFound"));

        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new SecretsOps(nobody).ListAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code);
    }
}
