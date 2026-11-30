using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SqsSmokeTests : SqsTestBase
{
    [Fact]
    public async Task A_message_goes_through_a_queue()
    {
        var url = await QueueAsync("smoke");
        var sent = await Sqs().SendMessageAsync(new SendMessageRequest { QueueUrl = url, MessageBody = "hello" });
        var got = (await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = url })).Messages!.Single();
        Assert.Equal("hello", got.Body);
        Assert.Equal(sent.MessageId, got.MessageId);
        Assert.Equal(sent.MD5OfMessageBody, got.MD5OfBody);
        await Sqs().DeleteMessageAsync(new DeleteMessageRequest { QueueUrl = url, ReceiptHandle = got.ReceiptHandle });
    }
}
