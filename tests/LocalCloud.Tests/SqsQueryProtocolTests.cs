using System.Net;
using System.Xml.Linq;
using Amazon.SQS.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>The legacy Query form, sent by hand because the current SDK speaks JSON.</summary>
public sealed class SqsQueryProtocolTests : SqsTestBase
{
    protected override IamMode Mode => IamMode.Off;
    private static readonly XNamespace Ns = "http://queue.amazonaws.com/doc/2012-11-05/";
    private readonly HttpClient _http = new();

    private async Task<(HttpStatusCode Status, XDocument Body)> PostAsync(string path, params (string, string)[] form)
    {
        var response = await _http.PostAsync(Engine.Url + path, new FormUrlEncodedContent(form.Select(p => KeyValuePair.Create(p.Item1, p.Item2))));
        return (response.StatusCode, XDocument.Parse(await response.Content.ReadAsStringAsync()));
    }

    private static string Text(XDocument d, string name) => d.Descendants(Ns + name).First().Value;

    [Fact]
    public async Task A_queue_is_created_and_described_in_xml()
    {
        var (status, created) = await PostAsync("/000000000000/legacy", ("Action", "CreateQueue"), ("QueueName", "legacy"),
            ("Attribute.1.Name", "VisibilityTimeout"), ("Attribute.1.Value", "40"), ("Tag.1.Key", "team"), ("Tag.1.Value", "blue"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.EndsWith("/000000000000/legacy", Text(created, "QueueUrl"));
        var (_, described) = await PostAsync("/000000000000/legacy", ("Action", "GetQueueAttributes"), ("AttributeName.1", "VisibilityTimeout"), ("AttributeName.2", "QueueArn"));
        var attributes = described.Descendants(Ns + "Attribute").ToDictionary(a => a.Element(Ns + "Name")!.Value, a => a.Element(Ns + "Value")!.Value);
        Assert.Equal("40", attributes["VisibilityTimeout"]);
        Assert.Equal("arn:aws:sqs:us-east-1:000000000000:legacy", attributes["QueueArn"]);
        var (_, tags) = await PostAsync("/000000000000/legacy", ("Action", "ListQueueTags"));
        Assert.Equal("blue", tags.Descendants(Ns + "Tag").Single().Element(Ns + "Value")!.Value);
        var (_, list) = await PostAsync("/000000000000/legacy", ("Action", "ListQueues"), ("QueueNamePrefix", "leg"));
        Assert.Single(list.Descendants(Ns + "QueueUrl"));
    }

    [Fact]
    public async Task A_message_with_attributes_sent_in_query_form_matches_the_json_checksums()
    {
        var url = await QueueAsync("both");
        var json = await Sqs().SendMessageAsync(new SendMessageRequest
        {
            QueueUrl = url, MessageBody = "same",
            MessageAttributes = new() { ["k"] = new() { DataType = "String", StringValue = "v" }, ["n"] = new() { DataType = "Number", StringValue = "7" } },
        });
        var (_, query) = await PostAsync("/000000000000/both", ("Action", "SendMessage"), ("MessageBody", "same"),
            ("MessageAttribute.1.Name", "k"), ("MessageAttribute.1.Value.DataType", "String"), ("MessageAttribute.1.Value.StringValue", "v"),
            ("MessageAttribute.2.Name", "n"), ("MessageAttribute.2.Value.DataType", "Number"), ("MessageAttribute.2.Value.StringValue", "7"));
        Assert.Equal(json.MD5OfMessageBody, Text(query, "MD5OfMessageBody"));
        Assert.Equal(json.MD5OfMessageAttributes, Text(query, "MD5OfMessageAttributes"));
        Assert.NotEmpty(Text(query, "MessageId"));
    }

    [Fact]
    public async Task Messages_are_received_with_attributes_and_deleted_in_query_form()
    {
        var url = await QueueAsync("recv");
        await PostAsync("/000000000000/recv", ("Action", "SendMessage"), ("MessageBody", "hello"), ("MessageAttribute.1.Name", "k"), ("MessageAttribute.1.Value.DataType", "String"), ("MessageAttribute.1.Value.StringValue", "v"));
        var (_, received) = await PostAsync("/000000000000/recv", ("Action", "ReceiveMessage"), ("MaxNumberOfMessages", "5"), ("AttributeName.1", "All"), ("MessageAttributeName.1", "All"), ("WaitTimeSeconds", "1"));
        var message = received.Descendants(Ns + "Message").Single();
        Assert.Equal("hello", message.Element(Ns + "Body")!.Value);
        Assert.Contains(message.Elements(Ns + "Attribute"), a => a.Element(Ns + "Name")!.Value == "ApproximateReceiveCount" && a.Element(Ns + "Value")!.Value == "1");
        var attribute = message.Element(Ns + "MessageAttribute")!;
        Assert.Equal("k", attribute.Element(Ns + "Name")!.Value);
        Assert.Equal("v", attribute.Element(Ns + "Value")!.Element(Ns + "StringValue")!.Value);
        var (status, _) = await PostAsync("/000000000000/recv", ("Action", "DeleteMessage"), ("ReceiptHandle", message.Element(Ns + "ReceiptHandle")!.Value));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("0", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["ApproximateNumberOfMessagesNotVisible"] })).Attributes["ApproximateNumberOfMessagesNotVisible"]);
    }

    [Fact]
    public async Task Batches_use_the_published_entry_names()
    {
        await QueueAsync("qbatch");
        var (_, sent) = await PostAsync("/000000000000/qbatch", ("Action", "SendMessageBatch"),
            ("SendMessageBatchRequestEntry.1.Id", "a"), ("SendMessageBatchRequestEntry.1.MessageBody", "one"),
            ("SendMessageBatchRequestEntry.2.Id", "b"), ("SendMessageBatchRequestEntry.2.MessageBody", "two"),
            ("SendMessageBatchRequestEntry.3.Id", "c"), ("SendMessageBatchRequestEntry.3.MessageBody", "no\u0001pe"));
        Assert.Equal(["a", "b"], sent.Descendants(Ns + "SendMessageBatchResultEntry").Select(e => e.Element(Ns + "Id")!.Value));
        var failed = sent.Descendants(Ns + "BatchResultErrorEntry").Single();
        Assert.Equal("c", failed.Element(Ns + "Id")!.Value);
        Assert.Equal("true", failed.Element(Ns + "SenderFault")!.Value);
        var (_, received) = await PostAsync("/000000000000/qbatch", ("Action", "ReceiveMessage"), ("MaxNumberOfMessages", "10"));
        var handles = received.Descendants(Ns + "ReceiptHandle").Select(h => h.Value).ToList();
        Assert.Equal(2, handles.Count);
        var (_, deleted) = await PostAsync("/000000000000/qbatch", new[] { ("Action", "DeleteMessageBatch") }.Concat(handles.SelectMany((h, i) => new[] { ($"DeleteMessageBatchRequestEntry.{i + 1}.Id", "d" + i), ($"DeleteMessageBatchRequestEntry.{i + 1}.ReceiptHandle", h) })).ToArray());
        Assert.Equal(2, deleted.Descendants(Ns + "DeleteMessageBatchResultEntry").Count());
        var (_, changed) = await PostAsync("/000000000000/qbatch", ("Action", "ChangeMessageVisibilityBatch"),
            ("ChangeMessageVisibilityBatchRequestEntry.1.Id", "x"), ("ChangeMessageVisibilityBatchRequestEntry.1.ReceiptHandle", "garbage"), ("ChangeMessageVisibilityBatchRequestEntry.1.VisibilityTimeout", "5"));
        Assert.Equal("ReceiptHandleIsInvalid", changed.Descendants(Ns + "BatchResultErrorEntry").Single().Element(Ns + "Code")!.Value);
    }

    [Fact]
    public async Task Errors_use_the_legacy_code_type_and_status()
    {
        await QueueAsync("errors");
        var (status, missing) = await PostAsync("/000000000000/nothing", ("Action", "GetQueueAttributes"));
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("AWS.SimpleQueueService.NonExistentQueue", Text(missing, "Code"));
        Assert.Equal("Sender", Text(missing, "Type"));
        Assert.Equal("ErrorResponse", missing.Root!.Name.LocalName);
        var (_, purge) = await PostAsync("/000000000000/errors", ("Action", "PurgeQueue"));
        Assert.Equal("PurgeQueueResponse", purge.Root!.Name.LocalName);
        var (again, repeated) = await PostAsync("/000000000000/errors", ("Action", "PurgeQueue"));
        Assert.Equal(HttpStatusCode.Forbidden, again);
        Assert.Equal("AWS.SimpleQueueService.PurgeQueueInProgress", Text(repeated, "Code"));
        var (_, invalid) = await PostAsync("/000000000000/errors", ("Action", "ReceiveMessage"), ("MaxNumberOfMessages", "99"));
        Assert.Equal("InvalidParameterValue", Text(invalid, "Code"));
        var (_, unknown) = await PostAsync("/000000000000/errors", ("Action", "CreateQueueNow"));
        Assert.Equal("NotImplemented", Text(unknown, "Code"));
    }

    [Fact]
    public async Task Dead_letter_sources_and_permissions_work_in_query_form()
    {
        var dead = await QueueAsync("qdead");
        var arn = await ArnAsync(dead);
        await PostAsync("/000000000000/qsrc", ("Action", "CreateQueue"), ("QueueName", "qsrc"), ("Attribute.1.Name", "RedrivePolicy"), ("Attribute.1.Value", $$"""{"deadLetterTargetArn":"{{arn}}","maxReceiveCount":3}"""));
        var (_, sources) = await PostAsync("/000000000000/qdead", ("Action", "ListDeadLetterSourceQueues"));
        Assert.EndsWith("/qsrc", Text(sources, "QueueUrl"));
        var (_, added) = await PostAsync("/000000000000/qdead", ("Action", "AddPermission"), ("Label", "l"), ("AWSAccountId.1", "222222222222"), ("ActionName.1", "SendMessage"));
        Assert.Equal("AddPermissionResponse", added.Root!.Name.LocalName);
        var (_, policy) = await PostAsync("/000000000000/qdead", ("Action", "GetQueueAttributes"), ("AttributeName.1", "Policy"));
        Assert.Contains("222222222222", Text(policy, "Value"));
        var (_, removed) = await PostAsync("/000000000000/qdead", ("Action", "RemovePermission"), ("Label", "l"));
        Assert.Equal("RemovePermissionResponse", removed.Root!.Name.LocalName);
    }
}
