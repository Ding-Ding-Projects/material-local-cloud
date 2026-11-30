using System.Text.Json.Nodes;
using Xunit;
using Amazon.SimpleNotificationService;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using LocalCloud.Services.Sns;

namespace LocalCloud.Tests;

/// <summary>Shared helpers for the topic tests.</summary>
public abstract class SnsTestBase : SqsTestBase
{
    protected const string Account = "000000000000";

    protected async Task<string> TopicAsync(string name = "t", Dictionary<string, string>? attributes = null, AmazonSimpleNotificationServiceClient? client = null)
    {
        var request = new CreateTopicRequest { Name = name };
        if (attributes is not null) request.Attributes = attributes;
        return (await (client ?? Sns()).CreateTopicAsync(request)).TopicArn;
    }

    protected static string QueuePolicy(string queueName, string topicArn) => new JsonObject
    {
        ["Version"] = "2012-10-17",
        ["Statement"] = new JsonArray(new JsonObject
        {
            ["Effect"] = "Allow", ["Principal"] = new JsonObject { ["Service"] = "sns.amazonaws.com" }, ["Action"] = "sqs:SendMessage",
            ["Resource"] = $"arn:aws:sqs:us-east-1:{Account}:{queueName}",
            ["Condition"] = new JsonObject { ["ArnEquals"] = new JsonObject { ["aws:SourceArn"] = topicArn } },
        }),
    }.ToJsonString();

    /// <summary>Creates a queue that accepts messages from the topic and subscribes it. Returns the queue URL and the subscription ARN.</summary>
    protected async Task<(string Url, string Arn, string Subscription)> SubscribedQueueAsync(string topicArn, string queueName, Dictionary<string, string>? subscription = null, bool fifo = false)
    {
        var attributes = new Dictionary<string, string> { ["Policy"] = QueuePolicy(queueName, topicArn) };
        if (fifo) attributes["FifoQueue"] = "true";
        var url = await QueueAsync(queueName, attributes);
        var arn = await ArnAsync(url);
        var request = new SubscribeRequest { TopicArn = topicArn, Protocol = "sqs", Endpoint = arn, ReturnSubscriptionArn = true };
        if (subscription is not null) request.Attributes = subscription;
        return (url, arn, (await Sns().SubscribeAsync(request)).SubscriptionArn);
    }

    protected static JsonObject Envelope(Message m) => JsonNode.Parse(m.Body)!.AsObject();

    protected static async Task<string> CodeOf(Func<Task> action) => (await Assert.ThrowsAnyAsync<AmazonSimpleNotificationServiceException>(action)).ErrorCode;

    protected SnsService Service() => Engine.Engine.Gateway.Services.OfType<SnsService>().Single();

    /// <summary>Moves the clock, runs the delivery pass and restores the clock.</summary>
    protected void Advance(TimeSpan by) => Engine.Advance(by);
}
