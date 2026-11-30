using Amazon.SQS;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SqsFifoTests : SqsTestBase
{
    private Task<string> FifoAsync(string name = "jobs.fifo", Dictionary<string, string>? extra = null)
    {
        var attributes = new Dictionary<string, string> { ["FifoQueue"] = "true" };
        foreach (var (k, v) in extra ?? []) attributes[k] = v;
        return QueueAsync(name, attributes);
    }

    private Task<SendMessageResponse> SendAsync(string url, string body, string group, string? dedup = null) =>
        Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = body, MessageGroupId = group, MessageDeduplicationId = dedup ?? Guid.NewGuid().ToString() });

    private async Task<List<Message>> ReceiveAsync(string url, int max = 10, int visibility = 300, string? attempt = null)
    {
        var r = await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest
        {
            QueueUrl = url, MaxNumberOfMessages = max, VisibilityTimeout = visibility, ReceiveRequestAttemptId = attempt, MessageSystemAttributeNames = ["All"],
        });
        return r.Messages ?? [];
    }

    private void Move(TimeSpan by) => Engine.Engine.Services.Clock.Set(by);

    [Fact]
    public async Task The_same_deduplication_id_is_accepted_once_inside_five_minutes()
    {
        var url = await FifoAsync();
        var first = await SendAsync(url, "a", "g", "same");
        var second = await SendAsync(url, "a", "g", "same");
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Equal(first.SequenceNumber, second.SequenceNumber);
        Assert.Single(await ReceiveAsync(url));
        Move(TimeSpan.FromMinutes(6));
        var later = await SendAsync(url, "a", "g", "same");
        Assert.NotEqual(first.MessageId, later.MessageId);
    }

    [Fact]
    public async Task Content_based_deduplication_uses_the_body()
    {
        var url = await FifoAsync("content.fifo", new() { ["ContentBasedDeduplication"] = "true" });
        var one = await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "same text", MessageGroupId = "g" });
        var two = await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "same text", MessageGroupId = "g" });
        var other = await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "other text", MessageGroupId = "g" });
        Assert.Equal(one.MessageId, two.MessageId);
        Assert.NotEqual(one.MessageId, other.MessageId);
        var got = await ReceiveAsync(url);
        Assert.Equal(2, got.Count);
        Assert.Equal(64, got[0].Attributes["MessageDeduplicationId"].Length);
    }

    [Fact]
    public async Task A_group_is_required_and_a_deduplication_id_is_needed_without_content_deduplication()
    {
        var url = await FifoAsync();
        var group = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x", MessageDeduplicationId = "d" }));
        Assert.Contains("MessageGroupId", group.Message);
        var dedup = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x", MessageGroupId = "g" }));
        Assert.Equal("InvalidParameterValue", dedup.ErrorCode);
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x", MessageGroupId = new string('g', 129), MessageDeduplicationId = "d" }));
    }

    [Fact]
    public async Task A_delay_on_a_single_fifo_message_is_refused()
    {
        var url = await FifoAsync();
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x", MessageGroupId = "g", MessageDeduplicationId = "d", DelaySeconds = 5 }));
        var queueDelay = await FifoAsync("delay.fifo", new() { ["DelaySeconds"] = "30" });
        await SendAsync(queueDelay, "x", "g");
        Assert.Empty(await ReceiveAsync(queueDelay));
    }

    [Fact]
    public async Task A_standard_queue_refuses_fifo_only_parameters()
    {
        var url = await QueueAsync("plain");
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x", MessageDeduplicationId = "d" }));
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, ReceiveRequestAttemptId = "attempt" }));
    }

    [Fact]
    public async Task Sequence_numbers_grow_and_messages_in_a_group_keep_their_order()
    {
        var url = await FifoAsync();
        var sent = new List<SendMessageResponse>();
        for (var i = 0; i < 6; i++) sent.Add(await SendAsync(url, "g1-" + i, "g1"));
        Assert.Equal(sent.Select(s => s.SequenceNumber).Order().ToList(), sent.Select(s => s.SequenceNumber).ToList());
        Assert.All(sent, s => Assert.Equal(18, s.SequenceNumber.Length));
        var got = await ReceiveAsync(url);
        Assert.Equal(Enumerable.Range(0, 6).Select(i => "g1-" + i), got.Select(m => m.Body));
        Assert.All(got, m => Assert.Equal("g1", m.Attributes["MessageGroupId"]));
        Assert.Equal(sent.Select(s => s.SequenceNumber), got.Select(m => m.Attributes["SequenceNumber"]));
    }

    [Fact]
    public async Task A_group_with_a_message_in_flight_gives_out_nothing_more_until_it_is_deleted()
    {
        var url = await FifoAsync();
        await SendAsync(url, "a1", "A");
        await SendAsync(url, "a2", "A");
        await SendAsync(url, "b1", "B");
        var first = await ReceiveAsync(url, 1);
        Assert.Equal("a1", first.Single().Body);
        var second = await ReceiveAsync(url, 10);
        Assert.Equal(["b1"], second.Select(m => m.Body));
        Assert.Empty(await ReceiveAsync(url, 10));
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = first[0].ReceiptHandle });
        Assert.Equal(["a2"], (await ReceiveAsync(url, 10)).Select(m => m.Body));
    }

    [Fact]
    public async Task A_message_whose_visibility_ends_comes_back_before_later_messages_of_its_group()
    {
        var url = await FifoAsync();
        await SendAsync(url, "first", "A");
        await SendAsync(url, "second", "A");
        var one = await ReceiveAsync(url, 1, 30);
        Assert.Equal("first", one.Single().Body);
        Move(TimeSpan.FromSeconds(31));
        var again = await ReceiveAsync(url, 10, 30);
        Assert.Equal(["first", "second"], again.Select(m => m.Body));
        Assert.Empty(await ReceiveAsync(url, 10, 0));
    }

    [Fact]
    public async Task Repeating_a_receive_with_the_same_attempt_id_returns_the_same_messages()
    {
        var url = await FifoAsync();
        await SendAsync(url, "m1", "A");
        await SendAsync(url, "m2", "B");
        var first = await ReceiveAsync(url, 10, 60, "attempt-1");
        var retry = await ReceiveAsync(url, 10, 60, "attempt-1");
        Assert.Equal(first.Select(m => m.MessageId).Order(), retry.Select(m => m.MessageId).Order());
        Assert.Equal(first.Select(m => m.ReceiptHandle).Order(), retry.Select(m => m.ReceiptHandle).Order());
        Assert.All(retry, m => Assert.Equal("1", m.Attributes["ApproximateReceiveCount"]));
        Assert.Empty(await ReceiveAsync(url, 10, 60, "attempt-2"));
    }

    [Fact]
    public async Task Deduplication_per_group_lets_the_same_id_into_two_groups()
    {
        var url = await FifoAsync("scoped.fifo", new() { ["DeduplicationScope"] = "messageGroup", ["FifoThroughputLimit"] = "perMessageGroupId" });
        var a = await SendAsync(url, "x", "A", "dup");
        var b = await SendAsync(url, "x", "B", "dup");
        var a2 = await SendAsync(url, "x", "A", "dup");
        Assert.NotEqual(a.MessageId, b.MessageId);
        Assert.Equal(a.MessageId, a2.MessageId);
        Assert.Equal(2, (await ReceiveAsync(url)).Count);
    }

    [Fact]
    public async Task A_batch_to_a_fifo_queue_keeps_its_order()
    {
        var url = await FifoAsync();
        var sent = await Sqs().SendMessageBatchAsync(new SendMessageBatchRequest
        {
            QueueUrl = url, Entries = Enumerable.Range(0, 5).Select(i => new SendMessageBatchRequestEntry { Id = "e" + i, MessageBody = "b" + i, MessageGroupId = "g", MessageDeduplicationId = "d" + i }).ToList(),
        });
        Assert.Equal(5, sent.Successful.Count);
        Assert.Equal(sent.Successful.Select(s => s.SequenceNumber).Order(), sent.Successful.Select(s => s.SequenceNumber));
        Assert.Equal(Enumerable.Range(0, 5).Select(i => "b" + i), (await ReceiveAsync(url)).Select(m => m.Body));
    }
}
