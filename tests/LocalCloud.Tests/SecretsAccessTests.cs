using Amazon.KeyManagementService.Model;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Who may read and change a secret: identity policies, resource policies, tags and the key.</summary>
public sealed class SecretsAccessTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private AmazonSecretsManagerClient _sm = null!;

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _sm = _engine.Secrets();
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    [Fact]
    public async Task A_caller_with_no_permission_is_refused_everywhere()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "locked", SecretString = "x" });
        var (nobody, _) = await _engine.UserAsync("nobody");
        var sm = _engine.Secrets(nobody);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "locked" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "locked" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "locked", SecretString = "y" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.DeleteSecretAsync(new DeleteSecretRequest { SecretId = "locked" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.ListSecretsAsync(new ListSecretsRequest())));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.CreateSecretAsync(new CreateSecretRequest { Name = "mine", SecretString = "x" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.GetRandomPasswordAsync(new GetRandomPasswordRequest())));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.BatchGetSecretValueAsync(new BatchGetSecretValueRequest { SecretIdList = ["locked"] })));
        Assert.Equal("x", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "locked" })).SecretString);
    }

    [Fact]
    public async Task An_identity_policy_can_name_one_secret_by_arn_pattern()
    {
        var mine = await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "team/mine", SecretString = "yes" });
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "team/other", SecretString = "no" });
        const string readerPolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"secretsmanager:GetSecretValue","Resource":"arn:aws:secretsmanager:*:*:secret:team/mine-*"},{"Effect":"Allow","Action":"secretsmanager:BatchGetSecretValue","Resource":"*"}]}""";
        var (reader, _) = await _engine.UserAsync("reader", readerPolicy);
        var sm = _engine.Secrets(reader);
        Assert.Equal("yes", (await sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "team/mine" })).SecretString);
        Assert.Equal("yes", (await sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = mine.ARN })).SecretString);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "team/other" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "team/mine" })));

        // A batch read reports the secret that is refused without failing the one that is allowed.
        var batch = await sm.BatchGetSecretValueAsync(new BatchGetSecretValueRequest { SecretIdList = ["team/mine", "team/other"] });
        Assert.Equal(["yes"], batch.SecretValues.Select(v => v.SecretString));
        Assert.Equal("AccessDeniedException", Assert.Single(batch.Errors).ErrorCode);
    }

    [Fact]
    public async Task Reading_a_secret_sealed_with_a_customer_key_needs_permission_on_the_key()
    {
        var kms = _engine.Kms();
        var key = (await kms.CreateKeyAsync(new CreateKeyRequest())).KeyMetadata;
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "guarded", SecretString = "behind a key", KmsKeyId = key.KeyId });

        var (half, _) = await _engine.UserAsync("half", SecurityKit.Allow("secretsmanager:GetSecretValue,secretsmanager:PutSecretValue,secretsmanager:CreateSecret"));
        var sm = _engine.Secrets(half);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "guarded" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "guarded", SecretString = "more" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.CreateSecretAsync(new CreateSecretRequest { Name = "new", SecretString = "x", KmsKeyId = key.KeyId })));

        var (whole, _) = await _engine.UserAsync("whole", SecurityKit.Allow("secretsmanager:GetSecretValue,kms:Decrypt", "*"));
        Assert.Equal("behind a key", (await _engine.Secrets(whole).GetSecretValueAsync(new GetSecretValueRequest { SecretId = "guarded" })).SecretString);

        // The managed key is open to every caller who may use the service.
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "managed", SecretString = "open" });
        Assert.Equal("open", (await sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "managed" })).SecretString);
    }

    [Fact]
    public async Task A_resource_policy_can_open_a_secret_and_a_deny_closes_it()
    {
        var created = await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "shared", SecretString = "for the team" });
        var (friend, friendArn) = await _engine.UserAsync("friend");
        var sm = _engine.Secrets(friend);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "shared" })));

        var open = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"{{friendArn}}"},"Action":"secretsmanager:GetSecretValue","Resource":"*"}]}""";
        await _sm.PutResourcePolicyAsync(new PutResourcePolicyRequest { SecretId = "shared", ResourcePolicy = open });
        Assert.Equal("for the team", (await sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "shared" })).SecretString);
        Assert.Equal(open, (await _sm.GetResourcePolicyAsync(new GetResourcePolicyRequest { SecretId = "shared" })).ResourcePolicy);

        var (allowed, allowedArn) = await _engine.UserAsync("allowed", SecurityKit.Allow("secretsmanager:*"));
        var deny = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Deny","Principal":{"AWS":"{{allowedArn}}"},"Action":"secretsmanager:GetSecretValue","Resource":"*"}]}""";
        Assert.Equal("for the team", (await _engine.Secrets(allowed).GetSecretValueAsync(new GetSecretValueRequest { SecretId = "shared" })).SecretString);
        await _sm.PutResourcePolicyAsync(new PutResourcePolicyRequest { SecretId = "shared", ResourcePolicy = deny });
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Secrets(allowed).GetSecretValueAsync(new GetSecretValueRequest { SecretId = "shared" })));

        await _sm.DeleteResourcePolicyAsync(new DeleteResourcePolicyRequest { SecretId = "shared" });
        Assert.Null((await _sm.GetResourcePolicyAsync(new GetResourcePolicyRequest { SecretId = "shared" })).ResourcePolicy);
        Assert.Equal(created.ARN, (await _sm.GetResourcePolicyAsync(new GetResourcePolicyRequest { SecretId = "shared" })).ARN);
    }

    [Fact]
    public async Task Policies_are_validated_and_a_public_policy_can_be_blocked()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "policy", SecretString = "x" });
        const string wildcard = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"secretsmanager:GetSecretValue","Resource":"*"}]}""";
        const string conditional = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"secretsmanager:GetSecretValue","Resource":"*","Condition":{"StringEquals":{"aws:PrincipalAccount":"000000000000"}}}]}""";

        var report = await _sm.ValidateResourcePolicyAsync(new ValidateResourcePolicyRequest { SecretId = "policy", ResourcePolicy = wildcard });
        Assert.False(report.PolicyValidationPassed);
        Assert.NotEmpty(report.ValidationErrors);
        Assert.True((await _sm.ValidateResourcePolicyAsync(new ValidateResourcePolicyRequest { ResourcePolicy = conditional })).PolicyValidationPassed);

        Assert.Equal("PublicPolicyException", await SecurityKit.CodeOf(() => _sm.PutResourcePolicyAsync(new PutResourcePolicyRequest { SecretId = "policy", ResourcePolicy = wildcard, BlockPublicPolicy = true })));
        await _sm.PutResourcePolicyAsync(new PutResourcePolicyRequest { SecretId = "policy", ResourcePolicy = conditional, BlockPublicPolicy = true });
        Assert.Equal("MalformedPolicyDocumentException", await SecurityKit.CodeOf(() => _sm.PutResourcePolicyAsync(new PutResourcePolicyRequest { SecretId = "policy", ResourcePolicy = "{not json" })));
        Assert.Equal("MalformedPolicyDocumentException", await SecurityKit.CodeOf(() => _sm.PutResourcePolicyAsync(new PutResourcePolicyRequest { SecretId = "policy", ResourcePolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"secretsmanager:*","Resource":"*"}]}""" })));
        Assert.Equal("MalformedPolicyDocumentException", await SecurityKit.CodeOf(() => _sm.PutResourcePolicyAsync(new PutResourcePolicyRequest { SecretId = "policy", ResourcePolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"secretsmanager:*","Resource":"arn:aws:secretsmanager:us-east-1:000000000000:secret:another-abcdef"}]}""" })));
    }

    [Fact]
    public async Task Tags_on_the_secret_can_decide_access()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "tag/a", SecretString = "a", Tags = [new Amazon.SecretsManager.Model.Tag { Key = "team", Value = "red" }] });
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "tag/b", SecretString = "b", Tags = [new Amazon.SecretsManager.Model.Tag { Key = "team", Value = "blue" }] });
        const string policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"secretsmanager:GetSecretValue","Resource":"*","Condition":{"StringEquals":{"aws:ResourceTag/team":"red"}}}]}""";
        var (red, _) = await _engine.UserAsync("red", policy);
        var sm = _engine.Secrets(red);
        Assert.Equal("a", (await sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "tag/a" })).SecretString);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "tag/b" })));
    }

    [Fact]
    public async Task A_deleted_key_stops_a_secret_from_opening_and_the_key_policy_still_applies()
    {
        var kms = _engine.Kms();
        var key = (await kms.CreateKeyAsync(new CreateKeyRequest())).KeyMetadata;
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "pendingkey", SecretString = "x", KmsKeyId = key.KeyId });
        await kms.ScheduleKeyDeletionAsync(new ScheduleKeyDeletionRequest { KeyId = key.KeyId, PendingWindowInDays = 7 });
        Assert.Equal("InvalidRequestException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "pendingkey" })));
        await kms.CancelKeyDeletionAsync(new CancelKeyDeletionRequest { KeyId = key.KeyId });
        await kms.EnableKeyAsync(new EnableKeyRequest { KeyId = key.KeyId });
        Assert.Equal("x", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "pendingkey" })).SecretString);
    }
}
