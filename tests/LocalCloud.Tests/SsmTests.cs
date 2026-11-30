using System.Text;
using Amazon.KeyManagementService.Model;
using Amazon.SecretsManager.Model;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Xunit;
using Tag = Amazon.SimpleSystemsManagement.Model.Tag;

namespace LocalCloud.Tests;

/// <summary>Parameter Store: values, versions, labels, hierarchy, encryption and access.</summary>
public sealed class SsmTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private AmazonSimpleSystemsManagementClient _ssm = null!;

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _ssm = _engine.Ssm();
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private Task<PutParameterResponse> Put(string name, string value, ParameterType? type = null, bool overwrite = false) =>
        _ssm.PutParameterAsync(new PutParameterRequest { Name = name, Value = value, Type = type ?? ParameterType.String, Overwrite = overwrite });

    [Fact]
    public async Task A_parameter_is_stored_read_and_versioned()
    {
        var put = await Put("/app/color", "red");
        Assert.Equal(1, put.Version);
        Assert.Equal(ParameterTier.Standard, put.Tier);
        var read = (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/app/color" })).Parameter;
        Assert.Equal("red", read.Value);
        Assert.Equal(1, read.Version);
        Assert.Equal("/app/color", read.Name);
        Assert.Equal(ParameterType.String, read.Type);
        Assert.Equal("arn:aws:ssm:us-east-1:000000000000:parameter/app/color", read.ARN);
        Assert.Equal("text", read.DataType);

        Assert.Equal("ParameterAlreadyExists", await SecurityKit.CodeOf(() => Put("/app/color", "blue")));
        Assert.Equal(2, (await Put("/app/color", "blue", overwrite: true)).Version);
        Assert.Equal("blue", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/app/color" })).Parameter.Value);
        Assert.Equal("red", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/app/color:1" })).Parameter.Value);
        Assert.Equal(":1", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/app/color:1" })).Parameter.Selector);
        Assert.Equal("ParameterVersionNotFound", await SecurityKit.CodeOf(() => _ssm.GetParameterAsync(new GetParameterRequest { Name = "/app/color:9" })));
        Assert.Equal("ParameterNotFound", await SecurityKit.CodeOf(() => _ssm.GetParameterAsync(new GetParameterRequest { Name = "/app/absent" })));

        var byArn = await _ssm.GetParameterAsync(new GetParameterRequest { Name = read.ARN });
        Assert.Equal("blue", byArn.Parameter.Value);
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("/trailing/")]
    [InlineData("/double//slash")]
    [InlineData("/aws/forbidden")]
    [InlineData("awsname")]
    [InlineData("/SSMthing")]
    [InlineData("noslash/level")]
    public async Task Bad_names_are_refused(string name) =>
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => Put(name, "x")));

    [Fact]
    public async Task A_hierarchy_has_at_most_fifteen_levels()
    {
        await Put("/" + string.Join("/", Enumerable.Repeat("a", 15)), "ok");
        Assert.Equal("HierarchyLevelLimitExceededException", await SecurityKit.CodeOf(() => Put("/" + string.Join("/", Enumerable.Repeat("a", 16)), "no")));
    }

    [Fact]
    public async Task Types_sizes_and_patterns_are_enforced()
    {
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/notype", Value = "x" })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => Put("/empty", "")));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => Put("/big", new string('x', 4097))));
        Assert.Equal(ParameterTier.Advanced, (await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/big", Value = new string('x', 8192), Type = ParameterType.String, Tier = ParameterTier.Advanced })).Tier);
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/bigger", Value = new string('x', 8193), Type = ParameterType.String, Tier = ParameterTier.Advanced })));
        Assert.Equal(ParameterTier.Advanced, (await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/auto", Value = new string('y', 5000), Type = ParameterType.String, Tier = ParameterTier.IntelligentTiering })).Tier);
        Assert.Equal(ParameterTier.Standard, (await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/auto-small", Value = "y", Type = ParameterType.String, Tier = ParameterTier.IntelligentTiering })).Tier);
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/big", Value = "small", Type = ParameterType.String, Tier = ParameterTier.Standard, Overwrite = true })));

        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/num", Value = "123", Type = ParameterType.String, AllowedPattern = "^\\d+$" });
        Assert.Equal("ParameterPatternMismatchException", await SecurityKit.CodeOf(() => Put("/num", "abc", overwrite: true)));
        Assert.Equal("InvalidAllowedPatternException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/lookahead", Value = "x", Type = ParameterType.String, AllowedPattern = "(?=x)x" })));
        Assert.Equal("InvalidAllowedPatternException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/open", Value = "x", Type = ParameterType.String, AllowedPattern = "(unclosed" })));

        // A pattern that would explode a backtracking engine returns promptly.
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/evil", Value = "aaaa", Type = ParameterType.String, AllowedPattern = "^(a+)+$" });
        var started = DateTime.UtcNow;
        Assert.Equal("ParameterPatternMismatchException", await SecurityKit.CodeOf(() => Put("/evil", new string('a', 40) + "b", overwrite: true)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));

        Assert.Equal("UnsupportedParameterType", await SecurityKit.CodeOf(() => Put("/num", "1", ParameterType.StringList, overwrite: true)));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/dt", Value = "x", Type = ParameterType.String, DataType = "TEXT" })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/ami", Value = "not-an-ami", Type = ParameterType.String, DataType = "aws:ec2:image" })));
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/ami", Value = "ami-0123456789abcdef0", Type = ParameterType.String, DataType = "aws:ec2:image" });
        Assert.Equal("aws:ec2:image", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/ami" })).Parameter.DataType);
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/tagged", Value = "x", Type = ParameterType.String, Overwrite = true, Tags = [new Tag { Key = "a", Value = "b" }] })));
    }

    [Fact]
    public async Task A_secure_string_is_encrypted_and_opened_only_when_asked()
    {
        var secret = "s3cret-" + Guid.NewGuid().ToString("N");
        await Put("/db/password", secret, ParameterType.SecureString);
        var sealedRead = (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/db/password" })).Parameter;
        Assert.NotEqual(secret, sealedRead.Value);
        Assert.Equal(ParameterType.SecureString, sealedRead.Type);
        Assert.Equal(secret, (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/db/password", WithDecryption = true })).Parameter.Value);
        Assert.Equal("alias/aws/ssm", (await _ssm.DescribeParametersAsync(new DescribeParametersRequest())).Parameters[0].KeyId);

        var key = (await _engine.Kms().CreateKeyAsync(new CreateKeyRequest())).KeyMetadata.KeyId;
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/db/keyed", Value = "behind " + secret, Type = ParameterType.SecureString, KeyId = key });
        Assert.Equal("behind " + secret, (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/db/keyed", WithDecryption = true })).Parameter.Value);
        Assert.Equal("InvalidKeyId", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/db/plain", Value = "x", Type = ParameterType.String, KeyId = key })));

        await _engine.Kms().DisableKeyAsync(new DisableKeyRequest { KeyId = key });
        Assert.Equal("InvalidKeyId", await SecurityKit.CodeOf(() => _ssm.GetParameterAsync(new GetParameterRequest { Name = "/db/keyed", WithDecryption = true })));
        Assert.Equal("InvalidKeyId", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/db/new", Value = "x", Type = ParameterType.SecureString, KeyId = key })));
        // Without decryption the stored blob can still be listed.
        Assert.NotEqual("behind " + secret, (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/db/keyed" })).Parameter.Value);
    }

    [Fact]
    public async Task Several_parameters_are_read_at_once()
    {
        await Put("/m/a", "1");
        await Put("/m/b", "2");
        var result = await _ssm.GetParametersAsync(new GetParametersRequest { Names = ["/m/a", "/m/b", "/m/missing", "/m/a:7"] });
        Assert.Equal(["1", "2"], result.Parameters.Select(p => p.Value).Order());
        Assert.Equal(["/m/missing", "/m/a:7"], result.InvalidParameters.Order(StringComparer.Ordinal).Reverse());
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.GetParametersAsync(new GetParametersRequest { Names = [.. Enumerable.Range(0, 11).Select(i => "/m/" + i)] })));
    }

    [Fact]
    public async Task Paths_return_one_level_or_the_whole_tree_and_page_by_ten()
    {
        foreach (var name in new[] { "/p/a", "/p/b", "/p/sub/c", "/p/sub/deep/d", "/q/e" }) await Put(name, name);
        var flat = await _ssm.GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/p" });
        Assert.Equal(["/p/a", "/p/b"], flat.Parameters.Select(p => p.Name));
        var deep = await _ssm.GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/p", Recursive = true });
        Assert.Equal(["/p/a", "/p/b", "/p/sub/c", "/p/sub/deep/d"], deep.Parameters.Select(p => p.Name));
        Assert.Equal(["/p/sub/c"], (await _ssm.GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/p/sub" })).Parameters.Select(p => p.Name));
        Assert.Equal(["/q/e"], (await _ssm.GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/", Recursive = true, ParameterFilters = [new ParameterStringFilter { Key = "Type", Values = ["String"] }] })).Parameters.Where(p => p.Name.StartsWith("/q")).Select(p => p.Name));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.GetParametersByPathAsync(new GetParametersByPathRequest { Path = "p" })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/p", MaxResults = 11 })));

        for (var i = 0; i < 23; i++) await Put($"/many/p{i:00}", "v");
        var names = new List<string>();
        string? token = null;
        var pages = 0;
        do
        {
            var page = await _ssm.GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/many", NextToken = token });
            Assert.True(page.Parameters.Count <= 10);
            names.AddRange(page.Parameters.Select(p => p.Name));
            token = page.NextToken;
            pages++;
        } while (token is not null);
        Assert.Equal(3, pages);
        Assert.Equal(23, names.Distinct().Count());
    }

    [Fact]
    public async Task History_lists_every_version_with_its_labels()
    {
        await Put("/h/x", "one");
        await Put("/h/x", "two", overwrite: true);
        await Put("/h/x", "three", overwrite: true);
        await _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/h/x", ParameterVersion = 2, Labels = ["stable"] });
        var history = (await _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/h/x" })).Parameters;
        Assert.Equal(["one", "two", "three"], history.Select(h => h.Value));
        Assert.Equal([1L, 2L, 3L], history.Select(h => h.Version!.Value));
        Assert.Equal(["stable"], history[1].Labels);
        Assert.Empty(history[0].Labels);
        Assert.All(history, h => Assert.False(string.IsNullOrEmpty(h.LastModifiedUser)));

        var first = await _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/h/x", MaxResults = 2 });
        Assert.Equal(2, first.Parameters.Count);
        var rest = await _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/h/x", NextToken = first.NextToken });
        Assert.Equal(["three"], rest.Parameters.Select(h => h.Value));
        Assert.Equal("ParameterNotFound", await SecurityKit.CodeOf(() => _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/h/none" })));
    }

    [Fact]
    public async Task Labels_move_between_versions_and_are_limited()
    {
        await Put("/l/x", "one");
        await Put("/l/x", "two", overwrite: true);
        await _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/l/x", ParameterVersion = 1, Labels = ["prod", "blue"] });
        Assert.Equal("one", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/l/x:prod" })).Parameter.Value);

        var moved = await _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/l/x", Labels = ["prod"] });
        Assert.Equal(2, moved.ParameterVersion);
        Assert.Equal("two", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/l/x:prod" })).Parameter.Value);
        Assert.Equal("one", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/l/x:blue" })).Parameter.Value);

        var bad = await _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/l/x", ParameterVersion = 1, Labels = ["fine", "1starts", "awsX", "has space"] });
        Assert.Equal(["1starts", "awsX", "has space"], bad.InvalidLabels.Order(StringComparer.Ordinal));
        Assert.Equal("one", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/l/x:fine" })).Parameter.Value);

        for (var i = 0; i < 8; i++) await _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/l/x", ParameterVersion = 1, Labels = ["extra" + i] });
        Assert.Equal("ParameterVersionLabelLimitExceeded", await SecurityKit.CodeOf(() => _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/l/x", ParameterVersion = 1, Labels = ["eleventh"] })));
        Assert.Equal("ParameterVersionNotFound", await SecurityKit.CodeOf(() => _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/l/x", ParameterVersion = 9, Labels = ["x"] })));

        var un = await _ssm.UnlabelParameterVersionAsync(new UnlabelParameterVersionRequest { Name = "/l/x", ParameterVersion = 1, Labels = ["blue", "never"] });
        Assert.Equal(["blue"], un.RemovedLabels);
        Assert.Equal(["never"], un.InvalidLabels);
        Assert.Equal("ParameterVersionNotFound", await SecurityKit.CodeOf(() => _ssm.GetParameterAsync(new GetParameterRequest { Name = "/l/x:blue" })));
    }

    [Fact]
    public async Task The_oldest_unlabelled_version_makes_room_after_one_hundred()
    {
        await Put("/v/x", "v1");
        for (var i = 2; i <= 100; i++) await Put("/v/x", "v" + i, overwrite: true);
        Assert.Equal(100, (await _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/v/x", MaxResults = 50 })).Parameters.Count + 50);
        Assert.Equal(101, (await Put("/v/x", "v101", overwrite: true)).Version);
        var history = (await _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/v/x", MaxResults = 50 })).Parameters;
        Assert.Equal(2, history[0].Version);

        await _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/v/x", ParameterVersion = 2, Labels = ["keep"] });
        Assert.Equal("ParameterMaxVersionLimitExceeded", await SecurityKit.CodeOf(() => Put("/v/x", "v102", overwrite: true)));
    }

    [Fact]
    public async Task Describe_filters_by_name_type_path_tier_and_tag_and_pages()
    {
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/d/app/one", Value = "1", Type = ParameterType.String, Description = "first", Tags = [new Tag { Key = "env", Value = "prod" }] });
        await Put("/d/app/two", "a,b", ParameterType.StringList);
        await Put("/d/other", "x", ParameterType.SecureString);
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/d/adv", Value = "y", Type = ParameterType.String, Tier = ParameterTier.Advanced });

        var all = (await _ssm.DescribeParametersAsync(new DescribeParametersRequest())).Parameters;
        Assert.Equal(["/d/adv", "/d/app/one", "/d/app/two", "/d/other"], all.Select(p => p.Name));
        Assert.Equal("first", all.Single(p => p.Name == "/d/app/one").Description);
        Assert.All(all, p => Assert.NotNull(p.ARN));

        async Task<List<string>> Names(params ParameterStringFilter[] filters) =>
            (await _ssm.DescribeParametersAsync(new DescribeParametersRequest { ParameterFilters = [.. filters] })).Parameters.Select(p => p.Name).ToList();
        Assert.Equal(["/d/app/one", "/d/app/two"], await Names(new ParameterStringFilter { Key = "Path", Option = "Recursive", Values = ["/d/app"] }));
        Assert.Equal(["/d/adv", "/d/other"], await Names(new ParameterStringFilter { Key = "Path", Option = "OneLevel", Values = ["/d"] }));
        Assert.Equal(["/d/app/one", "/d/app/two"], await Names(new ParameterStringFilter { Key = "Name", Option = "BeginsWith", Values = ["/d/app"] }));
        Assert.Equal(["/d/other"], await Names(new ParameterStringFilter { Key = "Name", Option = "Contains", Values = ["ther"] }));
        Assert.Equal(["/d/app/two"], await Names(new ParameterStringFilter { Key = "Type", Option = "Equals", Values = ["StringList"] }));
        Assert.Equal(["/d/adv"], await Names(new ParameterStringFilter { Key = "Tier", Option = "Equals", Values = ["Advanced"] }));
        Assert.Equal(["/d/app/one"], await Names(new ParameterStringFilter { Key = "tag:env", Option = "Equals", Values = ["prod"] }));
        Assert.Equal(["/d/other"], await Names(new ParameterStringFilter { Key = "KeyId", Option = "Equals", Values = ["alias/aws/ssm"] }));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => Names(new ParameterStringFilter { Key = "Nonsense", Values = ["x"] })));

        var names = new List<string>();
        string? token = null;
        do
        {
            var page = await _ssm.DescribeParametersAsync(new DescribeParametersRequest { MaxResults = 3, NextToken = token });
            names.AddRange(page.Parameters.Select(p => p.Name));
            token = page.NextToken;
        } while (token is not null);
        Assert.Equal(4, names.Count);
    }

    [Fact]
    public async Task Delete_removes_all_versions_and_reports_the_names_it_did_not_find()
    {
        await Put("/x/a", "1");
        await Put("/x/b", "2");
        await _ssm.DeleteParameterAsync(new DeleteParameterRequest { Name = "/x/a" });
        Assert.Equal("ParameterNotFound", await SecurityKit.CodeOf(() => _ssm.DeleteParameterAsync(new DeleteParameterRequest { Name = "/x/a" })));
        Assert.Equal("ParameterNotFound", await SecurityKit.CodeOf(() => _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/x/a" })));
        var result = await _ssm.DeleteParametersAsync(new DeleteParametersRequest { Names = ["/x/b", "/x/gone"] });
        Assert.Equal(["/x/b"], result.DeletedParameters);
        Assert.Equal(["/x/gone"], result.InvalidParameters);
        await Put("/x/a", "again");
        Assert.Equal(1, (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/x/a" })).Parameter.Version);
    }

    [Fact]
    public async Task Tags_are_added_listed_and_removed()
    {
        await Put("/t/x", "1");
        await _ssm.AddTagsToResourceAsync(new AddTagsToResourceRequest { ResourceType = ResourceTypeForTagging.Parameter, ResourceId = "/t/x", Tags = [new Tag { Key = "a", Value = "1" }, new Tag { Key = "b", Value = "2" }] });
        var tags = (await _ssm.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceType = ResourceTypeForTagging.Parameter, ResourceId = "/t/x" })).TagList;
        Assert.Equal(["a", "b"], tags.Select(t => t.Key));
        await _ssm.RemoveTagsFromResourceAsync(new RemoveTagsFromResourceRequest { ResourceType = ResourceTypeForTagging.Parameter, ResourceId = "/t/x", TagKeys = ["a"] });
        Assert.Equal(["b"], (await _ssm.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceType = ResourceTypeForTagging.Parameter, ResourceId = "/t/x" })).TagList.Select(t => t.Key));
        Assert.Equal("InvalidResourceId", await SecurityKit.CodeOf(() => _ssm.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceType = ResourceTypeForTagging.Parameter, ResourceId = "/t/missing" })));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _ssm.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceType = ResourceTypeForTagging.Document, ResourceId = "doc" })));
        var many = Enumerable.Range(0, 51).Select(i => new Tag { Key = "k" + i, Value = "v" }).ToList();
        Assert.Equal("TooManyTagsError", await SecurityKit.CodeOf(() => _ssm.AddTagsToResourceAsync(new AddTagsToResourceRequest { ResourceType = ResourceTypeForTagging.Parameter, ResourceId = "/t/x", Tags = many })));
    }

    [Fact]
    public async Task An_expiration_policy_deletes_the_parameter_when_its_time_comes()
    {
        var at = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");
        var policy = "[{\"Type\":\"Expiration\",\"Version\":\"1.0\",\"Attributes\":{\"Timestamp\":\"" + at + "\"}}]";
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/e/std", Value = "x", Type = ParameterType.String, Policies = policy })));
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/e/temp", Value = "x", Type = ParameterType.String, Tier = ParameterTier.Advanced, Policies = policy });
        Assert.Equal("InvalidPolicyTypeException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/e/bad", Value = "x", Type = ParameterType.String, Tier = ParameterTier.Advanced, Policies = """[{"Type":"Other","Attributes":{}}]""" })));
        Assert.Equal("InvalidPolicyAttributeException", await SecurityKit.CodeOf(() => _ssm.PutParameterAsync(new PutParameterRequest { Name = "/e/bad2", Value = "x", Type = ParameterType.String, Tier = ParameterTier.Advanced, Policies = """[{"Type":"Expiration","Attributes":{}}]""" })));
        Assert.Contains("Expiration", (await _ssm.DescribeParametersAsync(new DescribeParametersRequest())).Parameters.Single(p => p.Name == "/e/temp").Policies[0].PolicyType);

        _engine.Advance(TimeSpan.FromDays(1));
        Assert.Equal("x", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/e/temp" })).Parameter.Value);
        _engine.Advance(TimeSpan.FromDays(3));
        Assert.Equal("ParameterNotFound", await SecurityKit.CodeOf(() => _ssm.GetParameterAsync(new GetParameterRequest { Name = "/e/temp" })));
    }

    [Fact]
    public async Task A_reference_to_a_secret_reads_the_secret_through_the_callers_permissions()
    {
        var sm = _engine.Secrets();
        await sm.CreateSecretAsync(new CreateSecretRequest { Name = "ref/db", SecretString = "from the vault" });
        await sm.PutSecretValueAsync(new PutSecretValueRequest { SecretId = "ref/db", SecretString = "newer" });
        var read = (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/aws/reference/secretsmanager/ref/db", WithDecryption = true })).Parameter;
        Assert.Equal("newer", read.Value);
        Assert.Equal(ParameterType.SecureString, read.Type);
        Assert.Equal("from the vault", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/aws/reference/secretsmanager/ref/db:AWSPREVIOUS", WithDecryption = true })).Parameter.Value);
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _ssm.GetParameterAsync(new GetParameterRequest { Name = "/aws/reference/secretsmanager/ref/db" })));
        Assert.Equal("ParameterNotFound", await SecurityKit.CodeOf(() => _ssm.GetParameterAsync(new GetParameterRequest { Name = "/aws/reference/secretsmanager/ref/none", WithDecryption = true })));
        var many = await _ssm.GetParametersAsync(new GetParametersRequest { Names = ["/aws/reference/secretsmanager/ref/db", "/aws/reference/secretsmanager/none"], WithDecryption = true });
        Assert.Single(many.Parameters);
        Assert.Single(many.InvalidParameters);

        // The caller needs the secret permission too, not only the parameter permission.
        var (user, _) = await _engine.UserAsync("refuser", SecurityKit.Allow("ssm:GetParameter"));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Ssm(user).GetParameterAsync(new GetParameterRequest { Name = "/aws/reference/secretsmanager/ref/db", WithDecryption = true })));
        var (both, _) = await _engine.UserAsync("refboth", SecurityKit.Allow("ssm:GetParameter,secretsmanager:GetSecretValue"));
        Assert.Equal("newer", (await _engine.Ssm(both).GetParameterAsync(new GetParameterRequest { Name = "/aws/reference/secretsmanager/ref/db", WithDecryption = true })).Parameter.Value);
    }

    [Fact]
    public async Task Access_follows_identity_policies_paths_and_the_key()
    {
        await Put("/acl/open", "visible");
        await Put("/acl/hidden", "no");
        await Put("/acl/secure", "classified", ParameterType.SecureString);
        var (nobody, _) = await _engine.UserAsync("nobody");
        var ssm = _engine.Ssm(nobody);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => ssm.GetParameterAsync(new GetParameterRequest { Name = "/acl/open" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => ssm.GetParameterAsync(new GetParameterRequest { Name = "/acl/absent" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => ssm.PutParameterAsync(new PutParameterRequest { Name = "/acl/new", Value = "x", Type = ParameterType.String })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => ssm.DescribeParametersAsync(new DescribeParametersRequest())));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => ssm.DeleteParameterAsync(new DeleteParameterRequest { Name = "/acl/open" })));
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/acl/open" })));

        const string policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["ssm:GetParameter","ssm:GetParameters"],"Resource":["arn:aws:ssm:*:*:parameter/acl/open","arn:aws:ssm:*:*:parameter/acl/secure"]}]}""";
        var (reader, _) = await _engine.UserAsync("reader", policy);
        var read = _engine.Ssm(reader);
        Assert.Equal("visible", (await read.GetParameterAsync(new GetParameterRequest { Name = "/acl/open" })).Parameter.Value);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => read.GetParameterAsync(new GetParameterRequest { Name = "/acl/hidden" })));
        // The secure value needs the key as well, and the managed key only opens through the service for callers allowed to use it.
        Assert.Equal("classified", (await read.GetParameterAsync(new GetParameterRequest { Name = "/acl/secure", WithDecryption = true })).Parameter.Value);

        var key = (await _engine.Kms().CreateKeyAsync(new CreateKeyRequest())).KeyMetadata.KeyId;
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/acl/custom", Value = "keyed", Type = ParameterType.SecureString, KeyId = key });
        const string customPolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"ssm:GetParameter","Resource":"*"}]}""";
        var (noKey, _) = await _engine.UserAsync("nokey", customPolicy);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Ssm(noKey).GetParameterAsync(new GetParameterRequest { Name = "/acl/custom", WithDecryption = true })));
        Assert.NotEqual("keyed", (await _engine.Ssm(noKey).GetParameterAsync(new GetParameterRequest { Name = "/acl/custom" })).Parameter.Value);
        var (withKey, _) = await _engine.UserAsync("withkey", SecurityKit.Allow("ssm:GetParameter,kms:Decrypt"));
        Assert.Equal("keyed", (await _engine.Ssm(withKey).GetParameterAsync(new GetParameterRequest { Name = "/acl/custom", WithDecryption = true })).Parameter.Value);

        const string pathPolicy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"ssm:GetParametersByPath","Resource":"arn:aws:ssm:*:*:parameter/acl"}]}""";
        var (walker, _) = await _engine.UserAsync("walker", pathPolicy);
        Assert.NotEmpty((await _engine.Ssm(walker).GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/acl" })).Parameters);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Ssm(walker).GetParametersByPathAsync(new GetParametersByPathRequest { Path = "/other" })));
    }

    [Fact]
    public async Task Tags_can_decide_access_to_a_parameter()
    {
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/tagacl/a", Value = "a", Type = ParameterType.String, Tags = [new Tag { Key = "team", Value = "red" }] });
        await _ssm.PutParameterAsync(new PutParameterRequest { Name = "/tagacl/b", Value = "b", Type = ParameterType.String, Tags = [new Tag { Key = "team", Value = "blue" }] });
        const string policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"ssm:GetParameter","Resource":"*","Condition":{"StringEquals":{"aws:ResourceTag/team":"red"}}}]}""";
        var (red, _) = await _engine.UserAsync("redssm", policy);
        Assert.Equal("a", (await _engine.Ssm(red).GetParameterAsync(new GetParameterRequest { Name = "/tagacl/a" })).Parameter.Value);
        Assert.Equal("AccessDeniedException", await SecurityKit.CodeOf(() => _engine.Ssm(red).GetParameterAsync(new GetParameterRequest { Name = "/tagacl/b" })));
    }

    [Fact]
    public async Task Parameters_survive_a_restart_and_a_secure_value_is_never_stored_in_clear()
    {
        var secret = "needle-" + Guid.NewGuid().ToString("N");
        await Put("/keep/plain", "plain-marker-value");
        await Put("/keep/secure", secret, ParameterType.SecureString);
        await Put("/keep/secure", secret + "-two", ParameterType.SecureString, overwrite: true);
        await _ssm.LabelParameterVersionAsync(new LabelParameterVersionRequest { Name = "/keep/secure", ParameterVersion = 1, Labels = ["old"] });

        await _engine.RestartAsync();
        _ssm = _engine.Ssm();
        Assert.Equal(secret + "-two", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/keep/secure", WithDecryption = true })).Parameter.Value);
        Assert.Equal(secret, (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/keep/secure:old", WithDecryption = true })).Parameter.Value);
        Assert.Equal("plain-marker-value", (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/keep/plain" })).Parameter.Value);

        await _engine.RestartAsync();
        SecurityKit.AssertPresent(_engine.Folder, Encoding.UTF8.GetBytes("plain-marker-value"));
        SecurityKit.AssertAbsent(_engine.Folder, Encoding.UTF8.GetBytes(secret));
    }

    [Fact]
    public async Task Parallel_writers_keep_the_version_numbers_distinct_and_in_order()
    {
        await Put("/busy/x", "start");
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => Put("/busy/x", "value" + i, overwrite: true)));
        var history = (await _ssm.GetParameterHistoryAsync(new GetParameterHistoryRequest { Name = "/busy/x" })).Parameters;
        Assert.Equal(Enumerable.Range(1, 21).Select(i => (long?)i).ToList(), history.Select(h => h.Version).ToList());
        Assert.Equal(21, (await _ssm.GetParameterAsync(new GetParameterRequest { Name = "/busy/x" })).Parameter.Version);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            try { await Put("/busy/race", "x"); return "created"; }
            catch (AmazonSimpleSystemsManagementException e) { return e.ErrorCode; }
        }));
        Assert.Single(results, "created");
        Assert.All(results.Where(r => r != "created"), r => Assert.Equal("ParameterAlreadyExists", r));
    }

    [Fact]
    public async Task Areas_that_are_not_built_say_so()
    {
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _ssm.ListDocumentsAsync(new ListDocumentsRequest())));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _ssm.DescribeInstanceInformationAsync(new DescribeInstanceInformationRequest())));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _ssm.GetServiceSettingAsync(new GetServiceSettingRequest { SettingId = "/ssm/parameter-store/default-parameter-tier" })));
    }
}
