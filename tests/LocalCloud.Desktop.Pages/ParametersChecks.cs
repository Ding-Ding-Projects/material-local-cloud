using LocalCloud.Desktop.Pages.Parameters;
using LocalCloud.Desktop.Pages.Secrets;

namespace LocalCloud.Desktop.PageChecks;

internal static class ParametersChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new ParametersOps(run.Root);
        var before = (await ops.ListAsync()).Count;
        var version = await ops.PutAsync("/shop/prod/color", "String", "red", "Brand colour", null, "Standard", null, false, [("team", "shop")]);
        T.Check("a new parameter starts at version 1", version == 1);
        var list = await ops.ListAsync();
        var info = list.Single(p => p.Name == "/shop/prod/color");
        T.Check("it is listed with its type, tier and description", list.Count == before + 1 && info.Type == "String" && info.Tier == "Standard" && info.Description == "Brand colour" && info.Arn.EndsWith(":parameter/shop/prod/color", StringComparison.Ordinal));
        T.Check("the value reads back", await ops.ValueAsync("/shop/prod/color", false) == "red");
        T.Check("writing again without overwrite is refused", await T.Throws(() => ops.PutAsync("/shop/prod/color", "String", "blue", "", null, "Standard", null, false), "ParameterAlreadyExists"));
        T.Check("overwriting makes version 2", await ops.PutAsync("/shop/prod/color", "String", "blue", "Brand colour", null, "Standard", null, true) == 2);
        T.Check("an older version reads by number", await ops.ValueAsync("/shop/prod/color", false, "1") == "red");

        // Names and patterns.
        T.Check("a name with a space is refused", await T.Throws(() => ops.PutAsync("/has space", "String", "x", "", null, "Standard", null, false)));
        T.Check("a reserved prefix is refused", await T.Throws(() => ops.PutAsync("/aws/thing", "String", "x", "", null, "Standard", null, false)));
        await ops.PutAsync("/shop/prod/port", "String", "8080", "", null, "Standard", "^\\d+$", false);
        T.Check("a value that breaks the allowed pattern is refused", await T.Throws(() => ops.PutAsync("/shop/prod/port", "String", "abc", "", null, "Standard", null, true), "PatternMismatch"));

        // Labels and history.
        var refused = await ops.LabelAsync("/shop/prod/color", 1, ["stable", "1bad"]);
        T.Check("a label is attached and a bad label is returned", refused.SequenceEqual(["1bad"]) && await ops.ValueAsync("/shop/prod/color", false, "stable") == "red");
        var history = await ops.HistoryAsync("/shop/prod/color", false);
        T.Check("the history lists both versions newest first with the label", history.Count == 2 && history[0].Version == 2 && history[1].Labels.Contains("stable"));
        await ops.LabelAsync("/shop/prod/color", 2, ["stable"]);
        T.Check("a label moves to another version", await ops.ValueAsync("/shop/prod/color", false, "stable") == "blue");
        await ops.UnlabelAsync("/shop/prod/color", 2, ["stable"]);
        T.Check("a label can be removed", await T.Throws(() => ops.ValueAsync("/shop/prod/color", false, "stable"), "NotFound"));

        // Secure strings.
        await ops.PutAsync("/shop/prod/token", "SecureString", "s3cret-token", "", null, "Standard", null, false);
        var secure = await ops.ValueAsync("/shop/prod/token", false);
        T.Check("a secure string is not readable without decryption", secure != "s3cret-token" && secure.Length > 10);
        T.Check("it reads back when decrypted", await ops.ValueAsync("/shop/prod/token", true) == "s3cret-token");
        T.Check("a secure string lists the managed key", (await ops.ListAsync()).Single(p => p.Name == "/shop/prod/token").KeyId == "alias/aws/ssm");

        // Path reads.
        await ops.PutAsync("/shop/prod/db/host", "String", "db.local", "", null, "Standard", null, false);
        var oneLevel = await ops.ByPathAsync("/shop/prod", false, false);
        var tree = await ops.ByPathAsync("/shop/prod", true, true);
        T.Check("one level lists the direct children only", oneLevel.Select(r => r.Name).Order().SequenceEqual(["/shop/prod/color", "/shop/prod/port", "/shop/prod/token"]));
        T.Check("the whole tree includes deeper levels and decrypts", tree.Count == 4 && tree.Single(r => r.Name == "/shop/prod/token").Value == "s3cret-token");

        // Tags.
        await ops.SetTagsAsync("/shop/prod/color", [("team", "shop"), ("env", "prod")]);
        T.Check("tags can be replaced", (await ops.TagsAsync("/shop/prod/color")).OrderBy(t => t.Key).SequenceEqual([("env", "prod"), ("team", "shop")]));

        // Expiration policy.
        await ops.PutAsync("/shop/prod/temp", "String", "short lived", "", null, "Advanced", null, false, null, ParametersOps.ExpirationPolicy(DateTimeOffset.UtcNow.AddDays(10)));
        var temp = (await ops.ListAsync()).Single(p => p.Name == "/shop/prod/temp");
        T.Check("an advanced parameter carries its expiration policy", temp.Tier == "Advanced" && temp.Policies.Any(p => p.Type == "Expiration"));
        T.Check("a policy on a standard parameter is refused", await T.Throws(() => ops.PutAsync("/shop/prod/std", "String", "x", "", null, "Standard", null, false, null, ParametersOps.ExpirationPolicy(DateTimeOffset.UtcNow.AddDays(1)))));

        // Secret references.
        await new SecretsOps(run.Root).CreateAsync("shop/ref", "", "from the vault", null);
        T.Check("a reference reads the secret when decrypted", await ops.ValueAsync("/aws/reference/secretsmanager/shop/ref", true) == "from the vault");
        T.Check("a reference without decryption is refused", await T.Throws(() => ops.ValueAsync("/aws/reference/secretsmanager/shop/ref", false)));

        // Deletion.
        await ops.DeleteAsync(["/shop/prod/temp", "/shop/prod/db/host"]);
        T.Check("parameters can be deleted together", (await ops.ListAsync()).All(p => p.Name is not ("/shop/prod/temp" or "/shop/prod/db/host")));
        T.Check("a deleted parameter is not found", await T.Throws(() => ops.ValueAsync("/shop/prod/temp", false), "ParameterNotFound"));

        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new ParametersOps(nobody).ListAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code);
    }
}
