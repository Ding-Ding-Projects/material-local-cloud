using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using Amazon.SimpleNotificationService;
using Amazon.SQS;
using Amazon.SQS.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>A running engine and official SDK clients for the queue and topic tests.</summary>
public abstract class SqsTestBase : IAsyncLifetime
{
    protected EngineFixture Engine = null!;
    protected virtual IamMode Mode => IamMode.Enforce;

    public async Task InitializeAsync() => Engine = await EngineFixture.StartAsync(Mode);
    public async Task DisposeAsync() => await Engine.DisposeAsync();

    protected AmazonSQSClient Sqs(AWSCredentials? credentials = null) => new(credentials ?? Engine.Root, Engine.Configure(new AmazonSQSConfig()));
    protected AmazonSimpleNotificationServiceClient Sns(AWSCredentials? credentials = null) => new(credentials ?? Engine.Root, Engine.Configure(new AmazonSimpleNotificationServiceConfig()));
    protected AmazonIdentityManagementServiceClient Iam() => new(Engine.Root, Engine.Configure(new AmazonIdentityManagementServiceConfig()));

    protected async Task<string> QueueAsync(string name, Dictionary<string, string>? attributes = null, AmazonSQSClient? client = null)
    {
        var request = new CreateQueueRequest { QueueName = name };
        if (attributes is not null) request.Attributes = attributes;
        return (await (client ?? Sqs()).CreateQueueAsync(request)).QueueUrl;
    }

    protected async Task<string> ArnAsync(string url, AmazonSQSClient? client = null) =>
        (await (client ?? Sqs()).GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["QueueArn"] })).Attributes["QueueArn"];

    protected async Task<AWSCredentials> UserAsync(string name, string? policy = null)
    {
        var iam = Iam();
        await iam.CreateUserAsync(new CreateUserRequest { UserName = name });
        if (policy is not null) await iam.PutUserPolicyAsync(new PutUserPolicyRequest { UserName = name, PolicyName = "inline", PolicyDocument = policy });
        var key = (await iam.CreateAccessKeyAsync(new CreateAccessKeyRequest { UserName = name })).AccessKey;
        return new BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey);
    }

    protected static string Allow(string action, string resource = "*") =>
        $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"{{action}}","Resource":"{{resource}}"}]}""";

    protected async Task<List<Message>> DrainAsync(string url, int count, int seconds = 10, AmazonSQSClient? client = null, string[]? attributes = null)
    {
        var sqs = client ?? Sqs();
        var found = new List<Message>();
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (found.Count < count && DateTime.UtcNow < until)
        {
            var r = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = url, MaxNumberOfMessages = 10, WaitTimeSeconds = 1, MessageAttributeNames = ["All"], MessageSystemAttributeNames = [.. attributes ?? []],
            });
            found.AddRange(r.Messages ?? []);
        }
        return found;
    }
}
