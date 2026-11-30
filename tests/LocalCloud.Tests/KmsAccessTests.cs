using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Who may use a key: identity policies, key policies, conditions and grants.</summary>
public sealed class KmsAccessTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private AmazonKeyManagementServiceClient _kms = null!;

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _kms = _engine.Kms();
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private static string Policy(params string[] statements) => $$"""{"Version":"2012-10-17","Statement":[{{string.Join(",", statements)}}]}""";
    private const string RootStatement = """{"Sid":"root","Effect":"Allow","Principal":{"AWS":"arn:aws:iam::000000000000:root"},"Action":"kms:*","Resource":"*"}""";

    private async Task<string> KeyAsync(string? policy = null) =>
        (await _kms.CreateKeyAsync(new CreateKeyRequest { Policy = policy, BypassPolicyLockoutSafetyCheck = policy is not null })).KeyMetadata.KeyId;

    private static EncryptRequest Encrypt(string id, Dictionary<string, string>? context = null) =>
        new() { KeyId = id, Plaintext = SecurityKit.Stream("data"), EncryptionContext = context ?? [] };

    [Fact]
    public async Task A_caller_with_no_permission_is_refused_everywhere()
    {
        var id = await KeyAsync();
        var (nobody, _) = await _engine.UserAsync("nobody");
        var kms = _engine.Kms(nobody);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id))));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.ListKeysAsync(new ListKeysRequest())));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.CreateKeyAsync(new CreateKeyRequest())));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.GenerateRandomAsync(new GenerateRandomRequest { NumberOfBytes = 8 })));
    }

    [Fact]
    public async Task The_root_statement_of_a_key_policy_hands_the_decision_to_identity_policies()
    {
        var id = await KeyAsync();
        var (encryptOnly, _) = await _engine.UserAsync("encrypt-only", SecurityKit.Allow("kms:Encrypt"));
        var kms = _engine.Kms(encryptOnly);
        var blob = (await kms.EncryptAsync(Encrypt(id))).CiphertextBlob.ToArray();
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })));
    }

    [Fact]
    public async Task A_key_policy_that_does_not_name_the_account_root_ignores_identity_policies()
    {
        var (admin, _) = await _engine.UserAsync("everything", SecurityKit.Allow("kms:*"));
        var (named, namedArn) = await _engine.UserAsync("named");
        var id = await KeyAsync(Policy($$"""{"Sid":"only","Effect":"Allow","Principal":{"AWS":"{{namedArn}}"},"Action":["kms:Encrypt","kms:DescribeKey"],"Resource":"*"}"""));

        // The identity policy allows everything, but only the key policy opens this key.
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Kms(admin).EncryptAsync(Encrypt(id))));
        // The root user has no more rights than the key policy gives it.
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(Encrypt(id))));

        var kms = _engine.Kms(named);
        await kms.EncryptAsync(Encrypt(id));
        Assert.Equal(id, (await kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata.KeyId);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.DisableKeyAsync(new DisableKeyRequest { KeyId = id })));
    }

    [Fact]
    public async Task An_explicit_deny_in_a_key_policy_beats_every_allow()
    {
        var (user, userArn) = await _engine.UserAsync("denied-decrypt", SecurityKit.Allow("kms:*"));
        var id = await KeyAsync(Policy(RootStatement, $$"""{"Sid":"stop","Effect":"Deny","Principal":{"AWS":"{{userArn}}"},"Action":"kms:Decrypt","Resource":"*"}"""));
        var kms = _engine.Kms(user);
        var blob = (await kms.EncryptAsync(Encrypt(id))).CiphertextBlob.ToArray();
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) })));
        await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) });
    }

    [Fact]
    public async Task Key_policy_conditions_read_the_encryption_context()
    {
        var (user, userArn) = await _engine.UserAsync("context-user");
        var id = await KeyAsync(Policy(RootStatement,
            $$$$"""{"Sid":"scoped","Effect":"Allow","Principal":{"AWS":"{{{{userArn}}}}"},"Action":["kms:Encrypt","kms:Decrypt"],"Resource":"*","Condition":{"StringEquals":{"kms:EncryptionContext:purpose":"orders"}}}"""));
        var kms = _engine.Kms(user);
        var blob = (await kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "orders" }))).CiphertextBlob.ToArray();
        await kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob), EncryptionContext = new() { ["purpose"] = "orders" } });
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "billing" }))));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id))));
    }

    [Fact]
    public async Task Grants_give_a_principal_the_listed_operations_within_their_constraints()
    {
        var id = await KeyAsync();
        var (grantee, granteeArn) = await _engine.UserAsync("grantee");
        var kms = _engine.Kms(grantee);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id))));

        var grant = await _kms.CreateGrantAsync(new CreateGrantRequest
        {
            KeyId = id, GranteePrincipal = granteeArn, Operations = ["Encrypt"], Name = "orders-only",
            Constraints = new GrantConstraints { EncryptionContextEquals = new() { ["purpose"] = "orders" } },
        });
        Assert.Equal(64, grant.GrantId.Length);
        Assert.NotEmpty(grant.GrantToken);

        await kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "orders" }));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "billing" }))));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id))));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "orders", ["extra"] = "x" }))));
        var blob = (await _kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "orders" }))).CiphertextBlob.ToArray();
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob), EncryptionContext = new() { ["purpose"] = "orders" } })));

        // The same name and parameters return the same grant.
        var again = await _kms.CreateGrantAsync(new CreateGrantRequest
        {
            KeyId = id, GranteePrincipal = granteeArn, Operations = ["Encrypt"], Name = "orders-only",
            Constraints = new GrantConstraints { EncryptionContextEquals = new() { ["purpose"] = "orders" } },
        });
        Assert.Equal(grant.GrantId, again.GrantId);
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.CreateGrantAsync(new CreateGrantRequest { KeyId = id, GranteePrincipal = granteeArn, Operations = ["Decrypt"], Name = "orders-only" })));

        var listed = (await _kms.ListGrantsAsync(new ListGrantsRequest { KeyId = id })).Grants;
        var item = Assert.Single(listed);
        Assert.Equal(granteeArn, item.GranteePrincipal);
        Assert.Equal(["Encrypt"], item.Operations.Select(o => o.ToString()).ToArray());
        Assert.Equal("orders", item.Constraints.EncryptionContextEquals["purpose"]);

        await _kms.RevokeGrantAsync(new RevokeGrantRequest { KeyId = id, GrantId = grant.GrantId });
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "orders" }))));
        Assert.Equal("InvalidGrantIdException", await SecurityKit.CodeOf(() => _kms.RevokeGrantAsync(new RevokeGrantRequest { KeyId = id, GrantId = grant.GrantId })));
    }

    [Fact]
    public async Task A_subset_constraint_allows_extra_context_keys()
    {
        var id = await KeyAsync();
        var (grantee, granteeArn) = await _engine.UserAsync("subset-grantee");
        await _kms.CreateGrantAsync(new CreateGrantRequest
        {
            KeyId = id, GranteePrincipal = granteeArn, Operations = ["Encrypt", "GenerateDataKey"],
            Constraints = new GrantConstraints { EncryptionContextSubset = new() { ["purpose"] = "orders" } },
        });
        var kms = _engine.Kms(grantee);
        await kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "orders", ["extra"] = "ok" }));
        await kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id, NumberOfBytes = 16, EncryptionContext = new() { ["purpose"] = "orders" } });
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id, new() { ["extra"] = "ok" }))));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.EncryptAsync(Encrypt(id, new() { ["purpose"] = "billing", ["extra"] = "ok" }))));
    }

    [Fact]
    public async Task Grants_are_retired_by_the_retiring_principal_and_listed_for_it()
    {
        var id = await KeyAsync();
        var (_, granteeArn) = await _engine.UserAsync("g1");
        var (retirer, retirerArn) = await _engine.UserAsync("retirer");
        var (stranger, _) = await _engine.UserAsync("stranger");
        var grant = await _kms.CreateGrantAsync(new CreateGrantRequest { KeyId = id, GranteePrincipal = granteeArn, RetiringPrincipal = retirerArn, Operations = ["Decrypt"] });

        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Kms(stranger).RetireGrantAsync(new RetireGrantRequest { GrantToken = grant.GrantToken })));
        var retirable = (await _kms.ListRetirableGrantsAsync(new ListRetirableGrantsRequest { RetiringPrincipal = retirerArn })).Grants;
        Assert.Equal(grant.GrantId, Assert.Single(retirable).GrantId);

        await _engine.Kms(retirer).RetireGrantAsync(new RetireGrantRequest { GrantToken = grant.GrantToken });
        Assert.Empty((await _kms.ListGrantsAsync(new ListGrantsRequest { KeyId = id })).Grants);
        Assert.Equal("InvalidGrantIdException", await SecurityKit.CodeOf(() => _engine.Kms(retirer).RetireGrantAsync(new RetireGrantRequest { GrantToken = grant.GrantToken })));
        Assert.Equal("InvalidGrantTokenException", await SecurityKit.CodeOf(() => _kms.RetireGrantAsync(new RetireGrantRequest { GrantToken = "not-a-token" })));
    }

    [Fact]
    public async Task Grant_requests_are_checked()
    {
        var id = await KeyAsync();
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.CreateGrantAsync(new CreateGrantRequest { KeyId = id, GranteePrincipal = "arn:aws:iam::000000000000:user/x", Operations = [] })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.CreateGrantAsync(new CreateGrantRequest { KeyId = id, GranteePrincipal = "arn:aws:iam::000000000000:user/x", Operations = [GrantOperation.FindValue("Teleport")] })));
        var (restricted, _) = await _engine.UserAsync("grant-limited", SecurityKit.Allow("kms:CreateGrant"));
        await _engine.Kms(restricted).CreateGrantAsync(new CreateGrantRequest { KeyId = id, GranteePrincipal = "arn:aws:iam::000000000000:user/x", Operations = ["Encrypt"] });
    }

    [Fact]
    public async Task Grant_operation_conditions_limit_what_a_caller_may_grant()
    {
        var id = await KeyAsync();
        var limited = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"kms:CreateGrant","Resource":"*","Condition":{"ForAllValues:StringEquals":{"kms:GrantOperations":["Encrypt"]}}}]}""";
        var (user, _) = await _engine.UserAsync("grant-scope", limited);
        var kms = _engine.Kms(user);
        await kms.CreateGrantAsync(new CreateGrantRequest { KeyId = id, GranteePrincipal = "arn:aws:iam::000000000000:user/x", Operations = ["Encrypt"] });
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => kms.CreateGrantAsync(new CreateGrantRequest { KeyId = id, GranteePrincipal = "arn:aws:iam::000000000000:user/x", Operations = ["Encrypt", "Decrypt"] })));
    }

    [Fact]
    public async Task Alias_changes_need_permission_on_the_alias_and_the_key()
    {
        var id = await KeyAsync();
        var (user, _) = await _engine.UserAsync("alias-user", SecurityKit.Allow("kms:CreateAlias", "arn:aws:kms:us-east-1:000000000000:alias/*"));
        // Permission on the alias alone is not enough: the key policy delegates to identity policies, which say nothing about the key.
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Kms(user).CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/mine", TargetKeyId = id })));
        var (both, _) = await _engine.UserAsync("alias-both", SecurityKit.Allow("kms:CreateAlias"));
        await _engine.Kms(both).CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/mine", TargetKeyId = id });
    }
}
