using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class Ec2InstanceProfileTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();
    private AmazonIdentityManagementServiceClient Iam() => new(_engine.Root, _engine.Configure(new AmazonIdentityManagementServiceConfig()));

    private const string Trust = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"ec2.amazonaws.com"},"Action":"sts:AssumeRole"}]}""";

    [Fact]
    public async Task A_profile_holds_one_role_and_deletes_only_when_empty()
    {
        var iam = Iam();
        await iam.CreateRoleAsync(new CreateRoleRequest { RoleName = "r1", AssumeRolePolicyDocument = Trust });
        await iam.CreateRoleAsync(new CreateRoleRequest { RoleName = "r2", AssumeRolePolicyDocument = Trust });
        var created = await iam.CreateInstanceProfileAsync(new CreateInstanceProfileRequest { InstanceProfileName = "p1", Path = "/app/" });
        Assert.Equal("arn:aws:iam::000000000000:instance-profile/app/p1", created.InstanceProfile.Arn);
        await iam.AddRoleToInstanceProfileAsync(new AddRoleToInstanceProfileRequest { InstanceProfileName = "p1", RoleName = "r1" });
        var limit = await Assert.ThrowsAsync<LimitExceededException>(() => iam.AddRoleToInstanceProfileAsync(new AddRoleToInstanceProfileRequest { InstanceProfileName = "p1", RoleName = "r2" }));
        Assert.Contains("1", limit.Message);
        var fetched = await iam.GetInstanceProfileAsync(new GetInstanceProfileRequest { InstanceProfileName = "p1" });
        Assert.Equal("r1", Assert.Single(fetched.InstanceProfile.Roles).RoleName);
        Assert.Single((await iam.ListInstanceProfilesForRoleAsync(new ListInstanceProfilesForRoleRequest { RoleName = "r1" })).InstanceProfiles);
        await Assert.ThrowsAsync<DeleteConflictException>(() => iam.DeleteInstanceProfileAsync(new DeleteInstanceProfileRequest { InstanceProfileName = "p1" }));
        await iam.RemoveRoleFromInstanceProfileAsync(new RemoveRoleFromInstanceProfileRequest { InstanceProfileName = "p1", RoleName = "r1" });
        await iam.DeleteInstanceProfileAsync(new DeleteInstanceProfileRequest { InstanceProfileName = "p1" });
        await Assert.ThrowsAsync<NoSuchEntityException>(() => iam.GetInstanceProfileAsync(new GetInstanceProfileRequest { InstanceProfileName = "p1" }));
    }

    [Fact]
    public async Task Names_are_unique_and_validated()
    {
        var iam = Iam();
        await iam.CreateInstanceProfileAsync(new CreateInstanceProfileRequest { InstanceProfileName = "dup" });
        await Assert.ThrowsAsync<EntityAlreadyExistsException>(() => iam.CreateInstanceProfileAsync(new CreateInstanceProfileRequest { InstanceProfileName = "DUP" }));
        await Assert.ThrowsAnyAsync<AmazonIdentityManagementServiceException>(() => iam.CreateInstanceProfileAsync(new CreateInstanceProfileRequest { InstanceProfileName = "bad name!" }));
    }
}
