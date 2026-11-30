using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using LocalCloud.Core;
using LocalCloud.Services.Iam;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SqsQueueTests : SqsTestBase
{
    [Fact]
    public async Task Creating_a_queue_twice_with_the_same_attributes_returns_the_same_address()
    {
        var first = await QueueAsync("orders", new() { ["VisibilityTimeout"] = "45" });
        var second = await QueueAsync("orders", new() { ["VisibilityTimeout"] = "45" });
        Assert.Equal(first, second);
        Assert.EndsWith("/000000000000/orders", first);
        Assert.Equal(first, (await Sqs().GetQueueUrlAsync(new GetQueueUrlRequest { QueueName = "orders" })).QueueUrl);
    }

    [Fact]
    public async Task Creating_a_queue_with_different_attributes_is_refused()
    {
        await QueueAsync("orders", new() { ["VisibilityTimeout"] = "45" });
        await Assert.ThrowsAsync<QueueNameExistsException>(() => QueueAsync("orders", new() { ["VisibilityTimeout"] = "46" }));
    }

    [Theory]
    [InlineData("bad name")]
    [InlineData("has.dot")]
    public async Task A_queue_name_with_unsupported_characters_is_refused(string name)
    {
        var error = await Assert.ThrowsAsync<AmazonSQSException>(() => QueueAsync(name));
        Assert.Equal("InvalidParameterValue", error.ErrorCode);
    }

    [Fact]
    public async Task A_name_that_is_too_long_is_refused() =>
        await Assert.ThrowsAsync<AmazonSQSException>(() => QueueAsync(new string('a', 81)));

    [Fact]
    public async Task An_unknown_queue_is_reported_in_the_published_form()
    {
        var error = await Assert.ThrowsAsync<QueueDoesNotExistException>(() => Sqs().GetQueueUrlAsync(new GetQueueUrlRequest { QueueName = "missing" }));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("AWS.SimpleQueueService.NonExistentQueue", error.ErrorCode);
        var send = await Assert.ThrowsAsync<QueueDoesNotExistException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = Engine.Url + "/000000000000/missing", MessageBody = "x" }));
        Assert.Contains("does not exist", send.Message);
    }

    [Fact]
    public async Task A_malformed_queue_address_is_refused()
    {
        var error = await Assert.ThrowsAsync<InvalidAddressException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = Engine.Url + "/nonsense", MessageBody = "x" }));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, error.StatusCode);
    }

    [Fact]
    public async Task Queues_are_listed_by_prefix_with_paging()
    {
        foreach (var name in new[] { "log-a", "log-b", "log-c", "other" }) await QueueAsync(name);
        var all = (await Sqs().ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = "log-" })).QueueUrls!;
        Assert.Equal(3, all.Count);
        var page = await Sqs().ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = "log-", MaxResults = 2 });
        Assert.Equal(2, page.QueueUrls!.Count);
        Assert.False(string.IsNullOrEmpty(page.NextToken));
        var rest = await Sqs().ListQueuesAsync(new ListQueuesRequest { QueueNamePrefix = "log-", MaxResults = 2, NextToken = page.NextToken });
        Assert.Single(rest.QueueUrls!);
        Assert.True(string.IsNullOrEmpty(rest.NextToken));
        Assert.Equal(all.Order(), page.QueueUrls.Concat(rest.QueueUrls).Order());
    }

    [Fact]
    public async Task An_empty_list_has_no_urls()
    {
        var list = await Sqs().ListQueuesAsync(new ListQueuesRequest());
        Assert.True(list.QueueUrls is null or { Count: 0 });
    }

    [Fact]
    public async Task Attributes_show_defaults_and_configured_values()
    {
        var url = await QueueAsync("attrs", new() { ["DelaySeconds"] = "3", ["MessageRetentionPeriod"] = "120" });
        var a = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["All"] })).Attributes;
        Assert.Equal("3", a["DelaySeconds"]);
        Assert.Equal("120", a["MessageRetentionPeriod"]);
        Assert.Equal("30", a["VisibilityTimeout"]);
        Assert.Equal("1048576", a["MaximumMessageSize"]);
        Assert.Equal("0", a["ReceiveMessageWaitTimeSeconds"]);
        Assert.Equal("arn:aws:sqs:us-east-1:000000000000:attrs", a["QueueArn"]);
        Assert.Equal("0", a["ApproximateNumberOfMessages"]);
        Assert.True(long.Parse(a["CreatedTimestamp"]) > 1_700_000_000);
        Assert.DoesNotContain("FifoQueue", a.Keys);
    }

    [Fact]
    public async Task Only_the_requested_attributes_are_returned()
    {
        var url = await QueueAsync("some");
        var a = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["VisibilityTimeout"] })).Attributes;
        Assert.Single(a);
        var error = await Assert.ThrowsAsync<InvalidAttributeNameException>(() => Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["Nonsense"] }));
        Assert.Contains("Nonsense", error.Message);
    }

    [Theory]
    [InlineData("DelaySeconds", "901")]
    [InlineData("DelaySeconds", "-1")]
    [InlineData("MaximumMessageSize", "1023")]
    [InlineData("MessageRetentionPeriod", "59")]
    [InlineData("ReceiveMessageWaitTimeSeconds", "21")]
    [InlineData("VisibilityTimeout", "43201")]
    [InlineData("Policy", "{not json")]
    [InlineData("RedrivePolicy", "{\"deadLetterTargetArn\":\"arn:aws:sqs:us-east-1:000000000000:nowhere\",\"maxReceiveCount\":3}")]
    [InlineData("RedrivePolicy", "{\"deadLetterTargetArn\":\"arn:aws:sqs:us-east-1:000000000000:q\",\"maxReceiveCount\":0}")]
    [InlineData("RedriveAllowPolicy", "{\"redrivePermission\":\"sometimes\"}")]
    public async Task Invalid_attribute_values_are_refused(string name, string value)
    {
        var url = await QueueAsync("checked");
        await Assert.ThrowsAsync<InvalidAttributeValueException>(() => Sqs().SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = url, Attributes = new() { [name] = value } }));
        await Assert.ThrowsAsync<InvalidAttributeValueException>(() => QueueAsync("checked-too", new() { [name] = value }));
    }

    [Fact]
    public async Task Unknown_and_read_only_attributes_cannot_be_set()
    {
        var url = await QueueAsync("fixed");
        foreach (var name in new[] { "QueueArn", "Nonsense", "FifoQueue", "ContentBasedDeduplication" })
            await Assert.ThrowsAsync<InvalidAttributeNameException>(() => Sqs().SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = url, Attributes = new() { [name] = "true" } }));
    }

    [Fact]
    public async Task Changed_attributes_are_stored()
    {
        var url = await QueueAsync("change");
        await Sqs().SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = url, Attributes = new() { ["VisibilityTimeout"] = "99", ["ReceiveMessageWaitTimeSeconds"] = "5" } });
        var a = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["All"] })).Attributes;
        Assert.Equal("99", a["VisibilityTimeout"]);
        Assert.Equal("5", a["ReceiveMessageWaitTimeSeconds"]);
        Assert.True(long.Parse(a["LastModifiedTimestamp"]) >= long.Parse(a["CreatedTimestamp"]));
    }

    [Fact]
    public async Task Tags_can_be_added_listed_and_removed()
    {
        var url = (await Sqs().CreateQueueAsync(new CreateQueueRequest { QueueName = "tagged", Tags = new() { ["team"] = "blue" } })).QueueUrl;
        await Sqs().TagQueueAsync(new TagQueueRequest { QueueUrl = url, Tags = new() { ["stage"] = "test", ["team"] = "green" } });
        var tags = (await Sqs().ListQueueTagsAsync(new ListQueueTagsRequest { QueueUrl = url })).Tags;
        Assert.Equal(new Dictionary<string, string> { ["team"] = "green", ["stage"] = "test" }, tags);
        await Sqs().UntagQueueAsync(new UntagQueueRequest { QueueUrl = url, TagKeys = ["team", "absent"] });
        Assert.Equal(new Dictionary<string, string> { ["stage"] = "test" }, (await Sqs().ListQueueTagsAsync(new ListQueueTagsRequest { QueueUrl = url })).Tags);
    }

    [Fact]
    public async Task Too_many_tags_are_refused()
    {
        var tags = Enumerable.Range(0, 51).ToDictionary(i => "k" + i, _ => "v");
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().CreateQueueAsync(new CreateQueueRequest { QueueName = "many", Tags = tags }));
    }

    [Fact]
    public async Task A_deleted_queue_cannot_be_recreated_for_a_minute()
    {
        var url = await QueueAsync("short-lived");
        await Sqs().DeleteQueueAsync(new DeleteQueueRequest { QueueUrl = url });
        await Assert.ThrowsAsync<QueueDoesNotExistException>(() => Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url }));
        await Assert.ThrowsAsync<QueueDeletedRecentlyException>(() => QueueAsync("short-lived"));
        Engine.Engine.Services.Clock.Set(TimeSpan.FromSeconds(61));
        Assert.Equal(url, await QueueAsync("short-lived"));
    }

    [Fact]
    public async Task Deleting_a_queue_removes_its_messages()
    {
        var url = await QueueAsync("gone");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x" });
        await Sqs().DeleteQueueAsync(new DeleteQueueRequest { QueueUrl = url });
        Engine.Engine.Services.Clock.Set(TimeSpan.FromSeconds(61));
        await QueueAsync("gone");
        Assert.Equal("0", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessages"] })).Attributes["ApproximateNumberOfMessages"]);
    }

    [Fact]
    public async Task Queues_and_messages_survive_a_restart()
    {
        var url = await QueueAsync("durable", new() { ["VisibilityTimeout"] = "77" });
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "kept" });
        await Sqs().TagQueueAsync(new TagQueueRequest { QueueUrl = url, Tags = new() { ["a"] = "b" } });
        await Engine.RestartAsync();
        var sqs = Sqs();
        var again = Engine.Url + "/000000000000/durable";
        var a = (await sqs.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = again, AttributeNames = ["All"] })).Attributes;
        Assert.Equal("77", a["VisibilityTimeout"]);
        Assert.Equal("1", a["ApproximateNumberOfMessages"]);
        Assert.Equal("kept", (await sqs.ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = again })).Messages!.Single().Body);
        Assert.Equal("b", (await sqs.ListQueueTagsAsync(new ListQueueTagsRequest { QueueUrl = again })).Tags["a"]);
    }

    [Fact]
    public async Task A_message_that_is_in_flight_before_a_restart_stays_in_flight()
    {
        var url = await QueueAsync("inflight");
        await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "m" });
        await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url, VisibilityTimeout = 300 });
        await Engine.RestartAsync();
        var again = await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = Engine.Url + "/000000000000/inflight" });
        Assert.True(again.Messages is null or { Count: 0 });
    }

    [Fact]
    public async Task A_fifo_name_needs_the_fifo_attribute_and_the_other_way_round()
    {
        await Assert.ThrowsAsync<AmazonSQSException>(() => QueueAsync("jobs.fifo"));
        await Assert.ThrowsAsync<AmazonSQSException>(() => QueueAsync("jobs", new() { ["FifoQueue"] = "true" }));
        await Assert.ThrowsAsync<InvalidAttributeNameException>(() => QueueAsync("plain", new() { ["ContentBasedDeduplication"] = "true" }));
        var url = await QueueAsync("jobs.fifo", new() { ["FifoQueue"] = "true", ["ContentBasedDeduplication"] = "true" });
        var a = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["All"] })).Attributes;
        Assert.Equal("true", a["FifoQueue"]);
        Assert.Equal("true", a["ContentBasedDeduplication"]);
        Assert.Equal("queue", a["DeduplicationScope"]);
        Assert.Equal("perQueue", a["FifoThroughputLimit"]);
    }

    [Fact]
    public async Task High_throughput_settings_are_checked_together()
    {
        await Assert.ThrowsAsync<InvalidAttributeValueException>(() => QueueAsync("ht.fifo", new() { ["FifoQueue"] = "true", ["FifoThroughputLimit"] = "perMessageGroupId" }));
        var url = await QueueAsync("ht.fifo", new() { ["FifoQueue"] = "true", ["FifoThroughputLimit"] = "perMessageGroupId", ["DeduplicationScope"] = "messageGroup" });
        var a = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["All"] })).Attributes;
        Assert.Equal("messageGroup", a["DeduplicationScope"]);
    }

    [Fact]
    public async Task Permissions_can_be_added_and_removed_with_a_label()
    {
        var url = await QueueAsync("shared");
        await Sqs().AddPermissionAsync(new AddPermissionRequest { QueueUrl = url, Label = "friends", AWSAccountIds = ["222222222222"], Actions = ["SendMessage", "GetQueueUrl"] });
        var policy = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["Policy"] })).Attributes["Policy"];
        Assert.Contains("arn:aws:iam::222222222222:root", policy);
        Assert.Contains("sqs:SendMessage", policy);
        var duplicate = await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().AddPermissionAsync(new AddPermissionRequest { QueueUrl = url, Label = "friends", AWSAccountIds = ["222222222222"], Actions = ["SendMessage"] }));
        Assert.Equal("InvalidParameterValue", duplicate.ErrorCode);
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().AddPermissionAsync(new AddPermissionRequest { QueueUrl = url, Label = "bad", AWSAccountIds = ["222222222222"], Actions = ["DropTable"] }));
        await Sqs().RemovePermissionAsync(new RemovePermissionRequest { QueueUrl = url, Label = "friends" });
        Assert.DoesNotContain("Policy", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["All"] })).Attributes.Keys);
        await Assert.ThrowsAsync<AmazonSQSException>(() => Sqs().RemovePermissionAsync(new RemovePermissionRequest { QueueUrl = url, Label = "friends" }));
    }

    // ----- Access -----

    [Fact]
    public async Task A_user_needs_an_identity_policy_for_each_action()
    {
        var url = await QueueAsync("guarded");
        var arn = await ArnAsync(url);
        var sender = await UserAsync("sender", Allow("sqs:SendMessage", arn));
        await Sqs(sender).SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "allowed" });
        var denied = await Assert.ThrowsAnyAsync<AmazonSQSException>(() => Sqs(sender).ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url }));
        Assert.Contains("not authorized to perform: sqs:ReceiveMessage", denied.Message);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, denied.StatusCode);
        var other = await UserAsync("nobody");
        await Assert.ThrowsAnyAsync<AmazonSQSException>(() => Sqs(other).SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "no" }));
        await Assert.ThrowsAnyAsync<AmazonSQSException>(() => Sqs(other).ListQueuesAsync(new ListQueuesRequest()));
    }

    [Fact]
    public async Task An_explicit_deny_in_the_queue_policy_beats_an_identity_allow()
    {
        var url = await QueueAsync("denied");
        var arn = await ArnAsync(url);
        var user = await UserAsync("keen", Allow("sqs:*"));
        await Sqs().SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = url, Attributes = new() { ["Policy"] = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Deny","Principal":"*","Action":"sqs:SendMessage","Resource":"{{arn}}"}]}""" } });
        await Assert.ThrowsAnyAsync<AmazonSQSException>(() => Sqs(user).SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x" }));
        await Sqs(user).ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url });
    }

    [Fact]
    public async Task Another_account_is_refused_until_the_queue_policy_allows_it()
    {
        var url = await QueueAsync("cross");
        var (id, secret) = Engine.Engine.Services.Shared<CredentialStore>()!.RootKey("222222222222");
        var guest = new BasicAWSCredentials(id, secret);
        await Assert.ThrowsAnyAsync<AmazonSQSException>(() => Sqs(guest).SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "no" }));
        await Sqs().AddPermissionAsync(new AddPermissionRequest { QueueUrl = url, Label = "guest", AWSAccountIds = ["222222222222"], Actions = ["SendMessage"] });
        await Sqs(guest).SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "yes" });
        await Assert.ThrowsAnyAsync<AmazonSQSException>(() => Sqs(guest).ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url }));
        Assert.Equal("yes", (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url })).Messages!.Single().Body);
    }

    [Fact]
    public async Task An_unsigned_caller_is_allowed_only_by_a_policy_that_names_everyone()
    {
        var url = await QueueAsync("public");
        var arn = await ArnAsync(url);
        using var http = new HttpClient();
        async Task<HttpResponseMessage> Anonymous(string action, string body)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, Engine.Url + "/")
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/x-amz-json-1.0"),
            };
            request.Headers.Add("X-Amz-Target", "AmazonSQS." + action);
            return await http.SendAsync(request);
        }
        var closed = await Anonymous("SendMessage", $$"""{"QueueUrl":"{{url}}","MessageBody":"hi"}""");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, closed.StatusCode);
        Assert.Contains("AccessDenied", await closed.Content.ReadAsStringAsync());
        await Sqs().SetQueueAttributesAsync(new SetQueueAttributesRequest { QueueUrl = url, Attributes = new() { ["Policy"] = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"sqs:SendMessage","Resource":"{{arn}}"}]}""" } });
        var open = await Anonymous("SendMessage", $$"""{"QueueUrl":"{{url}}","MessageBody":"hi"}""");
        Assert.Equal(System.Net.HttpStatusCode.OK, open.StatusCode);
        Assert.Equal("application/x-amz-json-1.0", open.Content.Headers.ContentType!.MediaType);
        var receive = await Anonymous("ReceiveMessage", $$"""{"QueueUrl":"{{url}}"}""");
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, receive.StatusCode);
        Assert.Equal("hi", (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url })).Messages!.Single().Body);
    }

    [Fact]
    public async Task A_json_error_is_logged_with_its_short_code()
    {
        var url = Engine.Url + "/000000000000/none";
        var error = await Assert.ThrowsAsync<QueueDoesNotExistException>(() => Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "x" }));
        Assert.Equal("AWS.SimpleQueueService.NonExistentQueue", error.ErrorCode);
        var log = Engine.Engine.Services.Log.Recent(20).First(r => r.Operation == "SendMessage" && r.ErrorCode == "QueueDoesNotExist");
        Assert.Equal("sqs", log.Service);
    }

    [Fact]
    public void Every_operation_in_the_published_list_is_registered()
    {
        var names = Engine.Engine.Gateway.Services.Single(s => s.Name == "sqs").Operations;
        foreach (var name in new[] { "CreateQueue", "DeleteQueue", "ListQueues", "GetQueueUrl", "GetQueueAttributes", "SetQueueAttributes", "PurgeQueue", "SendMessage", "SendMessageBatch", "ReceiveMessage", "DeleteMessage", "DeleteMessageBatch", "ChangeMessageVisibility", "ChangeMessageVisibilityBatch", "AddPermission", "RemovePermission", "ListDeadLetterSourceQueues", "StartMessageMoveTask", "ListMessageMoveTasks", "CancelMessageMoveTask", "TagQueue", "UntagQueue", "ListQueueTags" })
            Assert.Contains(name, names);
    }
}
