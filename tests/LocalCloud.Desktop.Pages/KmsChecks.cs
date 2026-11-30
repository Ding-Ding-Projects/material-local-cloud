using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Pages.Kms;

namespace LocalCloud.Desktop.PageChecks;

internal static class KmsChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new KmsOps(run.Root);
        T.Check("the default key policy passes the structure check", PolicyCheck.Validate(KmsOps.DefaultPolicy(run.Connection.Account), PolicyKind.Resource).All(i => !i.IsError));
        T.Check("alias names get their prefix", KmsOps.AliasName("orders") == "alias/orders" && KmsOps.AliasName("alias/orders") == "alias/orders");

        var before = (await ops.ListAsync()).Count;
        var key = await ops.CreateAsync("orders key", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", null, [("team", "shop")], "orders");
        T.Check("a created key is enabled and symmetric", key.Enabled && key.Symmetric && key.Usage == "ENCRYPT_DECRYPT" && key.Description == "orders key" && key.Arn.Contains(":key/", StringComparison.Ordinal));
        var keys = await ops.ListAsync();
        T.Check("it is listed", keys.Count == before + 1 && keys.Any(k => k.Id == key.Id));
        T.Check("its alias was created and points at it", (await ops.AliasesAsync()).Any(a => a.Name == "alias/orders" && a.KeyId == key.Id));
        T.Check("tags were stored", (await ops.TagsAsync(key.Id))["team"] == "shop");

        // Policy.
        var policy = await ops.PolicyAsync(key.Id);
        T.Check("a key has a default policy", policy.Contains("kms:*", StringComparison.Ordinal));
        await ops.SetPolicyAsync(key.Id, KmsOps.DefaultPolicy(run.Connection.Account).Replace("Enable account access", "Custom"));
        T.Check("the policy can be replaced", (await ops.PolicyAsync(key.Id)).Contains("Custom", StringComparison.Ordinal));
        T.Check("a broken policy is refused", await T.Throws(() => ops.SetPolicyAsync(key.Id, "{not json")));

        // Crypto.
        var cipher = await ops.EncryptAsync(key.Id, "secret message", [("purpose", "test")]);
        T.Check("encrypt returns base64 ciphertext", cipher.Length > 20 && !cipher.Contains("secret", StringComparison.Ordinal));
        var plain = await ops.DecryptAsync(cipher, [("purpose", "test")]);
        T.Check("decrypt returns the text and the key", plain.Text == "secret message" && plain.KeyId.Contains(key.Id, StringComparison.Ordinal));
        T.Check("the wrong encryption context is refused", await T.Throws(() => ops.DecryptAsync(cipher, [("purpose", "other")])));
        T.Check("garbage ciphertext is refused", await T.Throws(() => ops.DecryptAsync("AAAA")));
        var data = await ops.GenerateDataKeyAsync(key.Id);
        T.Check("a data key comes with its encrypted copy", Convert.FromBase64String(data.Plaintext).Length == 32 && data.Ciphertext.Length > 20);

        // Rotation.
        T.Check("rotation starts off", !(await ops.RotationAsync(key.Id)).Enabled);
        await ops.SetRotationAsync(key.Id, true, 180);
        var rotation = await ops.RotationAsync(key.Id);
        T.Check("rotation can be turned on with a period", rotation.Enabled && rotation.PeriodDays == 180);
        await ops.RotateNowAsync(key.Id);
        T.Check("a key can be rotated on demand and still decrypts old data", (await ops.DecryptAsync(cipher, [("purpose", "test")])).Text == "secret message");
        await ops.SetRotationAsync(key.Id, false, 0);
        T.Check("rotation can be turned off", !(await ops.RotationAsync(key.Id)).Enabled);

        // Aliases.
        var other = await ops.CreateAsync("other", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", null);
        await ops.CreateAliasAsync("second", key.Id);
        await ops.MoveAliasAsync("alias/second", other.Id);
        T.Check("an alias can be moved to another key", (await ops.AliasesAsync(other.Id)).Any(a => a.Name == "alias/second"));
        T.Check("a duplicate alias is refused", await T.Throws(() => ops.CreateAliasAsync("second", key.Id), "AlreadyExists"));
        T.Check("an alias without the right characters is refused", await T.Throws(() => ops.CreateAliasAsync("bad name!", key.Id)));
        await ops.DeleteAliasAsync("alias/second");
        T.Check("an alias can be deleted", (await ops.AliasesAsync()).All(a => a.Name != "alias/second"));

        // Grants.
        var grantee = $"arn:aws:iam::{run.Connection.Account}:root";
        var grant = await ops.CreateGrantAsync(key.Id, grantee, ["Encrypt", "Decrypt"], "console-grant");
        var grants = await ops.GrantsAsync(key.Id);
        T.Check("a grant is created and listed", grants.Any(g => g.Id == grant && g.Name == "console-grant" && g.Operations.Contains("Encrypt")));
        await ops.RevokeGrantAsync(key.Id, grant);
        T.Check("a grant can be revoked", (await ops.GrantsAsync(key.Id)).All(g => g.Id != grant));

        // Asymmetric signing.
        var signing = await ops.CreateAsync("signer", "ECC_NIST_P256", "SIGN_VERIFY", null);
        T.Check("a signing key is asymmetric and lists its algorithms", !signing.Symmetric && signing.SigningAlgorithms.Count > 0);
        var algorithm = signing.SigningAlgorithms.First();
        var signature = await ops.SignAsync(signing.Id, "document", algorithm);
        T.Check("a signature verifies", await ops.VerifyAsync(signing.Id, "document", signature, algorithm));
        T.Check("a changed message does not verify", !await ops.VerifyAsync(signing.Id, "changed", signature, algorithm));

        // Enable, disable, deletion.
        await ops.DisableAsync(other.Id);
        var disabled = await ops.DescribeAsync(other.Id);
        T.Check("a key can be disabled", !disabled.Enabled && disabled.State == "Disabled");
        T.Check("a disabled key refuses to encrypt", await T.Throws(() => ops.EncryptAsync(other.Id, "x"), "Disabled"));
        await ops.EnableAsync(other.Id);
        T.Check("a key can be enabled again", (await ops.DescribeAsync(other.Id)).Enabled);
        T.Check("a deletion window shorter than seven days is refused", await T.Throws(() => ops.ScheduleDeletionAsync(other.Id, 3)));
        await ops.ScheduleDeletionAsync(other.Id, 7);
        var pending = await ops.DescribeAsync(other.Id);
        T.Check("deletion is scheduled with a date", pending.Pending && pending.DeletionDate.Year > 2000);
        await ops.CancelDeletionAsync(other.Id);
        T.Check("deletion can be cancelled", !(await ops.DescribeAsync(other.Id)).Pending);
        T.Check("describing an unknown key fails", await T.Throws(() => ops.DescribeAsync("00000000-0000-0000-0000-000000000000"), "NotFound"));

        // Denied.
        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new KmsOps(nobody).ListAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code);
    }
}
