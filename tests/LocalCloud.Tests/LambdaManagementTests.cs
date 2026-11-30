using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.Runtime;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Creating, changing and protecting functions, versions, aliases, layers and permissions.</summary>
public sealed class LambdaManagementTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private AmazonLambdaClient Client => _engine.Lambda();
    private static readonly byte[] Node = LambdaKit.Zip(("index.js", LambdaKit.NodeCode));

    private Task Make(string name, byte[]? zip = null, Action<CreateFunctionRequest>? tweak = null) => _engine.CreateAsync(name, "nodejs22.x", "index.handler", zip ?? Node, tweak: tweak);

    private async Task WaitUpdatedAsync(string name) =>
        await LambdaKit.Eventually(async () => (await Client.GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = name })).LastUpdateStatus == LastUpdateStatus.Successful, "the update");

    private static byte[] ValueNode(string value) => LambdaKit.Zip(("index.js", $"exports.handler = async () => '{value}';"));

    // ---------------------------------------------------------------- lifecycle

    [Fact]
    public async Task A_function_goes_from_pending_to_active_and_is_listed_and_deleted()
    {
        var role = await _engine.RoleAsync("r1");
        var created = await Client.CreateFunctionAsync(new CreateFunctionRequest
        {
            FunctionName = "life", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { ZipFile = new MemoryStream(Node) },
            Description = "first", Timeout = 5, MemorySize = 256, Tags = new Dictionary<string, string> { ["team"] = "a" },
        });
        Assert.Equal(State.Pending, created.State);
        Assert.Equal("arn:aws:lambda:us-east-1:000000000000:function:life", created.FunctionArn);
        Assert.Equal("$LATEST", created.Version);
        Assert.Equal(5, created.Timeout);
        Assert.Equal(256, created.MemorySize);
        Assert.Equal(PackageType.Zip, created.PackageType);
        await LambdaKit.Eventually(async () => (await Client.GetFunctionAsync(new GetFunctionRequest { FunctionName = "life" })).Configuration.State == State.Active, "active");
        var got = await Client.GetFunctionAsync(new GetFunctionRequest { FunctionName = "life" });
        Assert.Equal("first", got.Configuration.Description);
        Assert.Equal("a", got.Tags["team"]);
        Assert.Equal(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Node)), got.Configuration.CodeSha256);
        Assert.Equal(Node.Length, got.Configuration.CodeSize);
        Assert.Contains("life", (await Client.ListFunctionsAsync(new ListFunctionsRequest())).Functions.Select(f => f.FunctionName));
        await Client.DeleteFunctionAsync(new DeleteFunctionRequest { FunctionName = "life" });
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.GetFunctionAsync(new GetFunctionRequest { FunctionName = "life" }));
        Assert.DoesNotContain("life", (await Client.ListFunctionsAsync(new ListFunctionsRequest())).Functions.Select(f => f.FunctionName));
    }

    [Fact]
    public async Task Invoking_while_pending_and_creating_a_duplicate_are_refused()
    {
        var role = await _engine.RoleAsync("r1");
        await Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "dup", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { ZipFile = new MemoryStream(Node) } });
        await Assert.ThrowsAsync<ResourceConflictException>(() => Client.InvokeAsync(new InvokeRequest { FunctionName = "dup", Payload = "{}" }));
        await LambdaKit.Eventually(async () => (await Client.GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "dup" })).State == State.Active, "active");
        var again = await Assert.ThrowsAsync<ResourceConflictException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "dup", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { ZipFile = new MemoryStream(Node) } }));
        Assert.Contains("dup", again.Message);
    }

    [Fact]
    public async Task Functions_are_listed_in_pages()
    {
        foreach (var n in new[] { "p1", "p2", "p3" }) await Make(n);
        var first = await Client.ListFunctionsAsync(new ListFunctionsRequest { MaxItems = 2 });
        Assert.Equal(2, first.Functions.Count);
        Assert.NotNull(first.NextMarker);
        var second = await Client.ListFunctionsAsync(new ListFunctionsRequest { MaxItems = 2, Marker = first.NextMarker });
        Assert.Single(second.Functions);
        Assert.Null(second.NextMarker);
        Assert.Equal(["p1", "p2", "p3"], first.Functions.Concat(second.Functions).Select(f => f.FunctionName).OrderBy(x => x));
    }

    [Fact]
    public async Task Configuration_and_code_changes_are_applied_and_survive_a_restart()
    {
        await Make("change");
        await Client.UpdateFunctionConfigurationAsync(new UpdateFunctionConfigurationRequest { FunctionName = "change", Description = "new", Timeout = 7, MemorySize = 192 });
        await WaitUpdatedAsync("change");
        await Client.UpdateFunctionCodeAsync(new UpdateFunctionCodeRequest { FunctionName = "change", ZipFile = new MemoryStream(ValueNode("second")) });
        await WaitUpdatedAsync("change");
        await _engine.RestartAsync();
        var config = await Client.GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "change" });
        Assert.Equal("new", config.Description);
        Assert.Equal(7, config.Timeout);
        Assert.Equal(192, config.MemorySize);
        Assert.Equal("second", (await _engine.InvokeAsync("change", new { })).GetString());
    }

    // ---------------------------------------------------------------- validation

    [Fact]
    public async Task Bad_settings_are_refused_with_a_clear_message()
    {
        var role = await _engine.RoleAsync("r1");
        async Task<AmazonLambdaException> Try(Action<CreateFunctionRequest> change)
        {
            var request = new CreateFunctionRequest { FunctionName = "bad", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { ZipFile = new MemoryStream(Node) } };
            change(request);
            return await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(request));
        }
        Assert.Contains("functionName", (await Try(r => r.FunctionName = "bad name!")).Message);
        Assert.Contains("timeout", (await Try(r => r.Timeout = 901)).Message);
        Assert.Contains("memorySize", (await Try(r => r.MemorySize = 20000)).Message);
        Assert.Contains("role", (await Try(r => r.Role = "not-an-arn")).Message);
        Assert.Contains("cannot be assumed", (await Try(r => r.Role = "arn:aws:iam::000000000000:role/missing")).Message);
        Assert.Contains("reserved", (await Try(r => r.Environment = new Amazon.Lambda.Model.Environment { Variables = new() { ["AWS_REGION"] = "x" } })).Message);
        Assert.Contains("runtime", (await Try(r => r.Runtime = new Runtime("nodejs99.x"))).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not built", (await Try(r => r.Runtime = Runtime.Python39)).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Layer version", (await Try(r => r.Layers = ["arn:aws:lambda:us-east-1:000000000000:layer:nothere:1"])).Message);
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.GetFunctionAsync(new GetFunctionRequest { FunctionName = "bad" }));
    }

    [Fact]
    public async Task A_role_that_lambda_cannot_assume_is_refused()
    {
        var iam = new AmazonIdentityManagementServiceClient(_engine.Root, _engine.Configure(new AmazonIdentityManagementServiceConfig()));
        var other = (await iam.CreateRoleAsync(new CreateRoleRequest { RoleName = "ec2only", AssumeRolePolicyDocument = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"ec2.amazonaws.com"},"Action":"sts:AssumeRole"}]}""" })).Role;
        var error = await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "x", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = other.Arn, Code = new FunctionCode { ZipFile = new MemoryStream(Node) } }));
        Assert.Contains("cannot be assumed", error.Message);
    }

    [Fact]
    public async Task A_denied_user_cannot_create_invoke_or_read()
    {
        await Make("guarded");
        var iam = new AmazonIdentityManagementServiceClient(_engine.Root, _engine.Configure(new AmazonIdentityManagementServiceConfig()));
        await iam.CreateUserAsync(new CreateUserRequest { UserName = "nobody" });
        var key = (await iam.CreateAccessKeyAsync(new CreateAccessKeyRequest { UserName = "nobody" })).AccessKey;
        var nobody = _engine.Lambda(new BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey));
        var denied = await Assert.ThrowsAsync<AmazonLambdaException>(() => nobody.InvokeAsync(new InvokeRequest { FunctionName = "guarded", Payload = "{}" }));
        Assert.Equal("AccessDeniedException", denied.ErrorCode);
        await Assert.ThrowsAsync<AmazonLambdaException>(() => nobody.GetFunctionAsync(new GetFunctionRequest { FunctionName = "guarded" }));
        await Assert.ThrowsAsync<AmazonLambdaException>(() => nobody.ListFunctionsAsync(new ListFunctionsRequest()));
        // A resource policy that names the user lets the call through without any identity policy.
        await Client.AddPermissionAsync(new AddPermissionRequest { FunctionName = "guarded", StatementId = "allow-nobody", Action = "lambda:InvokeFunction", Principal = $"arn:aws:iam::000000000000:user/nobody" });
        Assert.Contains("echo", Encoding.UTF8.GetString((await nobody.InvokeAsync(new InvokeRequest { FunctionName = "guarded", Payload = "{\"op\":\"echo\"}" })).Payload.ToArray()));
        await Client.RemovePermissionAsync(new RemovePermissionRequest { FunctionName = "guarded", StatementId = "allow-nobody" });
        await Assert.ThrowsAsync<AmazonLambdaException>(() => nobody.InvokeAsync(new InvokeRequest { FunctionName = "guarded", Payload = "{}" }));
    }

    // ---------------------------------------------------------------- invocation edges

    [Fact]
    public async Task Invocation_edges_are_checked()
    {
        await Make("edges");
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await Client.InvokeAsync(new InvokeRequest { FunctionName = "edges", InvocationType = InvocationType.DryRun, Payload = "{}" })).HttpStatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, (await Client.InvokeAsync(new InvokeRequest { FunctionName = "edges", InvocationType = InvocationType.Event, Payload = "{\"op\":\"echo\"}" })).HttpStatusCode);
        await Assert.ThrowsAsync<InvalidRequestContentException>(() => Client.InvokeAsync(new InvokeRequest { FunctionName = "edges", Payload = "{not json" }));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.InvokeAsync(new InvokeRequest { FunctionName = "nosuch", Payload = "{}" }));
        await Assert.ThrowsAsync<RequestTooLargeException>(() => Client.InvokeAsync(new InvokeRequest { FunctionName = "edges", Payload = "\"" + new string('x', 6 * 1024 * 1024 + 10) + "\"" }));
        await Assert.ThrowsAsync<RequestTooLargeException>(() => Client.InvokeAsync(new InvokeRequest { FunctionName = "edges", InvocationType = InvocationType.Event, Payload = "\"" + new string('x', 1024 * 1024 + 10) + "\"" }));
        var withContext = await Client.InvokeAsync(new InvokeRequest { FunctionName = "edges", ClientContext = """{"custom":{"a":"b"}}""", Payload = """{"op":"echo","x":1}""" });
        Assert.Null(withContext.FunctionError);
    }

    // ---------------------------------------------------------------- versions and aliases

    [Fact]
    public async Task A_published_version_is_frozen_while_latest_moves_on()
    {
        await Make("ver", ValueNode("one"));
        var v1 = await Client.PublishVersionAsync(new PublishVersionRequest { FunctionName = "ver", Description = "first" });
        Assert.Equal("1", v1.Version);
        Assert.EndsWith(":function:ver:1", v1.FunctionArn);
        await Client.UpdateFunctionCodeAsync(new UpdateFunctionCodeRequest { FunctionName = "ver", ZipFile = new MemoryStream(ValueNode("two")) });
        await WaitUpdatedAsync("ver");
        var v2 = await Client.PublishVersionAsync(new PublishVersionRequest { FunctionName = "ver" });
        Assert.Equal("2", v2.Version);
        Assert.Equal("one", (await _engine.InvokeAsync("ver", new { }, "1")).GetString());
        Assert.Equal("two", (await _engine.InvokeAsync("ver", new { }, "2")).GetString());
        Assert.Equal("two", (await _engine.InvokeAsync("ver", new { })).GetString());
        var list = await Client.ListVersionsByFunctionAsync(new ListVersionsByFunctionRequest { FunctionName = "ver" });
        Assert.Equal(["$LATEST", "1", "2"], list.Versions.Select(v => v.Version));
        // Publishing again without any change returns the same version, as AWS does.
        Assert.Equal("2", (await Client.PublishVersionAsync(new PublishVersionRequest { FunctionName = "ver" })).Version);
        var executed = await Client.InvokeAsync(new InvokeRequest { FunctionName = "ver", Qualifier = "1", Payload = "{}" });
        Assert.Equal("1", executed.ExecutedVersion);
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.InvokeAsync(new InvokeRequest { FunctionName = "ver", Qualifier = "9", Payload = "{}" }));
    }

    [Fact]
    public async Task An_alias_points_at_a_version_and_splits_traffic_by_weight()
    {
        await Make("alias", ValueNode("one"));
        await Client.PublishVersionAsync(new PublishVersionRequest { FunctionName = "alias" });
        await Client.UpdateFunctionCodeAsync(new UpdateFunctionCodeRequest { FunctionName = "alias", ZipFile = new MemoryStream(ValueNode("two")) });
        await WaitUpdatedAsync("alias");
        await Client.PublishVersionAsync(new PublishVersionRequest { FunctionName = "alias" });
        var live = await Client.CreateAliasAsync(new CreateAliasRequest { FunctionName = "alias", Name = "live", FunctionVersion = "1" });
        Assert.EndsWith(":function:alias:live", live.AliasArn);
        Assert.Equal("one", (await _engine.InvokeAsync("alias", new { }, "live")).GetString());
        await Assert.ThrowsAsync<ResourceConflictException>(() => Client.CreateAliasAsync(new CreateAliasRequest { FunctionName = "alias", Name = "live", FunctionVersion = "1" }));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.CreateAliasAsync(new CreateAliasRequest { FunctionName = "alias", Name = "bad", FunctionVersion = "7" }));
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.UpdateAliasAsync(new UpdateAliasRequest { FunctionName = "alias", Name = "live", RoutingConfig = new AliasRoutingConfiguration { AdditionalVersionWeights = new() { ["2"] = 1.5 } } }));
        await Client.UpdateAliasAsync(new UpdateAliasRequest { FunctionName = "alias", Name = "live", RoutingConfig = new AliasRoutingConfiguration { AdditionalVersionWeights = new() { ["2"] = 0.5 } } });
        var seen = new HashSet<string>();
        for (var i = 0; i < 40 && seen.Count < 2; i++) seen.Add((await _engine.InvokeAsync("alias", new { }, "live")).GetString()!);
        Assert.Equal(["one", "two"], seen.OrderBy(x => x));
        await Client.UpdateAliasAsync(new UpdateAliasRequest { FunctionName = "alias", Name = "live", RoutingConfig = new AliasRoutingConfiguration { AdditionalVersionWeights = new() } });
        for (var i = 0; i < 8; i++) Assert.Equal("one", (await _engine.InvokeAsync("alias", new { }, "live")).GetString());
        Assert.Single((await Client.ListAliasesAsync(new ListAliasesRequest { FunctionName = "alias" })).Aliases);
        await Client.DeleteAliasAsync(new DeleteAliasRequest { FunctionName = "alias", Name = "live" });
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.GetAliasAsync(new GetAliasRequest { FunctionName = "alias", Name = "live" }));
    }

    [Fact]
    public async Task Versions_and_aliases_survive_a_restart()
    {
        await Make("durable", ValueNode("one"));
        await Client.PublishVersionAsync(new PublishVersionRequest { FunctionName = "durable" });
        await Client.CreateAliasAsync(new CreateAliasRequest { FunctionName = "durable", Name = "prod", FunctionVersion = "1" });
        await _engine.RestartAsync();
        Assert.Equal("one", (await _engine.InvokeAsync("durable", new { }, "prod")).GetString());
        Assert.Equal("1", (await Client.GetAliasAsync(new GetAliasRequest { FunctionName = "durable", Name = "prod" })).FunctionVersion);
    }

    // ---------------------------------------------------------------- permissions, tags, settings

    [Fact]
    public async Task Permissions_are_added_read_and_removed_with_their_rules()
    {
        await Make("perm");
        var added = await Client.AddPermissionAsync(new AddPermissionRequest { FunctionName = "perm", StatementId = "s3-call", Action = "lambda:InvokeFunction", Principal = "s3.amazonaws.com", SourceArn = "arn:aws:s3:::trigger-bucket", SourceAccount = "000000000000" });
        using var statement = JsonDocument.Parse(added.Statement);
        Assert.Equal("s3.amazonaws.com", statement.RootElement.GetProperty("Principal").GetProperty("Service").GetString());
        Assert.Equal("arn:aws:s3:::trigger-bucket", statement.RootElement.GetProperty("Condition").GetProperty("ArnLike").GetProperty("AWS:SourceArn").GetString());
        await Assert.ThrowsAsync<ResourceConflictException>(() => Client.AddPermissionAsync(new AddPermissionRequest { FunctionName = "perm", StatementId = "s3-call", Action = "lambda:InvokeFunction", Principal = "s3.amazonaws.com" }));
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.AddPermissionAsync(new AddPermissionRequest { FunctionName = "perm", StatementId = "bad", Action = "lambda:InvokeFunction", Principal = "not a principal" }));
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.AddPermissionAsync(new AddPermissionRequest { FunctionName = "perm", StatementId = "bad", Action = "ec2:Run", Principal = "s3.amazonaws.com" }));
        var policy = await Client.GetPolicyAsync(new Amazon.Lambda.Model.GetPolicyRequest { FunctionName = "perm" });
        Assert.Contains("s3-call", policy.Policy);
        await Assert.ThrowsAsync<PreconditionFailedException>(() => Client.AddPermissionAsync(new AddPermissionRequest { FunctionName = "perm", StatementId = "other", Action = "lambda:InvokeFunction", Principal = "sns.amazonaws.com", RevisionId = "stale" }));
        await Client.RemovePermissionAsync(new RemovePermissionRequest { FunctionName = "perm", StatementId = "s3-call" });
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.GetPolicyAsync(new Amazon.Lambda.Model.GetPolicyRequest { FunctionName = "perm" }));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.RemovePermissionAsync(new RemovePermissionRequest { FunctionName = "perm", StatementId = "s3-call" }));
    }

    [Fact]
    public async Task Tags_are_added_listed_and_removed()
    {
        var created = await _engine.CreateAsync("tagged", "nodejs22.x", "index.handler", Node);
        await Client.TagResourceAsync(new TagResourceRequest { Resource = created.FunctionArn, Tags = new() { ["a"] = "1", ["b"] = "2" } });
        Assert.Equal(2, (await Client.ListTagsAsync(new ListTagsRequest { Resource = created.FunctionArn })).Tags.Count);
        await Client.UntagResourceAsync(new UntagResourceRequest { Resource = created.FunctionArn, TagKeys = ["a"] });
        Assert.Equal("2", Assert.Single((await Client.ListTagsAsync(new ListTagsRequest { Resource = created.FunctionArn })).Tags).Value);
    }

    [Fact]
    public async Task Concurrency_settings_and_account_limits_are_kept()
    {
        await Make("limits");
        var before = await Client.GetAccountSettingsAsync(new GetAccountSettingsRequest());
        Assert.Equal(1000, before.AccountLimit.ConcurrentExecutions);
        await Client.PutFunctionConcurrencyAsync(new PutFunctionConcurrencyRequest { FunctionName = "limits", ReservedConcurrentExecutions = 50 });
        Assert.Equal(50, (await Client.GetFunctionConcurrencyAsync(new GetFunctionConcurrencyRequest { FunctionName = "limits" })).ReservedConcurrentExecutions);
        Assert.Equal(950, (await Client.GetAccountSettingsAsync(new GetAccountSettingsRequest())).AccountLimit.UnreservedConcurrentExecutions);
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.PutFunctionConcurrencyAsync(new PutFunctionConcurrencyRequest { FunctionName = "limits", ReservedConcurrentExecutions = 950 }));
        await Client.DeleteFunctionConcurrencyAsync(new DeleteFunctionConcurrencyRequest { FunctionName = "limits" });
        Assert.Equal(1000, (await Client.GetAccountSettingsAsync(new GetAccountSettingsRequest())).AccountLimit.UnreservedConcurrentExecutions);
    }

    // ---------------------------------------------------------------- deployment packages

    [Fact]
    public async Task A_package_that_would_escape_its_folder_is_refused()
    {
        var role = await _engine.RoleAsync("r1");
        var evil = LambdaKit.Zip(("index.js", LambdaKit.NodeCode), ("../escape.txt", "x"));
        var error = await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "slip", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { ZipFile = new MemoryStream(evil) } }));
        Assert.Contains("unsafe path", error.Message);
        var rooted = LambdaKit.Zip(("/abs.txt", "x"));
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "slip", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = "arn:aws:iam::000000000000:role/r1", Code = new FunctionCode { ZipFile = new MemoryStream(rooted) } }));
        Assert.False(File.Exists(Path.Combine(_engine.Folder, "lambda", "escape.txt")));
        Assert.False(File.Exists(Path.Combine(_engine.Folder, "escape.txt")));
    }

    [Fact]
    public async Task A_package_that_unpacks_to_far_more_than_it_claims_is_refused()
    {
        var role = await _engine.RoleAsync("r1");
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            using var stream = zip.CreateEntry("big.bin", CompressionLevel.SmallestSize).Open();
            var chunk = new byte[1024 * 1024];
            for (var i = 0; i < 300; i++) stream.Write(chunk);
        }
        Assert.True(memory.Length < 5_000_000, "the test archive must be small enough to upload");
        var error = await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "bomb", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { ZipFile = new MemoryStream(memory.ToArray()) } }));
        Assert.Contains("compresses implausibly well", error.Message);
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.GetFunctionAsync(new GetFunctionRequest { FunctionName = "bomb" }));
    }

    [Fact]
    public async Task Something_that_is_not_a_zip_is_refused()
    {
        var role = await _engine.RoleAsync("r1");
        var error = await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "nozip", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { ZipFile = new MemoryStream(Encoding.UTF8.GetBytes("this is plain text")) } }));
        Assert.Contains("Could not unzip", error.Message);
    }

    [Fact]
    public async Task Code_can_come_from_an_object_in_a_bucket()
    {
        var s3 = new Amazon.S3.AmazonS3Client(_engine.Root, _engine.Configure(new Amazon.S3.AmazonS3Config { ForcePathStyle = true }));
        await s3.PutBucketAsync("code");
        await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = "code", Key = "fn.zip", InputStream = new MemoryStream(ValueNode("from-bucket")) });
        var role = await _engine.RoleAsync("r1");
        await Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "frombucket", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Code = new FunctionCode { S3Bucket = "code", S3Key = "fn.zip" } });
        await LambdaKit.Eventually(async () => (await Client.GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "frombucket" })).State == State.Active, "active");
        Assert.Equal("from-bucket", (await _engine.InvokeAsync("frombucket", new { })).GetString());
        var missing = await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "nokey", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = "arn:aws:iam::000000000000:role/r1", Code = new FunctionCode { S3Bucket = "code", S3Key = "absent.zip" } }));
        Assert.Contains("NoSuchKey", missing.Message);
    }

    // ---------------------------------------------------------------- layers

    [Fact]
    public async Task A_layer_version_is_published_listed_read_and_deleted()
    {
        var zip = LambdaKit.Zip(("nodejs/node_modules/laymod/index.js", "module.exports = { value: 'one' };"));
        var published = await Client.PublishLayerVersionAsync(new PublishLayerVersionRequest { LayerName = "common", Description = "d", CompatibleRuntimes = ["nodejs22.x"], Content = new LayerVersionContentInput { ZipFile = new MemoryStream(zip) }, LicenseInfo = "MIT" });
        Assert.Equal(1, published.Version);
        Assert.Equal("arn:aws:lambda:us-east-1:000000000000:layer:common:1", published.LayerVersionArn);
        Assert.Equal(zip.Length, published.Content.CodeSize);
        var second = await Client.PublishLayerVersionAsync(new PublishLayerVersionRequest { LayerName = "common", Content = new LayerVersionContentInput { ZipFile = new MemoryStream(zip) } });
        Assert.Equal(2, second.Version);
        var versions = await Client.ListLayerVersionsAsync(new ListLayerVersionsRequest { LayerName = "common", MaxItems = 1 });
        Assert.Equal(2, Assert.Single(versions.LayerVersions).Version);
        Assert.NotNull(versions.NextMarker);
        Assert.Equal(1, Assert.Single((await Client.ListLayerVersionsAsync(new ListLayerVersionsRequest { LayerName = "common", Marker = versions.NextMarker })).LayerVersions).Version);
        Assert.Equal("MIT", (await Client.GetLayerVersionAsync(new GetLayerVersionRequest { LayerName = "common", VersionNumber = 1 })).LicenseInfo);
        Assert.Equal(1, (await Client.GetLayerVersionByArnAsync(new GetLayerVersionByArnRequest { Arn = published.LayerVersionArn })).Version);
        Assert.Equal("common", Assert.Single((await Client.ListLayersAsync(new ListLayersRequest())).Layers).LayerName);
        Assert.Empty((await Client.ListLayersAsync(new ListLayersRequest { CompatibleRuntime = "python3.12" })).Layers);
        await Client.DeleteLayerVersionAsync(new DeleteLayerVersionRequest { LayerName = "common", VersionNumber = 1 });
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.GetLayerVersionAsync(new GetLayerVersionRequest { LayerName = "common", VersionNumber = 1 }));
        await Client.DeleteLayerVersionAsync(new DeleteLayerVersionRequest { LayerName = "common", VersionNumber = 1 });
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.PublishLayerVersionAsync(new PublishLayerVersionRequest { LayerName = "bad name", Content = new LayerVersionContentInput { ZipFile = new MemoryStream(zip) } }));
    }

    [Fact]
    public async Task Functions_use_layers_on_node_and_python_and_keep_working_when_a_version_is_deleted()
    {
        var node = await Client.PublishLayerVersionAsync(new PublishLayerVersionRequest { LayerName = "nodelay", Content = new LayerVersionContentInput { ZipFile = new MemoryStream(LambdaKit.Zip(("nodejs/node_modules/laymod/index.js", "module.exports = { value: 'node-layer' };"))) } });
        var python = await Client.PublishLayerVersionAsync(new PublishLayerVersionRequest { LayerName = "pylay", Content = new LayerVersionContentInput { ZipFile = new MemoryStream(LambdaKit.Zip(("python/laymod.py", "value = 'python-layer'"))) } });
        await _engine.CreateAsync("uses-node-layer", "nodejs22.x", "index.handler", Node, tweak: r => r.Layers = [node.LayerVersionArn]);
        await _engine.CreateAsync("uses-py-layer", "python3.12", "index.handler", LambdaKit.Zip(("index.py", LambdaKit.PythonCode)), tweak: r => r.Layers = [python.LayerVersionArn]);
        Assert.Equal("node-layer", (await _engine.InvokeAsync("uses-node-layer", new { op = "layer", module = "laymod" })).GetString());
        Assert.Equal("python-layer", (await _engine.InvokeAsync("uses-py-layer", new { op = "layer", module = "laymod" })).GetString());
        var config = await Client.GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "uses-node-layer" });
        Assert.Equal(node.LayerVersionArn, Assert.Single(config.Layers).Arn);
        await Client.DeleteLayerVersionAsync(new DeleteLayerVersionRequest { LayerName = "nodelay", VersionNumber = 1 });
        await _engine.RestartAsync();
        Assert.Equal("node-layer", (await _engine.InvokeAsync("uses-node-layer", new { op = "layer", module = "laymod" })).GetString());
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.UpdateFunctionConfigurationAsync(new UpdateFunctionConfigurationRequest { FunctionName = "uses-py-layer", Layers = [node.LayerVersionArn] }));
    }

    [Fact]
    public async Task Later_layers_win_and_more_than_five_are_refused()
    {
        var arns = new List<string>();
        for (var i = 1; i <= 6; i++)
        {
            var layer = await Client.PublishLayerVersionAsync(new PublishLayerVersionRequest { LayerName = "l" + i, Content = new LayerVersionContentInput { ZipFile = new MemoryStream(LambdaKit.Zip(("nodejs/node_modules/laymod/index.js", $"module.exports = {{ value: 'layer-{i}' }};"))) } });
            arns.Add(layer.LayerVersionArn);
        }
        var role = await _engine.RoleAsync("r1");
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.CreateFunctionAsync(new CreateFunctionRequest { FunctionName = "six", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role, Layers = arns, Code = new FunctionCode { ZipFile = new MemoryStream(Node) } }));
        await _engine.CreateAsync("two-layers", "nodejs22.x", "index.handler", Node, tweak: r => r.Layers = [arns[0], arns[1]]);
        Assert.Equal("layer-2", (await _engine.InvokeAsync("two-layers", new { op = "layer", module = "laymod" })).GetString());
    }

    [Fact]
    public async Task Layer_permissions_are_added_read_and_removed()
    {
        var layer = await Client.PublishLayerVersionAsync(new PublishLayerVersionRequest { LayerName = "shared", Content = new LayerVersionContentInput { ZipFile = new MemoryStream(Node) } });
        var added = await Client.AddLayerVersionPermissionAsync(new AddLayerVersionPermissionRequest { LayerName = "shared", VersionNumber = 1, StatementId = "everyone", Action = "lambda:GetLayerVersion", Principal = "*" });
        Assert.Contains("everyone", added.Statement);
        await Assert.ThrowsAsync<ResourceConflictException>(() => Client.AddLayerVersionPermissionAsync(new AddLayerVersionPermissionRequest { LayerName = "shared", VersionNumber = 1, StatementId = "everyone", Action = "lambda:GetLayerVersion", Principal = "*" }));
        await Assert.ThrowsAsync<InvalidParameterValueException>(() => Client.AddLayerVersionPermissionAsync(new AddLayerVersionPermissionRequest { LayerName = "shared", VersionNumber = 1, StatementId = "x", Action = "lambda:InvokeFunction", Principal = "*" }));
        Assert.Contains("everyone", (await Client.GetLayerVersionPolicyAsync(new GetLayerVersionPolicyRequest { LayerName = "shared", VersionNumber = 1 })).Policy);
        await Client.RemoveLayerVersionPermissionAsync(new RemoveLayerVersionPermissionRequest { LayerName = "shared", VersionNumber = 1, StatementId = "everyone" });
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Client.GetLayerVersionPolicyAsync(new GetLayerVersionPolicyRequest { LayerName = "shared", VersionNumber = 1 }));
        Assert.Contains("shared", layer.LayerArn);
    }
}
