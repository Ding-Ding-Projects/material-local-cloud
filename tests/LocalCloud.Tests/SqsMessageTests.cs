using System.Diagnostics;
using System.Text;
using Amazon.SQS;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SqsMessageTests : SqsTestBase
{
    private void Move(TimeSpan by) => Engine.Engine.Services.Clock.Set(by);

    private async Task<Message?> ReceiveOneAsync(string url, int? visibility = null)
    {
        var r = await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, VisibilityTimeout = visibility, MessageSystemAttributeNames = ["All"], MessageAttributeNames = ["All"] });
        return r.Messages?.SingleOrDefault();
    }

    [Fact]
    public async Task Message_attributes_round_trip_with_matching_checksums()
    {
        var url = await QueueAsync("attrs");
        var sent = await Sqs().SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = url, MessageBody = "body",
            MessageAttributes = new()
            {
                ["order.id"] = new() { DataType = "String", StringValue = "A-1" },
                ["order.total"] = new() { DataType = "Number.cents", StringValue = "1999" },
                ["blob"] = new() { DataType = "Binary", BinaryValue = new MemoryStream([1, 2, 3, 250]) },
            },
        });
        Assert.Matches("^[0-9a-f]{32}$", sent.MD5OfMessageAttributes);
        var got = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MessageAttributeNames = ["All"] })).Messages!.Single();
        Assert.Equal(sent.MD5OfMessageAttributes, got.MD5OfMessageAttributes);
        Assert.Equal("A-1", got.MessageAttributes["order.id"].StringValue);
        Assert.Equal("Number.cents", got.MessageAttributes["order.total"].DataType);
        Assert.Equal(new byte[] { 1, 2, 3, 250 }, got.MessageAttributes["blob"].BinaryValue.ToArray());
    }

    [Fact]
    public async Task The_attribute_checksum_follows_the_published_algorithm()
    {
        // Expected value computed by an independent script from the published layout: length-prefixed name, type, a transport byte 1 and the length-prefixed value.
        var url = await QueueAsync("md5");
        var sent = await Sqs().SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = url, MessageBody = "x",
            MessageAttributes = new() { ["test_attribute_name_1"] = new() { DataType = "String", StringValue = "test_attribute_value_1" } },
        });
        Assert.Equal("ba056227cfd9533dba1f72ad9816d233", sent.MD5OfMessageAttributes);
        Assert.Matches("^[0-9a-f]{32}$", sent.MD5OfMessageBody);
    }

    [Fact]
    public async Task Only_the_selected_message_attributes_are_returned()
    {
        var url = await QueueAsync("filter");
        await Sqs().SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = url, MessageBody = "b",
            MessageAttributes = new()
            {
                ["order.id"] = new() { DataType = "String", StringValue = "1" },
                ["order.total"] = new() { DataType = "String", StringValue = "2" },
                ["trace"] = new() { DataType = "String", StringValue = "3" },
            },
        });
        var got = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MessageAttributeNames = ["order.*"], VisibilityTimeout = 0 })).Messages!.Single();
        Assert.Equal(["order.id", "order.total"], got.MessageAttributes.Keys.Order());
        var one = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MessageAttributeNames = ["trace"], VisibilityTimeout = 0 })).Messages!.Single();
        Assert.Equal(["trace"], one.MessageAttributes.Keys);
        var none = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, VisibilityTimeout = 0 })).Messages!.Single();
        Assert.True(none.MessageAttributes is null or { Count: 0 });
    }

    [Theory]
    [InlineData("AWS.reserved")]
    [InlineData("Amazon.reserved")]
    [InlineData(".leading")]
    [InlineData("two..dots")]
    [InlineData("bad name")]
    public async Task Reserved_or_malformed_attribute_names_are_refused(string name)
    {
        var url = await QueueAsync("names");
        var error = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "b", MessageAttributes = new() { [name] = new() { DataType = "String", StringValue = "v" } } }));
        Assert.Equal("InvalidParameterValue", error.ErrorCode);
    }

    [Fact]
    public async Task More_than_ten_attributes_or_a_bad_type_are_refused()
    {
        var url = await QueueAsync("limits");
        var eleven = Enumerable.Range(0, 11).ToDictionary(i => "a" + i, _ => new MessageAttributeValue { DataType = "String", StringValue = "v" });
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "b", MessageAttributes = eleven }));
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "b", MessageAttributes = new() { ["a"] = new() { DataType = "Boolean", StringValue = "true" } } }));
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "b", MessageAttributes = new() { ["a"] = new() { DataType = "Number", StringValue = "many" } } }));
    }

    [Fact]
    public async Task The_trace_header_and_system_attributes_are_kept()
    {
        var url = await QueueAsync("system");
        const string trace = "Root=1-5759e988-bd862e3fe1be46a994272793;Parent=53995c3f42cd8ad8;Sampled=1";
        var sent = await Sqs().SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = url, MessageBody = "b", MessageSystemAttributes = new() { ["AWSTraceHeader"] = new() { DataType = "String", StringValue = trace } },
        });
        Assert.False(string.IsNullOrEmpty(sent.MD5OfMessageSystemAttributes));
        var got = (await ReceiveOneAsync(url))!;
        Assert.Equal(trace, got.Attributes["AWSTraceHeader"]);
        Assert.Equal("1", got.Attributes["ApproximateReceiveCount"]);
        Assert.Equal("000000000000", got.Attributes["SenderId"]);
        Assert.True(long.Parse(got.Attributes["SentTimestamp"]) > 1_700_000_000_000);
        Assert.True(long.Parse(got.Attributes["ApproximateFirstReceiveTimestamp"]) >= long.Parse(got.Attributes["SentTimestamp"]));
    }

    [Fact]
    public async Task A_body_that_is_empty_too_long_or_has_forbidden_characters_is_refused()
    {
        var url = await QueueAsync("bodies");
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "" }));
        await Assert.ThrowsAsync<InvalidMessageContentsException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "bad\u0001char" }));
        var big = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = new string('x', 1048577) }));
        Assert.Equal("InvalidParameterValue", big.ErrorCode);
        Assert.Contains("1048576", big.Message);
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = new string('x', 1048576) });
    }

    [Fact]
    public async Task The_queue_message_size_limit_applies_to_body_and_attributes()
    {
        var url = await QueueAsync("small", new() { ["MaximumMessageSize"] = "1024" });
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = new string('x', 1000) });
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = new string('x', 1000), MessageAttributes = new() { ["a"] = new() { DataType = "String", StringValue = new string('y', 100) } } }));
    }

    [Fact]
    public async Task Multi_byte_text_is_stored_and_checksummed_as_utf8()
    {
        var url = await QueueAsync("unicode");
        var text = "café \U0001F600 中文";
        var sent = await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = text });
        var got = (await ReceiveOneAsync(url))!;
        Assert.Equal(text, got.Body);
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(text))), sent.MD5OfMessageBody);
    }

    // ----- Delay and visibility -----

    [Fact]
    public async Task A_delayed_message_appears_only_after_its_delay()
    {
        var url = await QueueAsync("delayed");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "later", DelaySeconds = 60 });
        var counts = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["All"] })).Attributes;
        Assert.Equal("0", counts["ApproximateNumberOfMessages"]);
        Assert.Equal("1", counts["ApproximateNumberOfMessagesDelayed"]);
        Assert.Null(await ReceiveOneAsync(url));
        Move(TimeSpan.FromSeconds(61));
        Assert.Equal("later", (await ReceiveOneAsync(url))!.Body);
    }

    [Fact]
    public async Task The_queue_delay_applies_when_the_message_has_none_and_a_zero_delay_overrides_it()
    {
        var url = await QueueAsync("queue-delay", new() { ["DelaySeconds"] = "120" });
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "slow" });
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "now", DelaySeconds = 0 });
        Assert.Equal("now", (await ReceiveOneAsync(url))!.Body);
        Assert.Null(await ReceiveOneAsync(url));
    }

    [Fact]
    public async Task A_delay_above_the_limit_is_refused()
    {
        var url = await QueueAsync("too-late");
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x", DelaySeconds = 901 }));
    }

    [Fact]
    public async Task A_received_message_stays_hidden_until_its_visibility_timeout_ends()
    {
        var url = await QueueAsync("hidden");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var first = (await ReceiveOneAsync(url, 30))!;
        Assert.Equal("1", first.Attributes["ApproximateReceiveCount"]);
        Assert.Null(await ReceiveOneAsync(url));
        var counts = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["All"] })).Attributes;
        Assert.Equal("0", counts["ApproximateNumberOfMessages"]);
        Assert.Equal("1", counts["ApproximateNumberOfMessagesNotVisible"]);
        Move(TimeSpan.FromSeconds(31));
        var second = (await ReceiveOneAsync(url))!;
        Assert.Equal(first.MessageId, second.MessageId);
        Assert.Equal("2", second.Attributes["ApproximateReceiveCount"]);
        Assert.Equal(first.Attributes["ApproximateFirstReceiveTimestamp"], second.Attributes["ApproximateFirstReceiveTimestamp"]);
        Assert.NotEqual(first.ReceiptHandle, second.ReceiptHandle);
    }

    [Fact]
    public async Task The_queue_visibility_timeout_is_the_default()
    {
        var url = await QueueAsync("default-visibility", new() { ["VisibilityTimeout"] = "10" });
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        await ReceiveOneAsync(url);
        Move(TimeSpan.FromSeconds(9));
        Assert.Null(await ReceiveOneAsync(url));
        Move(TimeSpan.FromSeconds(11));
        Assert.NotNull(await ReceiveOneAsync(url));
    }

    [Fact]
    public async Task Changing_the_visibility_to_zero_makes_the_message_available_at_once()
    {
        var url = await QueueAsync("release");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var got = (await ReceiveOneAsync(url, 300))!;
        await Sqs().ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle, VisibilityTimeout = 0 });
        Assert.Equal(got.MessageId, (await ReceiveOneAsync(url))!.MessageId);
    }

    [Fact]
    public async Task Extending_the_visibility_counts_from_now()
    {
        var url = await QueueAsync("extend");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var got = (await ReceiveOneAsync(url, 30))!;
        Move(TimeSpan.FromSeconds(20));
        await Sqs().ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle, VisibilityTimeout = 60 });
        Move(TimeSpan.FromSeconds(70));
        Assert.Null(await ReceiveOneAsync(url));
        Move(TimeSpan.FromSeconds(81));
        Assert.NotNull(await ReceiveOneAsync(url));
    }

    [Fact]
    public async Task The_total_visibility_of_one_message_cannot_pass_twelve_hours()
    {
        var url = await QueueAsync("twelve");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var got = (await ReceiveOneAsync(url, 43200))!;
        Move(TimeSpan.FromMinutes(5));
        var error = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle, VisibilityTimeout = 43200 }));
        Assert.Equal("InvalidParameterValue", error.ErrorCode);
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle, VisibilityTimeout = 43201 }));
    }

    [Fact]
    public async Task Extending_a_message_that_is_not_in_flight_or_has_a_bad_handle_is_refused()
    {
        var url = await QueueAsync("inflight-rules");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var got = (await ReceiveOneAsync(url, 5))!;
        Move(TimeSpan.FromSeconds(6));
        await Assert.ThrowsAsync<MessageNotInflightException>(() => Sqs().ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle, VisibilityTimeout = 10 }));
        await Assert.ThrowsAsync<ReceiptHandleIsInvalidException>(() => Sqs().ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = url, ReceiptHandle = "not-a-handle", VisibilityTimeout = 10 }));
    }

    // ----- Deleting -----

    [Fact]
    public async Task A_deleted_message_does_not_return_and_deleting_again_is_harmless()
    {
        var url = await QueueAsync("deleted");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var got = (await ReceiveOneAsync(url, 5))!;
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle });
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle });
        Move(TimeSpan.FromSeconds(10));
        Assert.Null(await ReceiveOneAsync(url));
    }

    [Fact]
    public async Task A_handle_from_another_queue_or_with_the_wrong_shape_is_invalid()
    {
        var one = await QueueAsync("one");
        var two = await QueueAsync("two");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = one, MessageBody = "m" });
        var got = (await ReceiveOneAsync(one))!;
        await Assert.ThrowsAsync<ReceiptHandleIsInvalidException>(() => Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = two, ReceiptHandle = got.ReceiptHandle }));
        await Assert.ThrowsAsync<ReceiptHandleIsInvalidException>(() => Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = one, ReceiptHandle = "###" }));
    }

    [Fact]
    public async Task A_stale_handle_cannot_delete_a_message_that_was_received_again()
    {
        var url = await QueueAsync("stale");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var first = (await ReceiveOneAsync(url, 5))!;
        Move(TimeSpan.FromSeconds(6));
        var second = (await ReceiveOneAsync(url, 30))!;
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = first.ReceiptHandle });
        Assert.Equal("1", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessagesNotVisible"] })).Attributes["ApproximateNumberOfMessagesNotVisible"]);
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = second.ReceiptHandle });
        Assert.Equal("0", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessagesNotVisible"] })).Attributes["ApproximateNumberOfMessagesNotVisible"]);
    }

    // ----- Batches -----

    [Fact]
    public async Task A_batch_sends_receives_and_deletes_ten_messages()
    {
        var url = await QueueAsync("batch");
        var sent = await Sqs().SendMessageBatchAsync(new SendMessageBatchRequest
        {
            QueueUrl = url, Entries = Enumerable.Range(0, 10).Select(i => new SendMessageBatchRequestEntry { Id = "m" + i, MessageBody = "body" + i }).ToList(),
        });
        Assert.Equal(10, sent.Successful.Count);
        Assert.Empty(sent.Failed);
        Assert.All(sent.Successful, s => Assert.Matches("^[0-9a-f]{32}$", s.MD5OfMessageBody));
        var received = await DrainAsync(url, 10);
        Assert.Equal(10, received.Select(m => m.Body).Distinct().Count());
        var deleted = await Sqs().DeleteMessageBatchAsync(new DeleteMessageBatchRequest { QueueUrl = url, Entries = received.Select((m, i) => new DeleteMessageBatchRequestEntry { Id = "d" + i, ReceiptHandle = m.ReceiptHandle }).ToList() });
        Assert.Equal(10, deleted.Successful.Count);
        Assert.Equal("0", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessagesNotVisible"] })).Attributes["ApproximateNumberOfMessagesNotVisible"]);
    }

    [Fact]
    public async Task One_bad_entry_fails_alone_in_a_batch()
    {
        var url = await QueueAsync("partial");
        var sent = await Sqs().SendMessageBatchAsync(new SendMessageBatchRequest
        {
            QueueUrl = url,
            Entries =
            [
                new() { Id = "good", MessageBody = "fine" },
                new() { Id = "bad", MessageBody = "no\u0001pe" },
                new() { Id = "late", MessageBody = "x", DelaySeconds = 5000 },
            ],
        });
        Assert.Equal(["good"], sent.Successful.Select(s => s.Id));
        Assert.Equal(["bad", "late"], sent.Failed.Select(f => f.Id).Order());
        Assert.All(sent.Failed, f => Assert.True(f.SenderFault));
        Assert.Equal("InvalidMessageContents", sent.Failed.Single(f => f.Id == "bad").Code);
    }

    [Fact]
    public async Task Batch_rules_on_size_count_and_identifiers_are_enforced()
    {
        var url = await QueueAsync("rules");
        await Assert.ThrowsAsync<EmptyBatchRequestException>(() => Sqs().SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = url, Entries = [] }));
        await Assert.ThrowsAsync<TooManyEntriesInBatchRequestException>(() => Sqs().SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = url, Entries = Enumerable.Range(0, 11).Select(i => new SendMessageBatchRequestEntry { Id = "e" + i, MessageBody = "b" }).ToList() }));
        await Assert.ThrowsAsync<BatchEntryIdsNotDistinctException>(() => Sqs().SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = url, Entries = [new() { Id = "same", MessageBody = "a" }, new() { Id = "same", MessageBody = "b" }] }));
        await Assert.ThrowsAsync<InvalidBatchEntryIdException>(() => Sqs().SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = url, Entries = [new() { Id = "has space", MessageBody = "a" }] }));
        await Assert.ThrowsAsync<BatchRequestTooLongException>(() => Sqs().SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = url, Entries = [new() { Id = "a", MessageBody = new string('x', 600_000) }, new() { Id = "b", MessageBody = new string('y', 600_000) }] }));
        Assert.Equal("0", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessages"] })).Attributes["ApproximateNumberOfMessages"]);
    }

    [Fact]
    public async Task A_visibility_batch_reports_each_entry()
    {
        var url = await QueueAsync("visibility-batch");
        await Sqs().SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = url, Entries = [new() { Id = "a", MessageBody = "1" }, new() { Id = "b", MessageBody = "2" }] });
        var got = await DrainAsync(url, 2);
        var result = await Sqs().ChangeMessageVisibilityBatchAsync(new ChangeMessageVisibilityBatchRequest
        {
            QueueUrl = url,
            Entries = [new() { Id = "ok", ReceiptHandle = got[0].ReceiptHandle, VisibilityTimeout = 0 }, new() { Id = "broken", ReceiptHandle = "garbage", VisibilityTimeout = 0 }],
        });
        Assert.Equal(["ok"], result.Successful.Select(s => s.Id));
        Assert.Equal(["broken"], result.Failed.Select(f => f.Id));
        Assert.Equal("ReceiptHandleIsInvalid", result.Failed[0].Code);
        Assert.Equal(got[0].MessageId, (await ReceiveOneAsync(url))!.MessageId);
    }

    // ----- Receiving -----

    [Theory]
    [InlineData(0, 0, null)]
    [InlineData(11, 0, null)]
    [InlineData(1, 21, null)]
    [InlineData(1, 0, 43201)]
    public async Task Receive_parameters_outside_their_range_are_refused(int max, int wait, int? visibility)
    {
        var url = await QueueAsync("params");
        var error = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MaxNumberOfMessages = max, WaitTimeSeconds = wait, VisibilityTimeout = visibility }));
        Assert.Equal("InvalidParameterValue", error.ErrorCode);
    }

    [Fact]
    public async Task Up_to_ten_messages_come_in_one_receive()
    {
        var url = await QueueAsync("ten");
        for (var i = 0; i < 12; i++) await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "n" + i });
        var got = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, MaxNumberOfMessages = 10 })).Messages!;
        Assert.Equal(10, got.Count);
        Assert.Equal(10, got.Select(m => m.MessageId).Distinct().Count());
    }

    [Fact]
    public async Task Long_polling_returns_as_soon_as_a_message_arrives()
    {
        var url = await QueueAsync("long");
        var clock = Stopwatch.StartNew();
        var waiting = Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 20 });
        await Task.Delay(500);
        Assert.False(waiting.IsCompleted);
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "woken" });
        var got = await waiting;
        Assert.Equal("woken", got.Messages!.Single().Body);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), clock.Elapsed.ToString());
    }

    [Fact]
    public async Task Long_polling_on_an_empty_queue_waits_the_whole_time_and_returns_nothing()
    {
        var url = await QueueAsync("long-empty");
        var clock = Stopwatch.StartNew();
        var got = await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 2 });
        Assert.True(got.Messages is null or { Count: 0 });
        Assert.InRange(clock.Elapsed.TotalSeconds, 1.8, 4.5);
    }

    [Fact]
    public async Task The_queue_wait_time_is_used_when_the_request_has_none()
    {
        var url = await QueueAsync("long-default", new() { ["ReceiveMessageWaitTimeSeconds"] = "2" });
        var clock = Stopwatch.StartNew();
        await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url });
        Assert.True(clock.Elapsed.TotalSeconds >= 1.8);
        clock.Restart();
        await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 0 });
        Assert.True(clock.Elapsed.TotalSeconds < 1.5);
    }

    [Fact]
    public async Task Long_polling_wakes_for_a_message_whose_delay_ends_while_waiting()
    {
        var url = await QueueAsync("long-delay");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "soon", DelaySeconds = 1 });
        var clock = Stopwatch.StartNew();
        var got = await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 10 });
        Assert.Equal("soon", got.Messages!.Single().Body);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0.7, 4);
    }

    [Fact]
    public async Task Long_polling_wakes_when_a_message_is_released()
    {
        var url = await QueueAsync("long-release");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        var held = (await ReceiveOneAsync(url, 600))!;
        var waiting = Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, WaitTimeSeconds = 15 });
        await Task.Delay(300);
        await Sqs().ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = url, ReceiptHandle = held.ReceiptHandle, VisibilityTimeout = 0 });
        Assert.Equal(held.MessageId, (await waiting.WaitAsync(TimeSpan.FromSeconds(5))).Messages!.Single().MessageId);
    }

    // ----- Retention and purge -----

    [Fact]
    public async Task A_message_older_than_the_retention_period_disappears()
    {
        var url = await QueueAsync("short", new() { ["MessageRetentionPeriod"] = "60" });
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "old" });
        Assert.Equal("1", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessages"] })).Attributes["ApproximateNumberOfMessages"]);
        Move(TimeSpan.FromSeconds(120));
        Assert.Null(await ReceiveOneAsync(url));
        Assert.Equal("0", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessages"] })).Attributes["ApproximateNumberOfMessages"]);
    }

    [Fact]
    public async Task Purging_removes_every_message_and_can_be_repeated_only_after_a_minute()
    {
        var url = await QueueAsync("purged");
        for (var i = 0; i < 5; i++) await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" + i });
        await Sqs().PurgeQueueAsync(new PurgeQueueRequest { QueueUrl = url });
        Assert.Null(await ReceiveOneAsync(url));
        await Assert.ThrowsAsync<PurgeQueueInProgressException>(() => Sqs().PurgeQueueAsync(new PurgeQueueRequest { QueueUrl = url }));
        Move(TimeSpan.FromSeconds(61));
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "after" });
        await Sqs().PurgeQueueAsync(new PurgeQueueRequest { QueueUrl = url });
        Assert.Null(await ReceiveOneAsync(url));
    }
}
