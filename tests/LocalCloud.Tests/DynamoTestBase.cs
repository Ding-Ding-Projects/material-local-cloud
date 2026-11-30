using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Shared setup for the DynamoDB tests: a real engine, the official clients and a few table builders.</summary>
public abstract class DynamoTestBase : IAsyncLifetime
{
    protected EngineFixture Engine = null!;
    public async Task InitializeAsync() => Engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await Engine.DisposeAsync();

    protected AmazonDynamoDBClient Db(AWSCredentials? credentials = null) => new(credentials ?? Engine.Root, Engine.Configure(new AmazonDynamoDBConfig()));
    protected Amazon.DynamoDBStreams.AmazonDynamoDBStreamsClient Streams(AWSCredentials? credentials = null) => new(credentials ?? Engine.Root, Engine.Configure(new Amazon.DynamoDBStreams.AmazonDynamoDBStreamsConfig()));

    protected static AttributeValue S(string value) => new() { S = value };
    protected static AttributeValue N(string value) => new() { N = value };

    protected async Task CreateHashTable(string name = "items", bool stream = false)
    {
        await Db().CreateTableAsync(new CreateTableRequest
        {
            TableName = name,
            AttributeDefinitions = [new AttributeDefinition("pk", ScalarAttributeType.S)],
            KeySchema = [new KeySchemaElement("pk", KeyType.HASH)],
            BillingMode = BillingMode.PAY_PER_REQUEST,
            StreamSpecification = stream ? new StreamSpecification { StreamEnabled = true, StreamViewType = StreamViewType.NEW_AND_OLD_IMAGES } : null,
        });
    }

    protected async Task CreateRangeTable(string name = "events", string rangeKind = "N", bool gsi = false, bool lsi = false)
    {
        var attributes = new List<AttributeDefinition> { new("pk", ScalarAttributeType.S), new("sk", ScalarAttributeType.FindValue(rangeKind)) };
        var request = new CreateTableRequest
        {
            TableName = name,
            KeySchema = [new KeySchemaElement("pk", KeyType.HASH), new KeySchemaElement("sk", KeyType.RANGE)],
            BillingMode = BillingMode.PAY_PER_REQUEST,
        };
        if (gsi)
        {
            attributes.Add(new AttributeDefinition("gk", ScalarAttributeType.S));
            request.GlobalSecondaryIndexes = [new GlobalSecondaryIndex { IndexName = "by-gk", KeySchema = [new KeySchemaElement("gk", KeyType.HASH), new KeySchemaElement("sk", KeyType.RANGE)], Projection = new Projection { ProjectionType = ProjectionType.KEYS_ONLY } }];
        }
        if (lsi)
        {
            attributes.Add(new AttributeDefinition("lk", ScalarAttributeType.S));
            request.LocalSecondaryIndexes = [new LocalSecondaryIndex { IndexName = "by-lk", KeySchema = [new KeySchemaElement("pk", KeyType.HASH), new KeySchemaElement("lk", KeyType.RANGE)], Projection = new Projection { ProjectionType = ProjectionType.ALL } }];
        }
        request.AttributeDefinitions = attributes;
        await Db().CreateTableAsync(request);
    }

    protected async Task<AWSCredentials> UserWith(string name, string policy)
    {
        var iam = new AmazonIdentityManagementServiceClient(Engine.Root, Engine.Configure(new AmazonIdentityManagementServiceConfig()));
        await iam.CreateUserAsync(new CreateUserRequest { UserName = name });
        await iam.PutUserPolicyAsync(new PutUserPolicyRequest { UserName = name, PolicyName = "inline", PolicyDocument = policy });
        var key = (await iam.CreateAccessKeyAsync(new CreateAccessKeyRequest { UserName = name })).AccessKey;
        return new BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey);
    }

    protected static async Task<AmazonDynamoDBException> Fails(Func<Task> action) => await Assert.ThrowsAnyAsync<AmazonDynamoDBException>(action);

    protected static async Task WaitFor(Func<Task<bool>> condition, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (await condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail("The condition did not become true in time.");
    }
}
