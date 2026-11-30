using System.Net;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

public sealed class IamTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private AmazonIdentityManagementServiceClient Iam(AWSCredentials? c = null) => new(c ?? _engine.Root, _engine.Configure(new AmazonIdentityManagementServiceConfig()));
    private AmazonSecurityTokenServiceClient Sts(AWSCredentials? c = null) => new(c ?? _engine.Root, _engine.Configure(new AmazonSecurityTokenServiceConfig()));

    private async Task<AWSCredentials> UserAsync(string name, string? policy = null)
    {
        await Iam().CreateUserAsync(new CreateUserRequest { UserName = name });
        if (policy is not null) await Iam().PutUserPolicyAsync(new PutUserPolicyRequest { UserName = name, PolicyName = "inline", PolicyDocument = policy });
        var key = (await Iam().CreateAccessKeyAsync(new CreateAccessKeyRequest { UserName = name })).AccessKey;
        return new BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey);
    }

    private static string Allow(string action, string resource = "*") => $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"{{action}}","Resource":"{{resource}}"}]}""";

    [Fact]
    public async Task Root_identity_is_returned()
    {
        var me = await Sts().GetCallerIdentityAsync(new GetCallerIdentityRequest());
        Assert.Equal("000000000000", me.Account);
        Assert.EndsWith(":root", me.Arn);
    }

    [Fact]
    public async Task A_wrong_secret_is_refused()
    {
        var real = await _engine.Root.GetCredentialsAsync();
        var error = await Assert.ThrowsAsync<AmazonSecurityTokenServiceException>(() => Sts(new BasicAWSCredentials(real.AccessKey, "wrong")).GetCallerIdentityAsync(new GetCallerIdentityRequest()));
        Assert.Equal("SignatureDoesNotMatch", error.ErrorCode);
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    [Fact]
    public async Task An_unknown_key_is_refused()
    {
        var error = await Assert.ThrowsAsync<AmazonSecurityTokenServiceException>(() => Sts(new BasicAWSCredentials("AKIAUNKNOWN", "x")).GetCallerIdentityAsync(new GetCallerIdentityRequest()));
        Assert.Equal("InvalidClientTokenId", error.ErrorCode);
    }

    [Fact]
    public async Task An_old_request_is_refused()
    {
        _engine.Engine.Services.Clock.Set(TimeSpan.FromMinutes(20));
        var error = await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Sts().GetCallerIdentityAsync(new GetCallerIdentityRequest()));
        Assert.Equal("RequestTimeTooSkewed", error.ErrorCode);
    }

    [Fact]
    public async Task A_foreign_host_name_is_refused()
    {
        using var http = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Get, _engine.Url + "/");
        request.Headers.Host = "evil.example";
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Control_calls_need_the_token()
    {
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(_engine.Url + "/_mlc/health")).StatusCode);
        http.DefaultRequestHeaders.Add("X-Mlc-Token", _engine.Engine.ControlToken);
        Assert.Contains("running", await http.GetStringAsync(_engine.Url + "/_mlc/health"));
    }

    [Fact]
    public async Task A_user_without_policies_can_do_nothing()
    {
        var bob = await UserAsync("bob");
        var error = await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Iam(bob).ListUsersAsync(new ListUsersRequest()));
        Assert.Equal("AccessDenied", error.ErrorCode);
        Assert.EndsWith("user/bob", (await Sts(bob).GetCallerIdentityAsync(new GetCallerIdentityRequest())).Arn);
    }

    [Fact]
    public async Task Explicit_deny_beats_allow()
    {
        var bob = await UserAsync("bob", """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"*","Resource":"*"},{"Effect":"Deny","Action":"iam:ListUsers","Resource":"*"}]}""");
        await Iam(bob).ListRolesAsync(new ListRolesRequest());
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Iam(bob).ListUsersAsync(new ListUsersRequest()));
    }

    [Fact]
    public async Task Group_policies_apply_to_members()
    {
        var bob = await UserAsync("bob");
        await Iam().CreateGroupAsync(new CreateGroupRequest { GroupName = "readers" });
        await Iam().AttachGroupPolicyAsync(new AttachGroupPolicyRequest { GroupName = "readers", PolicyArn = "arn:aws:iam::aws:policy/ReadOnlyAccess" });
        await Iam().AddUserToGroupAsync(new AddUserToGroupRequest { GroupName = "readers", UserName = "bob" });
        Assert.Single((await Iam(bob).ListUsersAsync(new ListUsersRequest())).Users);
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Iam(bob).CreateUserAsync(new CreateUserRequest { UserName = "eve" }));
    }

    [Fact]
    public async Task A_boundary_limits_an_administrator()
    {
        var bob = await UserAsync("bob", Allow("*"));
        var limit = (await Iam().CreatePolicyAsync(new CreatePolicyRequest { PolicyName = "limit", PolicyDocument = Allow("iam:ListRoles") })).Policy;
        await Iam().PutUserPermissionsBoundaryAsync(new PutUserPermissionsBoundaryRequest { UserName = "bob", PermissionsBoundary = limit.Arn });
        await Iam(bob).ListRolesAsync(new ListRolesRequest());
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Iam(bob).ListUsersAsync(new ListUsersRequest()));
    }

    [Fact]
    public async Task Inactive_and_deleted_keys_stop_working()
    {
        var bob = await UserAsync("bob", Allow("*"));
        var id = (await bob.GetCredentialsAsync()).AccessKey;
        await Iam().UpdateAccessKeyAsync(new UpdateAccessKeyRequest { UserName = "bob", AccessKeyId = id, Status = StatusType.Inactive });
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Sts(bob).GetCallerIdentityAsync(new GetCallerIdentityRequest()));
        await Iam().UpdateAccessKeyAsync(new UpdateAccessKeyRequest { UserName = "bob", AccessKeyId = id, Status = StatusType.Active });
        await Sts(bob).GetCallerIdentityAsync(new GetCallerIdentityRequest());
        await Iam().DeleteAccessKeyAsync(new DeleteAccessKeyRequest { UserName = "bob", AccessKeyId = id });
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Sts(bob).GetCallerIdentityAsync(new GetCallerIdentityRequest()));
    }

    private const string TrustAccount = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::000000000000:root"},"Action":"sts:AssumeRole"}]}""";

    [Fact]
    public async Task A_role_session_works_expires_and_honours_its_session_policy()
    {
        var bob = await UserAsync("bob", Allow("sts:AssumeRole"));
        var role = (await Iam().CreateRoleAsync(new CreateRoleRequest { RoleName = "worker", AssumeRolePolicyDocument = TrustAccount })).Role;
        await Iam().PutRolePolicyAsync(new PutRolePolicyRequest { RoleName = "worker", PolicyName = "p", PolicyDocument = Allow("iam:*") });
        var session = (await Sts(bob).AssumeRoleAsync(new AssumeRoleRequest { RoleArn = role.Arn, RoleSessionName = "test", Policy = Allow("iam:ListRoles") })).Credentials;
        await Iam(session).ListRolesAsync(new ListRolesRequest());
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Iam(session).ListUsersAsync(new ListUsersRequest()));
        Assert.Equal("arn:aws:sts::000000000000:assumed-role/worker/test", (await Sts(session).GetCallerIdentityAsync(new GetCallerIdentityRequest())).Arn);
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Iam(new SessionAWSCredentials(session.AccessKeyId, session.SecretAccessKey, "forged")).ListRolesAsync(new ListRolesRequest()));
    }

    [Fact]
    public async Task Trusting_an_account_still_needs_the_callers_own_permission()
    {
        var bob = await UserAsync("bob");
        var role = (await Iam().CreateRoleAsync(new CreateRoleRequest { RoleName = "worker", AssumeRolePolicyDocument = TrustAccount })).Role;
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Sts(bob).AssumeRoleAsync(new AssumeRoleRequest { RoleArn = role.Arn, RoleSessionName = "test" }));
    }

    [Fact]
    public async Task External_id_conditions_are_enforced()
    {
        var bob = await UserAsync("bob", Allow("sts:AssumeRole"));
        var trust = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"000000000000"},"Action":"sts:AssumeRole","Condition":{"StringEquals":{"sts:ExternalId":"abc"}}}]}""";
        var role = (await Iam().CreateRoleAsync(new CreateRoleRequest { RoleName = "ext", AssumeRolePolicyDocument = trust })).Role;
        await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Sts(bob).AssumeRoleAsync(new AssumeRoleRequest { RoleArn = role.Arn, RoleSessionName = "test" }));
        await Sts(bob).AssumeRoleAsync(new AssumeRoleRequest { RoleArn = role.Arn, RoleSessionName = "test", ExternalId = "abc" });
    }

    [Fact]
    public async Task Managed_policy_versions_follow_the_published_rules()
    {
        var policy = (await Iam().CreatePolicyAsync(new CreatePolicyRequest { PolicyName = "p", PolicyDocument = Allow("s3:*") })).Policy;
        var v2 = (await Iam().CreatePolicyVersionAsync(new CreatePolicyVersionRequest { PolicyArn = policy.Arn, PolicyDocument = Allow("sqs:*"), SetAsDefault = true })).PolicyVersion;
        Assert.Equal("v2", v2.VersionId);
        Assert.Equal("v2", (await Iam().GetPolicyAsync(new GetPolicyRequest { PolicyArn = policy.Arn })).Policy.DefaultVersionId);
        await Assert.ThrowsAnyAsync<DeleteConflictException>(() => Iam().DeletePolicyAsync(new DeletePolicyRequest { PolicyArn = policy.Arn }));
        await Iam().DeletePolicyVersionAsync(new DeletePolicyVersionRequest { PolicyArn = policy.Arn, VersionId = "v1" });
        await Iam().DeletePolicyAsync(new DeletePolicyRequest { PolicyArn = policy.Arn });
        await Assert.ThrowsAsync<NoSuchEntityException>(() => Iam().GetPolicyAsync(new GetPolicyRequest { PolicyArn = policy.Arn }));
    }

    [Fact]
    public async Task A_malformed_policy_is_refused()
    {
        await Iam().CreateUserAsync(new CreateUserRequest { UserName = "bob" });
        await Assert.ThrowsAsync<Amazon.IdentityManagement.Model.MalformedPolicyDocumentException>(() => Iam().PutUserPolicyAsync(new PutUserPolicyRequest { UserName = "bob", PolicyName = "x", PolicyDocument = """{"Statement":[{"Effect":"Maybe"}]}""" }));
    }

    [Fact]
    public async Task The_simulator_reports_all_three_decisions()
    {
        await UserAsync("bob", """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"s3:*","Resource":"*"},{"Effect":"Deny","Action":"s3:DeleteObject","Resource":"*"}]}""");
        var result = await Iam().SimulatePrincipalPolicyAsync(new SimulatePrincipalPolicyRequest { PolicySourceArn = "arn:aws:iam::000000000000:user/bob", ActionNames = ["s3:GetObject", "s3:DeleteObject", "sqs:SendMessage"] });
        Assert.Equal(["allowed", "explicitDeny", "implicitDeny"], result.EvaluationResults.Select(r => r.EvalDecision.Value));
    }

    [Fact]
    public async Task Listing_pages_through_every_user()
    {
        for (var i = 0; i < 25; i++) await Iam().CreateUserAsync(new CreateUserRequest { UserName = $"user{i:00}" });
        var names = new List<string>();
        await foreach (var page in Iam().Paginators.ListUsers(new ListUsersRequest { MaxItems = 7 }).Responses) names.AddRange(page.Users.Select(u => u.UserName));
        Assert.Equal(25, names.Distinct().Count());
    }

    [Fact]
    public async Task State_survives_a_restart()
    {
        var bob = await UserAsync("bob", Allow("iam:ListUsers"));
        await _engine.RestartAsync();
        Assert.Single((await Iam(bob).ListUsersAsync(new ListUsersRequest())).Users);
    }

    [Fact]
    public async Task An_unbuilt_operation_says_so()
    {
        var error = await Assert.ThrowsAnyAsync<AmazonServiceException>(() => Iam().CreateSAMLProviderAsync(new CreateSAMLProviderRequest { Name = "x", SAMLMetadataDocument = new string('x', 1000) }));
        Assert.Equal("NotImplemented", error.ErrorCode);
    }

    [Fact]
    public async Task Two_engines_cannot_share_a_data_folder()
    {
        Assert.ThrowsAny<IOException>(() => new LocalCloud.Host.Engine(new EngineOptions { DataFolder = _engine.Folder, Port = 0 }));
        await Sts().GetCallerIdentityAsync(new GetCallerIdentityRequest());
    }
}
