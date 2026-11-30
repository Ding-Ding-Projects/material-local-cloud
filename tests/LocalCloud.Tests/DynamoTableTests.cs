using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class DynamoTableTests : DynamoTestBase
{
    [Fact]
    public async Task Create_describe_list_and_delete_a_table()
    {
        await CreateRangeTable("alpha", "S", gsi: true, lsi: true);
        await CreateHashTable("beta");
        var description = (await Db().DescribeTableAsync("alpha")).Table;
        Assert.Equal(TableStatus.ACTIVE, description.TableStatus);
        Assert.Equal("arn:aws:dynamodb:us-east-1:000000000000:table/alpha", description.TableArn);
        Assert.Equal(2, description.KeySchema.Count);
        Assert.Equal("by-gk", description.GlobalSecondaryIndexes.Single().IndexName);
        Assert.Equal("by-lk", description.LocalSecondaryIndexes.Single().IndexName);
        Assert.Equal(BillingMode.PAY_PER_REQUEST, description.BillingModeSummary.BillingMode);
        Assert.Equal(new[] { "alpha", "beta" }, (await Db().ListTablesAsync()).TableNames);
        var page = await Db().ListTablesAsync(new ListTablesRequest { Limit = 1 });
        Assert.Equal(new[] { "alpha" }, page.TableNames);
        Assert.Equal("alpha", page.LastEvaluatedTableName);
        Assert.Equal(new[] { "beta" }, (await Db().ListTablesAsync(new ListTablesRequest { ExclusiveStartTableName = "alpha" })).TableNames);
        var deleted = await Db().DeleteTableAsync("alpha");
        Assert.Equal(TableStatus.DELETING, deleted.TableDescription.TableStatus);
        Assert.Equal("ResourceNotFoundException", (await Fails(() => Db().DescribeTableAsync("alpha"))).ErrorCode);
    }

    [Fact]
    public async Task Table_creation_is_validated()
    {
        await CreateHashTable();
        Assert.Equal("ResourceInUseException", (await Fails(() => CreateHashTable())).ErrorCode);
        async Task<string> Create(Action<CreateTableRequest> change)
        {
            var request = new CreateTableRequest
            {
                TableName = "valid", AttributeDefinitions = [new("pk", ScalarAttributeType.S)], KeySchema = [new("pk", KeyType.HASH)], BillingMode = BillingMode.PAY_PER_REQUEST,
            };
            change(request);
            var error = await Fails(() => Db().CreateTableAsync(request));
            Assert.Equal("ValidationException", error.ErrorCode);
            return error.Message;
        }
        Assert.Contains("length greater than or equal to 3", await Create(r => r.TableName = "ab"));
        Assert.Contains("regular expression", await Create(r => r.TableName = "bad name"));
        Assert.Contains("not defined in AttributeDefinitions", await Create(r => r.KeySchema = [new("other", KeyType.HASH)]));
        Assert.Contains("does not exactly match", await Create(r => r.AttributeDefinitions = [new("pk", ScalarAttributeType.S), new("extra", ScalarAttributeType.S)]));
        Assert.Contains("No provisioned throughput", await Create(r => r.BillingMode = null));
        Assert.Contains("Neither ReadCapacityUnits nor WriteCapacityUnits", await Create(r => r.ProvisionedThroughput = new ProvisionedThroughput(5, 5)));
        Assert.Contains("range key", await Create(r =>
        {
            r.LocalSecondaryIndexes = [new LocalSecondaryIndex { IndexName = "lsi-x", KeySchema = [new("pk", KeyType.HASH), new("x", KeyType.RANGE)], Projection = new Projection { ProjectionType = ProjectionType.ALL } }];
            r.AttributeDefinitions = [new("pk", ScalarAttributeType.S), new("x", ScalarAttributeType.S)];
        }));
    }

    [Fact]
    public async Task Deletion_protection_blocks_delete_until_it_is_turned_off()
    {
        await Db().CreateTableAsync(new CreateTableRequest
        {
            TableName = "guarded", AttributeDefinitions = [new("pk", ScalarAttributeType.S)], KeySchema = [new("pk", KeyType.HASH)], BillingMode = BillingMode.PAY_PER_REQUEST, DeletionProtectionEnabled = true,
        });
        var error = await Fails(() => Db().DeleteTableAsync("guarded"));
        Assert.Equal("ValidationException", error.ErrorCode);
        Assert.Contains("protected against deletion", error.Message);
        await Db().UpdateTableAsync(new UpdateTableRequest { TableName = "guarded", DeletionProtectionEnabled = false });
        await Db().DeleteTableAsync("guarded");
    }

    [Fact]
    public async Task Update_table_changes_billing_class_and_throughput()
    {
        await Db().CreateTableAsync(new CreateTableRequest
        {
            TableName = "bill", AttributeDefinitions = [new("pk", ScalarAttributeType.S)], KeySchema = [new("pk", KeyType.HASH)], ProvisionedThroughput = new ProvisionedThroughput(5, 6),
        });
        Assert.Equal(6, (await Db().DescribeTableAsync("bill")).Table.ProvisionedThroughput.WriteCapacityUnits);
        await Db().UpdateTableAsync(new UpdateTableRequest { TableName = "bill", ProvisionedThroughput = new ProvisionedThroughput(7, 8), TableClass = TableClass.STANDARD_INFREQUENT_ACCESS });
        var changed = (await Db().DescribeTableAsync("bill")).Table;
        Assert.Equal(7, changed.ProvisionedThroughput.ReadCapacityUnits);
        Assert.Equal(TableClass.STANDARD_INFREQUENT_ACCESS, changed.TableClassSummary.TableClass);
        await Db().UpdateTableAsync(new UpdateTableRequest { TableName = "bill", BillingMode = BillingMode.PAY_PER_REQUEST });
        Assert.Equal(BillingMode.PAY_PER_REQUEST, (await Db().DescribeTableAsync("bill")).Table.BillingModeSummary.BillingMode);
        Assert.Contains("At least one of", (await Fails(() => Db().UpdateTableAsync(new UpdateTableRequest { TableName = "bill" }))).Message);
    }

    [Fact]
    public async Task A_new_global_index_backfills_existing_items_in_the_background()
    {
        await CreateRangeTable("grow", "N");
        for (var i = 0; i < 5; i++) await Db().PutItemAsync("grow", new() { ["pk"] = S("p"), ["sk"] = N(i.ToString()), ["gk"] = S(i % 2 == 0 ? "even" : "odd") });
        await Db().PutItemAsync("grow", new() { ["pk"] = S("p"), ["sk"] = N("99") });
        await Db().UpdateTableAsync(new UpdateTableRequest
        {
            TableName = "grow", AttributeDefinitions = [new("gk", ScalarAttributeType.S)],
            GlobalSecondaryIndexUpdates = [new GlobalSecondaryIndexUpdate { Create = new CreateGlobalSecondaryIndexAction { IndexName = "by-gk", KeySchema = [new("gk", KeyType.HASH)], Projection = new Projection { ProjectionType = ProjectionType.ALL } } }],
        });
        var fresh = (await Db().DescribeTableAsync("grow")).Table.GlobalSecondaryIndexes.Single();
        Assert.Contains(fresh.IndexStatus, new[] { IndexStatus.CREATING, IndexStatus.ACTIVE });
        await WaitFor(async () => (await Db().DescribeTableAsync("grow")).Table.GlobalSecondaryIndexes.Single().IndexStatus == IndexStatus.ACTIVE);
        var even = await Db().QueryAsync(new QueryRequest { TableName = "grow", IndexName = "by-gk", KeyConditionExpression = "gk = :g", ExpressionAttributeValues = new() { [":g"] = S("even") } });
        Assert.Equal(3, even.Count);
        await Db().PutItemAsync("grow", new() { ["pk"] = S("q"), ["sk"] = N("1"), ["gk"] = S("even") });
        Assert.Equal(4, (await Db().QueryAsync(new QueryRequest { TableName = "grow", IndexName = "by-gk", KeyConditionExpression = "gk = :g", ExpressionAttributeValues = new() { [":g"] = S("even") } })).Count);
        await Db().UpdateTableAsync(new UpdateTableRequest { TableName = "grow", GlobalSecondaryIndexUpdates = [new GlobalSecondaryIndexUpdate { Delete = new DeleteGlobalSecondaryIndexAction { IndexName = "by-gk" } }] });
        Assert.Empty((await Db().DescribeTableAsync("grow")).Table.GlobalSecondaryIndexes ?? []);
    }

    [Fact]
    public async Task Tags_can_be_added_listed_and_removed()
    {
        await CreateHashTable();
        var arn = (await Db().DescribeTableAsync("items")).Table.TableArn;
        await Db().TagResourceAsync(new TagResourceRequest { ResourceArn = arn, Tags = [new Tag { Key = "env", Value = "dev" }, new Tag { Key = "team", Value = "a" }] });
        Assert.Equal(new[] { "env", "team" }, (await Db().ListTagsOfResourceAsync(new ListTagsOfResourceRequest { ResourceArn = arn })).Tags.Select(t => t.Key));
        await Db().UntagResourceAsync(new UntagResourceRequest { ResourceArn = arn, TagKeys = ["env"] });
        Assert.Equal("team", (await Db().ListTagsOfResourceAsync(new ListTagsOfResourceRequest { ResourceArn = arn })).Tags.Single().Key);
    }

    [Fact]
    public async Task Time_to_live_can_be_enabled_and_disabled_once_per_state()
    {
        await CreateHashTable();
        Assert.Equal(TimeToLiveStatus.DISABLED, (await Db().DescribeTimeToLiveAsync("items")).TimeToLiveDescription.TimeToLiveStatus);
        await Db().UpdateTimeToLiveAsync(new UpdateTimeToLiveRequest { TableName = "items", TimeToLiveSpecification = new TimeToLiveSpecification { AttributeName = "expires", Enabled = true } });
        var on = (await Db().DescribeTimeToLiveAsync("items")).TimeToLiveDescription;
        Assert.Equal(TimeToLiveStatus.ENABLED, on.TimeToLiveStatus);
        Assert.Equal("expires", on.AttributeName);
        var again = await Fails(() => Db().UpdateTimeToLiveAsync(new UpdateTimeToLiveRequest { TableName = "items", TimeToLiveSpecification = new TimeToLiveSpecification { AttributeName = "expires", Enabled = true } }));
        Assert.Contains("already enabled", again.Message);
        await Db().UpdateTimeToLiveAsync(new UpdateTimeToLiveRequest { TableName = "items", TimeToLiveSpecification = new TimeToLiveSpecification { AttributeName = "expires", Enabled = false } });
    }

    [Fact]
    public async Task Limits_and_endpoints_are_described()
    {
        var limits = await Db().DescribeLimitsAsync(new DescribeLimitsRequest());
        Assert.Equal(40000, limits.TableMaxReadCapacityUnits);
        var endpoints = await Db().DescribeEndpointsAsync(new DescribeEndpointsRequest());
        Assert.StartsWith("127.0.0.1:", endpoints.Endpoints.Single().Address);
    }

    [Fact]
    public async Task Unbuilt_operations_say_so()
    {
        var error = await Fails(() => Db().CreateBackupAsync(new CreateBackupRequest { TableName = "x", BackupName = "bak" }));
        Assert.Equal("NotImplemented", error.ErrorCode);
        Assert.Equal(System.Net.HttpStatusCode.NotImplemented, error.StatusCode);
    }

    [Fact]
    public async Task Error_responses_use_the_service_type_names()
    {
        using var http = new HttpClient();
        var credentials = await Engine.Root.GetCredentialsAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, Engine.Url) { Content = new StringContent("{\"TableName\":\"ghost\"}", System.Text.Encoding.UTF8, "application/x-amz-json-1.0") };
        request.Headers.Add("X-Amz-Target", "DynamoDB_20120810.DescribeTable");
        // An unsigned request is refused before the service runs; the signed SDK path is covered by the other tests.
        var unsigned = await http.SendAsync(request);
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, unsigned.StatusCode);
        Assert.NotNull(credentials);
        var error = await Fails(() => Db().DescribeTableAsync("ghost"));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("ResourceNotFoundException", error.ErrorCode);
    }
}
