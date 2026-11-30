using System.Text;
using System.Text.RegularExpressions;
using Amazon.KeyManagementService.Model;
using Tag = Amazon.SecretsManager.Model.Tag;
using TagResourceRequest = Amazon.SecretsManager.Model.TagResourceRequest;
using UntagResourceRequest = Amazon.SecretsManager.Model.UntagResourceRequest;
using Amazon.SecretsManager;
using Amazon.SecretsManager.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Secrets and their versions: values, labels, deletion, listing and tags.</summary>
public sealed class SecretsTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private AmazonSecretsManagerClient _sm = null!;

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _sm = _engine.Secrets();
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private static string Text(MemoryStream? stream) => Encoding.UTF8.GetString(stream!.ToArray());

    [Fact]
    public async Task A_secret_is_created_and_read_by_name_full_arn_and_partial_arn()
    {
        var created = await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "app/db", SecretString = "hunter2", Description = "the database" });
        Assert.Matches(new Regex(@"^arn:aws:secretsmanager:us-east-1:000000000000:secret:app/db-[A-Za-z0-9]{6}$"), created.ARN);
        Assert.NotEmpty(created.VersionId);

        var partial = created.ARN[..^7];
        foreach (var id in new[] { "app/db", created.ARN, partial })
        {
            var value = await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = id });
            Assert.Equal("hunter2", value.SecretString);
            Assert.Equal(created.VersionId, value.VersionId);
            Assert.Equal(["AWSCURRENT"], value.VersionStages);
            Assert.Equal(created.ARN, value.ARN);
        }
        var described = await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "app/db" });
        Assert.Equal("the database", described.Description);
        Assert.Equal(["AWSCURRENT"], described.VersionIdsToStages[created.VersionId]);
        Assert.NotNull(described.CreatedDate);
    }

    [Fact]
    public async Task Binary_values_come_back_byte_for_byte()
    {
        var bytes = new byte[] { 0, 1, 2, 250, 251, 252, 255 };
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "blob", SecretBinary = new MemoryStream(bytes) });
        var value = await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "blob" });
        Assert.Equal(bytes, value.SecretBinary.ToArray());
        Assert.Null(value.SecretString);
    }

    [Fact]
    public async Task Bad_requests_are_refused_with_the_published_codes()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "once", SecretString = "a" });
        Assert.Equal("ResourceExistsException", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "once", SecretString = "b" })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "has space", SecretString = "a" })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "both", SecretString = "a", SecretBinary = SecurityKit.Stream("b") })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "tok", SecretString = "a", ClientRequestToken = "short" })));
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "absent" })));
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "once", VersionStage = "NOPE" })));
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "once", VersionId = SecretsKit.Token() })));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "rep", SecretString = "a", AddReplicaRegions = [new ReplicaRegionType { Region = "us-west-2" }] })));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _sm.ReplicateSecretToRegionsAsync(new ReplicateSecretToRegionsRequest { SecretId = "once", AddReplicaRegions = [new ReplicaRegionType { Region = "us-west-2" }] })));
    }

    [Fact]
    public async Task The_same_client_token_repeats_a_call_and_a_different_value_is_refused()
    {
        var token = SecretsKit.Token();
        var first = await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "idem", SecretString = "v1", ClientRequestToken = token });
        var again = await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "idem", SecretString = "v1", ClientRequestToken = token });
        Assert.Equal(first.VersionId, again.VersionId);
        Assert.Equal(first.ARN, again.ARN);
        Assert.Equal("ResourceExistsException", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "idem", SecretString = "other", ClientRequestToken = token })));

        var put = SecretsKit.Token();
        var one = await _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "idem", SecretString = "v2", ClientRequestToken = put });
        var two = await _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "idem", SecretString = "v2", ClientRequestToken = put });
        Assert.Equal(one.VersionId, two.VersionId);
        Assert.Equal("ResourceExistsException", await SecurityKit.CodeOf(() => _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "idem", SecretString = "different", ClientRequestToken = put })));
        Assert.Equal(2, (await _sm.ListSecretVersionIdsAsync(new ListSecretVersionIdsRequest { SecretId = "idem" })).Versions.Count);
    }

    [Fact]
    public async Task A_new_current_version_pushes_the_old_one_to_previous()
    {
        var v1 = (await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "stages", SecretString = "one" })).VersionId;
        var v2 = (await _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "stages", SecretString = "two" })).VersionId;
        var v3 = (await _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "stages", SecretString = "three" })).VersionId;

        var map = (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "stages" })).VersionIdsToStages;
        Assert.Equal(["AWSCURRENT"], map[v3]);
        Assert.Equal(["AWSPREVIOUS"], map[v2]);
        Assert.False(map.ContainsKey(v1));
        Assert.Equal("two", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "stages", VersionStage = "AWSPREVIOUS" })).SecretString);
        Assert.Equal("one", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "stages", VersionId = v1 })).SecretString);

        var all = await _sm.ListSecretVersionIdsAsync(new ListSecretVersionIdsRequest { SecretId = "stages", IncludeDeprecated = true });
        Assert.Equal(3, all.Versions.Count);
        Assert.Equal(2, (await _sm.ListSecretVersionIdsAsync(new ListSecretVersionIdsRequest { SecretId = "stages" })).Versions.Count);
    }

    [Fact]
    public async Task Moving_labels_by_hand_follows_the_rules()
    {
        var v1 = (await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "move", SecretString = "one" })).VersionId;
        var v2 = (await _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "move", SecretString = "two", VersionStages = ["AWSPENDING"] })).VersionId;
        Assert.Equal("one", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "move" })).SecretString);

        // The label sits on another version, so the request has to name it.
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "move", VersionStage = "AWSCURRENT", MoveToVersionId = v2 })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "move", VersionStage = "AWSCURRENT", MoveToVersionId = v2, RemoveFromVersionId = v2 })));
        await _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "move", VersionStage = "AWSCURRENT", MoveToVersionId = v2, RemoveFromVersionId = v1 });

        var map = (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "move" })).VersionIdsToStages;
        Assert.Equal(["AWSCURRENT", "AWSPENDING"], map[v2].Order().ToList());
        Assert.Equal(["AWSPREVIOUS"], map[v1]);

        // Rolling back: the old version takes the label again and the roles swap.
        await _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "move", VersionStage = "AWSCURRENT", MoveToVersionId = v1, RemoveFromVersionId = v2 });
        Assert.Equal("one", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "move" })).SecretString);
        Assert.Equal("two", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "move", VersionStage = "AWSPREVIOUS" })).SecretString);

        // A custom label can be attached and removed.
        await _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "move", VersionStage = "blue", MoveToVersionId = v2 });
        Assert.Equal("two", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "move", VersionStage = "blue" })).SecretString);
        await _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "move", VersionStage = "blue", RemoveFromVersionId = v2 });
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "move", VersionStage = "blue" })));
    }

    [Fact]
    public async Task A_version_holds_twenty_labels_and_not_more()
    {
        var v1 = (await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "labels", SecretString = "one" })).VersionId;
        for (var i = 0; i < 19; i++)
            await _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "labels", VersionStage = "label" + i, MoveToVersionId = v1 });
        Assert.Equal(20, (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "labels" })).VersionIdsToStages[v1].Count);
        Assert.Equal("LimitExceededException", await SecurityKit.CodeOf(() => _sm.UpdateSecretVersionStageAsync(new UpdateSecretVersionStageRequest { SecretId = "labels", VersionStage = "one-too-many", MoveToVersionId = v1 })));
    }

    [Fact]
    public async Task Deletion_waits_for_the_recovery_window_and_can_be_undone()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "doomed", SecretString = "x" });
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.DeleteSecretAsync(new DeleteSecretRequest { SecretId = "doomed", RecoveryWindowInDays = 3 })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.DeleteSecretAsync(new DeleteSecretRequest { SecretId = "doomed", RecoveryWindowInDays = 7, ForceDeleteWithoutRecovery = true })));

        var deleted = await _sm.DeleteSecretAsync(new DeleteSecretRequest { SecretId = "doomed", RecoveryWindowInDays = 7 });
        Assert.InRange((deleted.DeletionDate!.Value - DateTime.UtcNow).TotalDays, 6.9, 7.1);
        Assert.Equal("InvalidRequestException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "doomed" })));
        Assert.Equal("InvalidRequestException", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "doomed", SecretString = "y" })));
        Assert.NotNull((await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "doomed" })).DeletedDate);
        Assert.Empty((await _sm.ListSecretsAsync(new ListSecretsRequest())).SecretList);
        Assert.Single((await _sm.ListSecretsAsync(new ListSecretsRequest { IncludePlannedDeletion = true })).SecretList);

        await _sm.RestoreSecretAsync(new RestoreSecretRequest { SecretId = "doomed" });
        Assert.Equal("x", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "doomed" })).SecretString);

        await _sm.DeleteSecretAsync(new DeleteSecretRequest { SecretId = "doomed", RecoveryWindowInDays = 7 });
        _engine.Advance(TimeSpan.FromDays(8));
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "doomed" })));
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "doomed", SecretString = "fresh" });

        await _sm.DeleteSecretAsync(new DeleteSecretRequest { SecretId = "doomed", ForceDeleteWithoutRecovery = true });
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "doomed" })));
    }

    [Fact]
    public async Task Listing_filters_sorts_and_pages()
    {
        foreach (var name in new[] { "prod/a", "prod/b", "prod/c", "dev/a", "dev/b" })
            await _sm.CreateSecretAsync(new CreateSecretRequest { Name = name, SecretString = "x", Description = name.StartsWith("prod") ? "production" : "development", Tags = [new Tag { Key = "team", Value = name[..3] }] });

        var names = new List<string>();
        string? token = null;
        do
        {
            var page = await _sm.ListSecretsAsync(new ListSecretsRequest { MaxResults = 2, NextToken = token, Filters = [new Filter { Key = FilterNameStringType.Name, Values = ["prod/"] }] });
            Assert.True(page.SecretList.Count <= 2);
            names.AddRange(page.SecretList.Select(s => s.Name));
            token = page.NextToken;
        } while (token is not null);
        Assert.Equal(["prod/a", "prod/b", "prod/c"], names);

        var desc = await _sm.ListSecretsAsync(new ListSecretsRequest { SortOrder = SortOrderType.Desc });
        Assert.Equal(["prod/c", "prod/b", "prod/a", "dev/b", "dev/a"], desc.SecretList.Select(s => s.Name));
        var negated = await _sm.ListSecretsAsync(new ListSecretsRequest { Filters = [new Filter { Key = FilterNameStringType.Name, Values = ["!prod/"] }] });
        Assert.Equal(["dev/a", "dev/b"], negated.SecretList.Select(s => s.Name));
        var byTag = await _sm.ListSecretsAsync(new ListSecretsRequest { Filters = [new Filter { Key = FilterNameStringType.TagValue, Values = ["dev"] }] });
        Assert.Equal(2, byTag.SecretList.Count);
        var byDescription = await _sm.ListSecretsAsync(new ListSecretsRequest { Filters = [new Filter { Key = FilterNameStringType.Description, Values = ["production"] }] });
        Assert.Equal(3, byDescription.SecretList.Count);
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.ListSecretsAsync(new ListSecretsRequest { MaxResults = 101 })));
        Assert.Equal("InvalidNextTokenException", await SecurityKit.CodeOf(() => _sm.ListSecretsAsync(new ListSecretsRequest { NextToken = "!!" })));
    }

    [Fact]
    public async Task Batch_reads_report_each_secret_on_its_own()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "b/one", SecretString = "1" });
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "b/two", SecretString = "2" });
        var byList = await _sm.BatchGetSecretValueAsync(new BatchGetSecretValueRequest { SecretIdList = ["b/one", "b/two", "b/missing"] });
        Assert.Equal(["1", "2"], byList.SecretValues.Select(v => v.SecretString).Order());
        var error = Assert.Single(byList.Errors);
        Assert.Equal("b/missing", error.SecretId);
        Assert.Equal("ResourceNotFoundException", error.ErrorCode);

        var byFilter = await _sm.BatchGetSecretValueAsync(new BatchGetSecretValueRequest { Filters = [new Filter { Key = FilterNameStringType.Name, Values = ["b/"] }], MaxResults = 1 });
        Assert.Single(byFilter.SecretValues);
        Assert.NotNull(byFilter.NextToken);
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.BatchGetSecretValueAsync(new BatchGetSecretValueRequest())));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.BatchGetSecretValueAsync(new BatchGetSecretValueRequest { SecretIdList = [.. Enumerable.Repeat("b/one", 21)] })));
    }

    [Fact]
    public async Task Tags_are_added_replaced_and_removed()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "tagged", SecretString = "x", Tags = [new Tag { Key = "a", Value = "1" }] });
        await _sm.TagResourceAsync(new TagResourceRequest { SecretId = "tagged", Tags = [new Tag { Key = "a", Value = "2" }, new Tag { Key = "b", Value = "3" }] });
        var tags = (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "tagged" })).Tags.ToDictionary(t => t.Key, t => t.Value);
        Assert.Equal(new Dictionary<string, string> { ["a"] = "2", ["b"] = "3" }, tags);
        await _sm.UntagResourceAsync(new UntagResourceRequest { SecretId = "tagged", TagKeys = ["a"] });
        Assert.Equal(["b"], (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "tagged" })).Tags.Select(t => t.Key));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.TagResourceAsync(new TagResourceRequest { SecretId = "tagged", Tags = [new Tag { Key = "aws:reserved", Value = "x" }] })));
        var many = Enumerable.Range(0, 51).Select(i => new Tag { Key = "k" + i, Value = "v" }).ToList();
        Assert.Equal("LimitExceededException", await SecurityKit.CodeOf(() => _sm.TagResourceAsync(new TagResourceRequest { SecretId = "tagged", Tags = many })));
    }

    [Fact]
    public async Task Update_changes_the_description_and_adds_a_version_for_a_new_value()
    {
        var first = await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "upd", SecretString = "one" });
        var update = await _sm.UpdateSecretAsync(new UpdateSecretRequest { SecretId = "upd", Description = "new words" });
        Assert.Null(update.VersionId);
        var changed = await _sm.UpdateSecretAsync(new UpdateSecretRequest { SecretId = "upd", SecretString = "two" });
        Assert.NotEqual(first.VersionId, changed.VersionId);
        Assert.Equal("two", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "upd" })).SecretString);
        Assert.Equal("one", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "upd", VersionStage = "AWSPREVIOUS" })).SecretString);
        Assert.Equal("new words", (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "upd" })).Description);
    }

    [Fact]
    public async Task Random_passwords_follow_the_options()
    {
        var plain = (await _sm.GetRandomPasswordAsync(new GetRandomPasswordRequest { PasswordLength = 40, ExcludePunctuation = true })).RandomPassword;
        Assert.Equal(40, plain.Length);
        Assert.Matches("^[A-Za-z0-9]+$", plain);
        Assert.Matches("[a-z]", plain);
        Assert.Matches("[A-Z]", plain);
        Assert.Matches("[0-9]", plain);
        var digits = (await _sm.GetRandomPasswordAsync(new GetRandomPasswordRequest { PasswordLength = 16, ExcludeUppercase = true, ExcludeLowercase = true, ExcludePunctuation = true })).RandomPassword;
        Assert.Matches("^[0-9]{16}$", digits);
        var withoutX = (await _sm.GetRandomPasswordAsync(new GetRandomPasswordRequest { PasswordLength = 200, ExcludeCharacters = "abc123" })).RandomPassword;
        Assert.DoesNotMatch("[abc123]", withoutX);
        Assert.Equal(32, (await _sm.GetRandomPasswordAsync(new GetRandomPasswordRequest())).RandomPassword.Length);
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.GetRandomPasswordAsync(new GetRandomPasswordRequest { PasswordLength = 0 })));
        Assert.Equal("InvalidParameterException", await SecurityKit.CodeOf(() => _sm.GetRandomPasswordAsync(new GetRandomPasswordRequest { PasswordLength = 2 })));
        Assert.Equal("InvalidRequestException", await SecurityKit.CodeOf(() => _sm.GetRandomPasswordAsync(new GetRandomPasswordRequest { ExcludeNumbers = true, ExcludePunctuation = true, ExcludeLowercase = true, ExcludeUppercase = true })));
    }

    [Fact]
    public async Task Values_survive_a_restart_and_never_appear_in_the_data_folder()
    {
        var plain = "needle-" + Guid.NewGuid().ToString("N");
        var binary = new byte[] { 9, 8, 7, 6, 5, 4, 3, 2, 1, 200, 201, 202, 203, 204, 205, 206 };
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "kept/text", SecretString = plain });
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "kept/binary", SecretBinary = new MemoryStream(binary) });
        await _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "kept/text", SecretString = plain + "-second" });

        await _engine.RestartAsync();
        _sm = _engine.Secrets();
        Assert.Equal(plain + "-second", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "kept/text" })).SecretString);
        Assert.Equal(plain, (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "kept/text", VersionStage = "AWSPREVIOUS" })).SecretString);
        Assert.Equal(binary, (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "kept/binary" })).SecretBinary.ToArray());

        await _engine.RestartAsync();
        SecurityKit.AssertPresent(_engine.Folder, Encoding.UTF8.GetBytes("kept/text"));
        SecurityKit.AssertAbsent(_engine.Folder, Encoding.UTF8.GetBytes(plain), binary);
    }

    [Fact]
    public async Task Parallel_writers_keep_exactly_one_current_version()
    {
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "busy", SecretString = "start" });
        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "busy", SecretString = "value" + i })));
        var map = (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "busy" })).VersionIdsToStages;
        Assert.Single(map.Where(p => p.Value.Contains("AWSCURRENT")));
        Assert.Single(map.Where(p => p.Value.Contains("AWSPREVIOUS")));
        Assert.Equal(25, (await _sm.ListSecretVersionIdsAsync(new ListSecretVersionIdsRequest { SecretId = "busy", IncludeDeprecated = true })).Versions.Count);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            try { await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "race", SecretString = "x" }); return "created"; }
            catch (AmazonSecretsManagerException e) { return e.ErrorCode; }
        }));
        Assert.Single(results, "created");
        Assert.All(results.Where(r => r != "created"), r => Assert.Equal("ResourceExistsException", r));
    }

    [Fact]
    public async Task A_secret_sealed_with_a_customer_key_needs_a_usable_key()
    {
        var kms = _engine.Kms();
        var key = (await kms.CreateKeyAsync(new CreateKeyRequest())).KeyMetadata;
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "keyed", SecretString = "sealed", KmsKeyId = key.KeyId });
        Assert.Equal(key.KeyId, (await _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "keyed" })).KmsKeyId);
        Assert.Equal("sealed", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "keyed" })).SecretString);
        Assert.Contains(key.KeyId, (await _sm.ListSecretVersionIdsAsync(new ListSecretVersionIdsRequest { SecretId = "keyed" })).Versions[0].KmsKeyIds[0]);

        await kms.DisableKeyAsync(new DisableKeyRequest { KeyId = key.KeyId });
        Assert.Equal("InvalidRequestException", await SecurityKit.CodeOf(() => _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "keyed" })));
        Assert.Equal("InvalidRequestException", await SecurityKit.CodeOf(() => _sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "keyed", SecretString = "more" })));
        await kms.EnableKeyAsync(new EnableKeyRequest { KeyId = key.KeyId });
        Assert.Equal("sealed", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "keyed" })).SecretString);

        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.CreateSecretAsync(new CreateSecretRequest { Name = "nokey", SecretString = "x", KmsKeyId = Guid.NewGuid().ToString() })));
        Assert.Equal("ResourceNotFoundException", await SecurityKit.CodeOf(() => _sm.DescribeSecretAsync(new DescribeSecretRequest { SecretId = "nokey" })));
    }

    [Fact]
    public async Task Changing_the_key_seals_the_versions_in_use_again()
    {
        var kms = _engine.Kms();
        var first = (await kms.CreateKeyAsync(new CreateKeyRequest())).KeyMetadata.KeyId;
        var second = (await kms.CreateKeyAsync(new CreateKeyRequest())).KeyMetadata.KeyId;
        await _sm.CreateSecretAsync(new CreateSecretRequest { Name = "rekey", SecretString = "one", KmsKeyId = first });
        await _sm.UpdateSecretAsync(new UpdateSecretRequest { SecretId = "rekey", KmsKeyId = second });
        await kms.ScheduleKeyDeletionAsync(new ScheduleKeyDeletionRequest { KeyId = first, PendingWindowInDays = 7 });
        Assert.Equal("one", (await _sm.GetSecretValueAsync(new GetSecretValueRequest { SecretId = "rekey" })).SecretString);
        Assert.Contains(second, (await _sm.ListSecretVersionIdsAsync(new ListSecretVersionIdsRequest { SecretId = "rekey" })).Versions[0].KmsKeyIds[0]);
    }
}
