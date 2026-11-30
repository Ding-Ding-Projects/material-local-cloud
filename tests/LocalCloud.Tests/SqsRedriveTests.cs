using Amazon.SQS;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SqsRedriveTests : SqsTestBase
{
    private static string Redrive(string arn, int max) => $$"""{"deadLetterTargetArn":"{{arn}}","maxReceiveCount":{{max}}}""";

    private async Task<(string Source, string Dead, string DeadArn, string SourceArn)> PairAsync(int max = 2, string source = "work", string dead = "work-dead")
    {
        var deadUrl = await QueueAsync(dead);
        var deadArn = await ArnAsync(deadUrl);
        var sourceUrl = await QueueAsync(source, new() { ["RedrivePolicy"] = Redrive(deadArn, max) });
        return (sourceUrl, deadUrl, deadArn, await ArnAsync(sourceUrl));
    }

    private async Task<Message?> TakeAsync(string url, int visibility = 0)
    {
        var r = await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, VisibilityTimeout = visibility, MessageSystemAttributeNames = ["All"], MessageAttributeNames = ["All"] });
        return r.Messages?.SingleOrDefault();
    }

    private async Task<string> CountAsync(string url, string name = "ApproximateNumberOfMessages") =>
        (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = [name] })).Attributes[name];

    [Fact]
    public async Task A_message_moves_to_the_dead_letter_queue_after_too_many_receives()
    {
        var (source, dead, _, sourceArn) = await PairAsync(2);
        var sent = await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = source, MessageBody = "poison", MessageAttributes = new() { ["k"] = new() { DataType = "String", StringValue = "v" } } });
        Assert.Equal("poison", (await TakeAsync(source))!.Body);
        Assert.Equal("poison", (await TakeAsync(source))!.Body);
        Assert.Null(await TakeAsync(source));
        Assert.Equal("0", await CountAsync(source));
        var moved = (await TakeAsync(dead, 30))!;
        Assert.Equal(sent.MessageId, moved.MessageId);
        Assert.Equal("poison", moved.Body);
        Assert.Equal(sourceArn, moved.Attributes["DeadLetterQueueSourceArn"]);
        Assert.Equal("v", moved.MessageAttributes["k"].StringValue);
        Assert.Equal("1", moved.Attributes["ApproximateReceiveCount"]);
    }

    [Fact]
    public async Task A_deleted_message_never_reaches_the_dead_letter_queue()
    {
        var (source, dead, _, _) = await PairAsync(2);
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = source, MessageBody = "fine" });
        var got = (await TakeAsync(source))!;
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = source, ReceiptHandle = got.ReceiptHandle });
        Assert.Null(await TakeAsync(source));
        Assert.Equal("0", await CountAsync(dead));
    }

    [Fact]
    public async Task A_waiting_receiver_of_the_dead_letter_queue_is_woken_by_the_move()
    {
        var (source, dead, _, _) = await PairAsync(1);
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = source, MessageBody = "m" });
        await TakeAsync(source);
        var waiting = Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = dead, WaitTimeSeconds = 15 });
        await Task.Delay(300);
        Assert.Null(await TakeAsync(source));
        Assert.Equal("m", (await waiting.WaitAsync(TimeSpan.FromSeconds(5))).Messages!.Single().Body);
    }

    [Fact]
    public async Task Source_queues_of_a_dead_letter_queue_are_listed_with_paging()
    {
        var (_, dead, deadArn, _) = await PairAsync(2, "src-a", "shared-dead");
        await QueueAsync("src-b", new() { ["RedrivePolicy"] = Redrive(deadArn, 3) });
        await QueueAsync("src-c", new() { ["RedrivePolicy"] = Redrive(deadArn, 3) });
        await QueueAsync("unrelated");
        var all = (await Sqs().ListDeadLetterSourceQueuesAsync(new ListDeadLetterSourceQueuesRequest { QueueUrl = dead })).QueueUrls;
        Assert.Equal(3, all.Count);
        var page = await Sqs().ListDeadLetterSourceQueuesAsync(new ListDeadLetterSourceQueuesRequest { QueueUrl = dead, MaxResults = 2 });
        Assert.Equal(2, page.QueueUrls.Count);
        var rest = await Sqs().ListDeadLetterSourceQueuesAsync(new ListDeadLetterSourceQueuesRequest { QueueUrl = dead, MaxResults = 2, NextToken = page.NextToken });
        Assert.Single(rest.QueueUrls);
        Assert.Equal(all.Order(), page.QueueUrls.Concat(rest.QueueUrls).Order());
    }

    [Fact]
    public async Task A_dead_letter_target_must_exist_match_the_type_and_allow_the_source()
    {
        var plain = await QueueAsync("plain-dead");
        var plainArn = await ArnAsync(plain);
        await Assert.ThrowsAsync<InvalidAttributeValueException>(() => QueueAsync("fifo-src.fifo", new() { ["FifoQueue"] = "true", ["RedrivePolicy"] = Redrive(plainArn, 2) }));
        await Assert.ThrowsAsync<InvalidAttributeValueException>(() => QueueAsync("lonely", new() { ["RedrivePolicy"] = Redrive("arn:aws:sqs:us-east-1:000000000000:ghost", 2) }));
        var locked = await QueueAsync("locked-dead", new() { ["RedriveAllowPolicy"] = """{"redrivePermission":"denyAll"}""" });
        var lockedArn = await ArnAsync(locked);
        await Assert.ThrowsAsync<InvalidAttributeValueException>(() => QueueAsync("denied-src", new() { ["RedrivePolicy"] = Redrive(lockedArn, 2) }));
        var listed = await QueueAsync("listed-dead", new() { ["RedriveAllowPolicy"] = """{"redrivePermission":"byQueue","sourceQueueArns":["arn:aws:sqs:us-east-1:000000000000:allowed-src"]}""" });
        var listedArn = await ArnAsync(listed);
        await Assert.ThrowsAsync<InvalidAttributeValueException>(() => QueueAsync("other-src", new() { ["RedrivePolicy"] = Redrive(listedArn, 2) }));
        await QueueAsync("allowed-src", new() { ["RedrivePolicy"] = Redrive(listedArn, 2) });
    }

    [Fact]
    public async Task A_move_task_returns_dead_letters_to_their_source_queue()
    {
        var (source, dead, deadArn, _) = await PairAsync(1);
        for (var i = 0; i < 5; i++)
        {
            await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = source, MessageBody = "m" + i });
            await TakeAsync(source);
        }
        await TakeAsync(source);
        Assert.Equal("5", await CountAsync(dead));
        var handle = (await Sqs().StartMessageMoveTaskAsync(new StartMessageMoveTaskRequest { SourceArn = deadArn })).TaskHandle;
        Assert.False(string.IsNullOrEmpty(handle));
        ListMessageMoveTasksResultEntry? task = null;
        for (var i = 0; i < 50 && task?.Status != "COMPLETED"; i++)
        {
            await Task.Delay(100);
            task = (await Sqs().ListMessageMoveTasksAsync(new ListMessageMoveTasksRequest { SourceArn = deadArn })).Results.Single();
        }
        Assert.Equal("COMPLETED", task!.Status);
        Assert.Equal(5, task.ApproximateNumberOfMessagesMoved);
        Assert.Equal(5, task.ApproximateNumberOfMessagesToMove);
        Assert.Equal(deadArn, task.SourceArn);
        Assert.True(task.StartedTimestamp > 1_700_000_000_000);
        Assert.Equal("0", await CountAsync(dead));
        Assert.Equal("5", await CountAsync(source));
    }

    [Fact]
    public async Task A_move_task_can_target_another_queue()
    {
        var (source, dead, deadArn, _) = await PairAsync(1);
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = source, MessageBody = "parked" });
        await TakeAsync(source);
        await TakeAsync(source);
        var elsewhere = await QueueAsync("elsewhere");
        await Sqs().StartMessageMoveTaskAsync(new StartMessageMoveTaskRequest { SourceArn = deadArn, DestinationArn = await ArnAsync(elsewhere) });
        var got = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = elsewhere, WaitTimeSeconds = 5 })).Messages!.Single();
        Assert.Equal("parked", got.Body);
        Assert.Equal("0", await CountAsync(dead));
    }

    [Fact]
    public async Task A_rate_limited_task_can_be_cancelled_and_keeps_the_rest()
    {
        var (source, dead, deadArn, _) = await PairAsync(1);
        for (var i = 0; i < 30; i++) await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = source, MessageBody = "m" + i });
        for (var i = 0; i < 30; i += 10) await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = source, MaxNumberOfMessages = 10, VisibilityTimeout = 0 });
        await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = source, MaxNumberOfMessages = 10 });
        Assert.Equal("30", await CountAsync(dead));
        var handle = (await Sqs().StartMessageMoveTaskAsync(new StartMessageMoveTaskRequest { SourceArn = deadArn, MaxNumberOfMessagesPerSecond = 1 })).TaskHandle;
        var second = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().StartMessageMoveTaskAsync(new StartMessageMoveTaskRequest { SourceArn = deadArn }));
        Assert.Contains("already a task running", second.Message);
        await Task.Delay(1200);
        var moved = (await Sqs().CancelMessageMoveTaskAsync(new CancelMessageMoveTaskRequest { TaskHandle = handle })).ApproximateNumberOfMessagesMoved;
        Assert.InRange(moved!.Value, 1, 5);
        var task = (await Sqs().ListMessageMoveTasksAsync(new ListMessageMoveTasksRequest { SourceArn = deadArn })).Results.Single();
        Assert.Equal("CANCELLED", task.Status);
        Assert.Equal(1, task.MaxNumberOfMessagesPerSecond);
        await Task.Delay(500);
        Assert.Equal((30 - moved.Value).ToString(), await CountAsync(dead));
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().CancelMessageMoveTaskAsync(new CancelMessageMoveTaskRequest { TaskHandle = handle }));
    }

    [Fact]
    public async Task Move_tasks_need_a_dead_letter_source_and_known_handles()
    {
        var plainArn = await ArnAsync(await QueueAsync("not-dead"));
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().StartMessageMoveTaskAsync(new StartMessageMoveTaskRequest { SourceArn = plainArn }));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Sqs().StartMessageMoveTaskAsync(new StartMessageMoveTaskRequest { SourceArn = "arn:aws:sqs:us-east-1:000000000000:ghost" }));
        await Assert.ThrowsAsync<ResourceNotFoundException>(() => Sqs().CancelMessageMoveTaskAsync(new CancelMessageMoveTaskRequest { TaskHandle = "unknown" }));
        var (_, _, deadArn, _) = await PairAsync();
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().StartMessageMoveTaskAsync(new StartMessageMoveTaskRequest { SourceArn = deadArn, MaxNumberOfMessagesPerSecond = 501 }));
        Assert.True((await Sqs().ListMessageMoveTasksAsync(new ListMessageMoveTasksRequest { SourceArn = deadArn })).Results is null or { Count: 0 });
    }

    [Fact]
    public async Task A_fifo_message_keeps_its_group_in_the_dead_letter_queue()
    {
        var dead = await QueueAsync("dl.fifo", new() { ["FifoQueue"] = "true" });
        var source = await QueueAsync("src.fifo", new() { ["FifoQueue"] = "true", ["RedrivePolicy"] = Redrive(await ArnAsync(dead), 1) });
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = source, MessageBody = "m", MessageGroupId = "g", MessageDeduplicationId = "d" });
        await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = source, VisibilityTimeout = 0 });
        Assert.True((await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = source })).Messages is null or { Count: 0 });
        var got = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = dead, MessageSystemAttributeNames = ["All"] })).Messages!.Single();
        Assert.Equal("g", got.Attributes["MessageGroupId"]);
    }
}
