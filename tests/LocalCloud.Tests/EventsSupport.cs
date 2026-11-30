using System.Text.Json.Nodes;
using Amazon.EventBridge;
using Amazon.EventBridge.Model;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using LocalCloud.Services.Events;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Helpers for the EventBridge tests: clients, queues as targets and a few event shapes.</summary>
internal static class EventsKit
{
    public const string Function = "arn:aws:lambda:us-east-1:000000000000:function:f";

    public static AmazonEventBridgeClient Events(this EngineFixture engine, AWSCredentials? credentials = null) =>
        new(credentials ?? engine.Root, engine.Configure(new AmazonEventBridgeConfig()));

    public static AmazonSQSClient Queues(this EngineFixture engine) => new(engine.Root, engine.Configure(new AmazonSQSConfig()));

    public static EventsService Bridge(this EngineFixture engine) => engine.Engine.Gateway.Services.OfType<EventsService>().Single();

    public static async Task<(string Url, string Arn)> QueueAsync(this EngineFixture engine, string name, bool fifo = false)
    {
        using var sqs = engine.Queues();
        var request = new CreateQueueRequest { QueueName = fifo ? name + ".fifo" : name };
        if (fifo) request.Attributes = new() { ["FifoQueue"] = "true", ["ContentBasedDeduplication"] = "true" };
        var url = (await sqs.CreateQueueAsync(request)).QueueUrl;
        var arn = (await sqs.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["QueueArn"] })).Attributes["QueueArn"];
        return (url, arn);
    }

    public static async Task<List<Message>> ReceiveAllAsync(this EngineFixture engine, string url, int expect = 1, int waitMs = 6000)
    {
        using var sqs = engine.Queues();
        var found = new List<Message>();
        await ObserveSupport.WaitAsync(() =>
        {
            var batch = sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MaxNumberOfMessages = 10, MessageAttributeNames = ["All"], MessageSystemAttributeNames = ["All"] }).GetAwaiter().GetResult();
            foreach (var m in batch.Messages ?? [])
            {
                found.Add(m);
                sqs.DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = m.ReceiptHandle }).GetAwaiter().GetResult();
            }
            return found.Count >= expect;
        }, waitMs);
        return found;
    }

    public static Task PutRuleAsync(this AmazonEventBridgeClient events, string name, string pattern, string? bus = null, bool disabled = false) =>
        events.PutRuleAsync(new PutRuleRequest { Name = name, EventPattern = pattern, EventBusName = bus, State = disabled ? RuleState.DISABLED : RuleState.ENABLED });

    public static Task TargetAsync(this AmazonEventBridgeClient events, string rule, string arn, string id = "t1", string? bus = null, Action<Target>? change = null)
    {
        var target = new Target { Id = id, Arn = arn };
        change?.Invoke(target);
        return events.PutTargetsAsync(new PutTargetsRequest { Rule = rule, EventBusName = bus, Targets = [target] });
    }

    public static Task<PutEventsResponse> SendAsync(this AmazonEventBridgeClient events, string source, string type, string detail, string? bus = null) =>
        events.PutEventsAsync(new PutEventsRequest { Entries = [new PutEventsRequestEntry { Source = source, DetailType = type, Detail = detail, EventBusName = bus }] });

    public static async Task<string> CodeAsync(Func<Task> action) => (await Assert.ThrowsAnyAsync<AmazonServiceException>(action)).ErrorCode;

    public static JsonNode Body(string text) => JsonNode.Parse(text)!;
}
