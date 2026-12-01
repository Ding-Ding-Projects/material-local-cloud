using System.Text.Json.Nodes;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using LocalCloud.Services.Sns;
using Xunit;
using SnsAttribute = Amazon.SimpleNotificationService.Model.MessageAttributeValue;

namespace LocalCloud.Tests;

public sealed class SnsDeliveryTests : SnsTestBase
{
    [Fact]
    public async Task A_message_fans_out_to_five_queues_once_each()
    {
        var topic = await TopicAsync("fan");
        var queues = new List<string>();
        for (var i = 0; i < 5; i++) queues.Add((await SubscribedQueueAsync(topic, "fan" + i, new() { ["RawMessageDelivery"] = "true" })).Url);
        var ids = new List<string>();
        for (var i = 0; i < 6; i++) ids.Add((await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "m" + i })).MessageId);
        foreach (var url in queues)
        {
            var got = (await DrainAsync(url, 6)).Select(m => m.Body).Order().ToArray();
            Assert.Equal(Enumerable.Range(0, 6).Select(i => "m" + i).ToArray(), got);
        }
        Assert.Equal(6, ids.Distinct().Count());
    }

    [Fact]
    public async Task A_queue_that_refuses_the_message_keeps_it_pending_and_a_restart_loses_nothing()
    {
        var topic = await TopicAsync("durable");
        // The queue has no policy for the topic, so every delivery fails and stays stored.
        var url = await QueueAsync("closed");
        var arn = await ArnAsync(url);
        await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = arn, Attributes = new() { ["RawMessageDelivery"] = "true" } });
        for (var i = 0; i < 3; i++) await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "pending-" + i });
        await Task.Delay(500);
        Assert.Empty(await DrainAsync(url, 1, 1));
        Assert.Equal(3, Pending());
        await Engine.RestartAsync();
        Assert.Equal(3, Pending());
        await Sqs().SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = url, Attributes = new() { ["Policy"] = QueuePolicy("closed", topic) } });
        RetryUntilSettled();
        var got = (await DrainAsync(url, 3)).Select(m => m.Body).Order().ToArray();
        Assert.Equal(["pending-0", "pending-1", "pending-2"], got);
        Assert.Equal(0, Pending());
    }

    [Fact]
    public async Task A_delivery_that_keeps_failing_ends_in_the_dead_letter_queue_with_the_error()
    {
        var topic = await TopicAsync("dead");
        var dlq = await QueueAsync("dlq", new() { ["Policy"] = QueuePolicy("dlq", topic) });
        var dlqArn = await ArnAsync(dlq);
        var target = await QueueAsync("target");
        var targetArn = await ArnAsync(target);
        await Sns().SubscribeAsync(new SubscribeRequest
        {
            TopicArn = topic, Protocol = "sqs", Endpoint = targetArn,
            Attributes = new() { ["RedrivePolicy"] = $$"""{"deadLetterTargetArn":"{{dlqArn}}"}""", ["RawMessageDelivery"] = "true" },
        });
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "doomed" });
        RetryUntilSettled();
        var got = Assert.Single(await DrainAsync(dlq, 1));
        Assert.Equal("doomed", got.Body);
        Assert.Contains("DeliveryFailed", got.MessageAttributes["ERROR_CODE"].StringValue);
        Assert.Equal(0, Pending());
        var row = Service().Deliveries(Account, "us-east-1", topic).Single();
        Assert.Equal("DLQ", row.Status);
    }

    [Fact]
    public async Task Without_a_dead_letter_queue_a_delivery_that_keeps_failing_is_marked_failed()
    {
        var topic = await TopicAsync("failing");
        var target = await QueueAsync("nopolicy");
        await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = await ArnAsync(target) });
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "lost" });
        RetryUntilSettled();
        var row = Service().Deliveries(Account, "us-east-1", topic).Single();
        Assert.Equal("FAILED", row.Status);
        Assert.Equal(SnsService.MaxAttempts, row.Attempts);
        Assert.Contains("not authorized", row.Error);
    }

    [Fact]
    public async Task A_subscription_to_a_missing_function_is_stored_and_its_delivery_fails_clearly()
    {
        var topic = await TopicAsync("fn");
        await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "lambda", Endpoint = $"arn:aws:lambda:us-east-1:{Account}:function:f" });
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "hi", Subject = "s" });
        RetryUntilSettled();
        var row = Service().Deliveries(Account, "us-east-1", topic).Single();
        var records = JsonNode.Parse(row.Payload)!["Records"]!.AsArray();
        Assert.Equal("aws:sns", (string?)records[0]!["EventSource"]);
        Assert.Equal("hi", (string?)records[0]!["Sns"]!["Message"]);
        Assert.Equal("s", (string?)records[0]!["Sns"]!["Subject"]);
        Assert.Contains("not found", row.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_fifo_topic_keeps_the_order_of_each_group_and_drops_duplicates()
    {
        var topic = await TopicAsync("order.fifo", new() { ["FifoTopic"] = "true" });
        var (url, _, _) = await SubscribedQueueAsync(topic, "order.fifo", new() { ["RawMessageDelivery"] = "true" }, fifo: true);
        var sns = Sns();
        string? lastSequence = null;
        for (var i = 0; i < 20; i++)
        {
            var r = await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = $"a{i}", MessageGroupId = "A", MessageDeduplicationId = "a" + i });
            Assert.True(lastSequence is null || string.CompareOrdinal(lastSequence, r.SequenceNumber) < 0 && lastSequence.Length == r.SequenceNumber.Length);
            lastSequence = r.SequenceNumber;
            await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = $"b{i}", MessageGroupId = "B", MessageDeduplicationId = "b" + i });
        }
        var duplicate = await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "a0 again", MessageGroupId = "A", MessageDeduplicationId = "a0" });
        Assert.NotNull(duplicate.SequenceNumber);
        var received = new List<string>();
        var until = DateTime.UtcNow.AddSeconds(15);
        var sqs = Sqs();
        while (received.Count < 40 && DateTime.UtcNow < until)
        {
            var batch = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MaxNumberOfMessages = 10, WaitTimeSeconds = 1 });
            foreach (var m in batch.Messages ?? [])
            {
                received.Add(m.Body);
                await sqs.DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = m.ReceiptHandle });
            }
        }
        Assert.Equal(40, received.Count);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"a{i}"), received.Where(x => x[0] == 'a'));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"b{i}"), received.Where(x => x[0] == 'b'));
        Assert.DoesNotContain("a0 again", received);
    }

    [Fact]
    public async Task A_duplicate_returns_the_original_id_and_sequence_and_the_window_ends_after_five_minutes()
    {
        var topic = await TopicAsync("window.fifo", new() { ["FifoTopic"] = "true" });
        var (url, _, _) = await SubscribedQueueAsync(topic, "window.fifo", new() { ["RawMessageDelivery"] = "true" }, fifo: true);
        var sns = Sns();
        var first = await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageGroupId = "g", MessageDeduplicationId = "d" });
        var second = await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageGroupId = "g", MessageDeduplicationId = "d" });
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Equal(first.SequenceNumber, second.SequenceNumber);
        var one = Assert.Single(await DrainAsync(url, 2, 3));
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = one.ReceiptHandle });
        // The topic's window is five minutes; the queue keeps its own window, so a new message id and sequence prove the topic let it through.
        Engine.Engine.Services.Clock.Set(TimeSpan.FromMinutes(6));
        try
        {
            var third = await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageGroupId = "g", MessageDeduplicationId = "d" });
            Assert.NotEqual(first.MessageId, third.MessageId);
            Assert.NotEqual(first.SequenceNumber, third.SequenceNumber);
        }
        finally { Engine.Engine.Services.Clock.Set(TimeSpan.Zero); }
    }

    [Fact]
    public async Task Fifo_topics_need_a_group_and_a_deduplication_source()
    {
        var topic = await TopicAsync("rules.fifo", new() { ["FifoTopic"] = "true" });
        var sns = Sns();
        Assert.Equal("InvalidParameterValue", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x" })));
        Assert.Equal("InvalidParameterValue", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageGroupId = "g" })));
        await sns.SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = topic, AttributeName = "ContentBasedDeduplication", AttributeValue = "true" });
        var a = await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "same body", MessageGroupId = "g" });
        var b = await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "same body", MessageGroupId = "g" });
        Assert.Equal(a.MessageId, b.MessageId);
    }

    [Fact]
    public async Task A_bucket_event_reaches_a_queue_through_a_topic()
    {
        var topic = await TopicAsync("s3events");
        var (url, _, _) = await SubscribedQueueAsync(topic, "bucketq", new() { ["RawMessageDelivery"] = "true" });
        var s3 = new AmazonS3Client(Engine.Root, Engine.Configure(new AmazonS3Config { ForcePathStyle = true }));
        var bucket = "events-" + Guid.NewGuid().ToString("N")[..8];
        await s3.PutBucketAsync(bucket);
        var policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"s3.amazonaws.com"},"Action":"sns:Publish","Resource":"TOPIC","Condition":{"ArnLike":{"aws:SourceArn":"arn:aws:s3:::BUCKET"}}}]}""".Replace("TOPIC", topic).Replace("BUCKET", bucket);
        await Sns().SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = topic, AttributeName = "Policy", AttributeValue = policy });
        await s3.PutBucketNotificationAsync(new PutBucketNotificationRequest
        {
            BucketName = bucket, TopicConfigurations = [new TopicConfiguration { Id = "c", Topic = topic, Events = [EventType.ObjectCreatedAll] }],
        });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "hello.txt", ContentBody = "hi" });
        var got = Assert.Single(await DrainAsync(url, 1));
        var record = JsonNode.Parse(got.Body)!["Records"]![0]!;
        Assert.Equal("ObjectCreated:Put", (string?)record["eventName"]);
        Assert.Equal("hello.txt", (string?)record["s3"]!["object"]!["key"]);
    }

    [Fact]
    public async Task A_bucket_event_is_dropped_when_the_topic_policy_does_not_allow_the_bucket()
    {
        var topic = await TopicAsync("s3denied");
        var (url, _, _) = await SubscribedQueueAsync(topic, "deniedq", new() { ["RawMessageDelivery"] = "true" });
        var s3 = new AmazonS3Client(Engine.Root, Engine.Configure(new AmazonS3Config { ForcePathStyle = true }));
        var bucket = "denied-" + Guid.NewGuid().ToString("N")[..8];
        await s3.PutBucketAsync(bucket);
        await s3.PutBucketNotificationAsync(new PutBucketNotificationRequest
        {
            BucketName = bucket, TopicConfigurations = [new TopicConfiguration { Id = "c", Topic = topic, Events = [EventType.ObjectCreatedAll] }],
        });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" });
        Assert.Empty(await DrainAsync(url, 1, 2));
    }

    [Fact]
    public async Task Many_publishers_and_subscribers_at_once_lose_and_duplicate_nothing()
    {
        var topic = await TopicAsync("busy");
        var queues = new List<string>();
        for (var i = 0; i < 3; i++) queues.Add((await SubscribedQueueAsync(topic, "busy" + i, new() { ["RawMessageDelivery"] = "true" })).Url);
        await Parallel.ForEachAsync(Enumerable.Range(0, 8), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (worker, _) =>
        {
            var sns = Sns();
            for (var i = 0; i < 15; i++) await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = $"w{worker}-{i}" });
        });
        var expected = Enumerable.Range(0, 8).SelectMany(w => Enumerable.Range(0, 15).Select(i => $"w{w}-{i}")).Order().ToArray();
        foreach (var url in queues)
        {
            var got = (await DrainAsync(url, 120, 20)).Select(m => m.Body).Order().ToArray();
            Assert.Equal(expected, got);
        }
    }

    [Fact]
    public async Task Subscribing_and_unsubscribing_while_publishing_never_breaks_a_delivery()
    {
        var topic = await TopicAsync("churn");
        var (url, _, _) = await SubscribedQueueAsync(topic, "stable", new() { ["RawMessageDelivery"] = "true" });
        var publisher = Task.Run(async () =>
        {
            for (var i = 0; i < 40; i++) await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "p" + i });
        });
        var churn = Task.Run(async () =>
        {
            for (var i = 0; i < 20; i++)
            {
                var sub = (await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = $"arn:aws:sqs:us-east-1:{Account}:temp{i}", ReturnSubscriptionArn = true })).SubscriptionArn;
                await Sns().UnsubscribeAsync(new UnsubscribeRequest { SubscriptionArn = sub });
            }
        });
        await Task.WhenAll(publisher, churn);
        Assert.Equal(40, (await DrainAsync(url, 40, 20)).Select(m => m.Body).Distinct().Count());
    }

    [Fact]
    public async Task Deleting_a_topic_drops_its_subscriptions_and_pending_deliveries()
    {
        var topic = await TopicAsync("dropped");
        var closed = await QueueAsync("dropq");
        await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = await ArnAsync(closed) });
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "m" });
        Assert.Equal(1, Pending());
        await Sns().DeleteTopicAsync(new DeleteTopicRequest { TopicArn = topic });
        Assert.Equal(0, Pending());
        Assert.Equal("NotFound", await CodeOf(() => Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "m" })));
    }

    [Fact]
    public async Task Attributes_of_a_message_are_available_to_the_queue_envelope_after_a_restart()
    {
        var topic = await TopicAsync("restart");
        var closed = await QueueAsync("restartq");
        await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = await ArnAsync(closed) });
        await Sns().PublishAsync(new PublishRequest
        {
            TopicArn = topic, Message = "m", MessageAttributes = new() { ["k"] = new SnsAttribute { DataType = "String", StringValue = "v" } },
        });
        await Engine.RestartAsync();
        await Sqs().SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = closed, Attributes = new() { ["Policy"] = QueuePolicy("restartq", topic) } });
        RetryUntilSettled();
        var got = Assert.Single(await DrainAsync(closed, 1));
        Assert.Equal("v", (string?)Envelope(got)["MessageAttributes"]!["k"]!["Value"]);
    }

    [Fact]
    public async Task Finished_deliveries_are_kept_for_a_day_and_then_removed()
    {
        var topic = await TopicAsync("tidy");
        var (url, _, _) = await SubscribedQueueAsync(topic, "tidyq", new() { ["RawMessageDelivery"] = "true" });
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "m" });
        Assert.Single(await DrainAsync(url, 1));
        Assert.Single(Service().Deliveries(Account, "us-east-1", topic));
        Engine.Advance(TimeSpan.FromHours(23));
        Assert.Single(Service().Deliveries(Account, "us-east-1", topic));
        Engine.Advance(TimeSpan.FromHours(25));
        Assert.Empty(Service().Deliveries(Account, "us-east-1", topic));
    }
}
