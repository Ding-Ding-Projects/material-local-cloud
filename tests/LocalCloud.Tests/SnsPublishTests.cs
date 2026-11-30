using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using LocalCloud.Services.Sns;
using Xunit;
using SnsAttribute = Amazon.SimpleNotificationService.Model.MessageAttributeValue;

namespace LocalCloud.Tests;

public sealed class SnsPublishTests : SnsTestBase
{
    [Fact]
    public async Task A_published_message_reaches_a_queue_in_the_exact_envelope_shape()
    {
        var topic = await TopicAsync("news");
        var (url, _, sub) = await SubscribedQueueAsync(topic, "q");
        var sent = await Sns().PublishAsync(new PublishRequest
        {
            TopicArn = topic, Message = "hello", Subject = "greeting",
            MessageAttributes = new() { ["color"] = new SnsAttribute { DataType = "String", StringValue = "red" }, ["n"] = new SnsAttribute { DataType = "Number", StringValue = "5" } },
        });
        var got = Assert.Single(await DrainAsync(url, 1));
        var e = Envelope(got);
        Assert.Equal(["Type", "MessageId", "TopicArn", "Subject", "Message", "Timestamp", "SignatureVersion", "Signature", "SigningCertURL", "UnsubscribeURL", "MessageAttributes"], e.Select(p => p.Key).ToArray());
        Assert.Equal("Notification", (string?)e["Type"]);
        Assert.Equal(sent.MessageId, (string?)e["MessageId"]);
        Assert.Equal(topic, (string?)e["TopicArn"]);
        Assert.Equal("greeting", (string?)e["Subject"]);
        Assert.Equal("hello", (string?)e["Message"]);
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", (string)e["Timestamp"]!);
        Assert.Equal("red", (string?)e["MessageAttributes"]!["color"]!["Value"]);
        Assert.Equal("Number", (string?)e["MessageAttributes"]!["n"]!["Type"]);
        Assert.Contains(sub, (string)e["UnsubscribeURL"]!);
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    public async Task The_signature_verifies_with_the_local_public_key(string version)
    {
        var topic = await TopicAsync("signed", new() { ["SignatureVersion"] = version });
        var (url, _, _) = await SubscribedQueueAsync(topic, "q");
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "sign me", Subject = "s" });
        var e = Envelope(Assert.Single(await DrainAsync(url, 1)));
        Assert.Equal(version, (string?)e["SignatureVersion"]);
        var data = Encoding.UTF8.GetBytes(SnsService.StringToSign("sign me", (string)e["MessageId"]!, "s", (string)e["Timestamp"]!, topic));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(Service().SigningPublicKeyPem());
        var hash = version == "2" ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1;
        Assert.True(rsa.VerifyData(data, Convert.FromBase64String((string)e["Signature"]!), hash, RSASignaturePadding.Pkcs1));
        Assert.False(rsa.VerifyData(Encoding.UTF8.GetBytes("tampered"), Convert.FromBase64String((string)e["Signature"]!), hash, RSASignaturePadding.Pkcs1));
    }

    [Fact]
    public async Task The_signing_key_survives_a_restart()
    {
        var before = Service().SigningPublicKeyPem();
        await Engine.RestartAsync();
        Assert.Equal(before, Service().SigningPublicKeyPem());
    }

    [Fact]
    public async Task Raw_delivery_sends_the_message_text_and_its_attributes()
    {
        var topic = await TopicAsync("raw");
        var (url, _, _) = await SubscribedQueueAsync(topic, "q", new() { ["RawMessageDelivery"] = "true" });
        await Sns().PublishAsync(new PublishRequest
        {
            TopicArn = topic, Message = "plain text",
            MessageAttributes = new() { ["k"] = new SnsAttribute { DataType = "String", StringValue = "v" } },
        });
        var got = Assert.Single(await DrainAsync(url, 1));
        Assert.Equal("plain text", got.Body);
        Assert.Equal("v", got.MessageAttributes["k"].StringValue);
    }

    [Fact]
    public async Task A_json_message_structure_picks_the_protocol_entry_and_falls_back_to_default()
    {
        var topic = await TopicAsync("structured");
        var (queue, _, _) = await SubscribedQueueAsync(topic, "q", new() { ["RawMessageDelivery"] = "true" });
        var (other, _, _) = await SubscribedQueueAsync(topic, "q2", new() { ["RawMessageDelivery"] = "true" });
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, MessageStructure = "json", Message = """{"default":"d","sqs":"for queues"}""" });
        Assert.Equal("for queues", Assert.Single(await DrainAsync(queue, 1)).Body);
        Assert.Equal("for queues", Assert.Single(await DrainAsync(other, 1)).Body);
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, MessageStructure = "json", Message = """{"default":"only default"}""" });
        Assert.Equal("only default", Assert.Single(await DrainAsync(queue, 1)).Body);
        Assert.Equal("InvalidParameter", await CodeOf(() => Sns().PublishAsync(new PublishRequest { TopicArn = topic, MessageStructure = "json", Message = """{"sqs":"no default"}""" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => Sns().PublishAsync(new PublishRequest { TopicArn = topic, MessageStructure = "json", Message = "not json" })));
    }

    [Fact]
    public async Task Bad_publish_requests_are_refused()
    {
        var topic = await TopicAsync("t");
        var sns = Sns();
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "" })));
        Assert.Equal("NotFound", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = $"arn:aws:sns:us-east-1:{Account}:none", Message = "x" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", Subject = new string('s', 101) })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", Subject = "line\nbreak" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageGroupId = "g" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { PhoneNumber = "+15555550100", Message = "x" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageAttributes = new() { ["bad name"] = new SnsAttribute { DataType = "String", StringValue = "v" } } })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageAttributes = new() { ["n"] = new SnsAttribute { DataType = "Number", StringValue = "abc" } } })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageAttributes = new() { ["n"] = new SnsAttribute { DataType = "Wrong", StringValue = "1" } } })));
        var many = Enumerable.Range(0, 11).ToDictionary(i => "a" + i, _ => new SnsAttribute { DataType = "String", StringValue = "v" });
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x", MessageAttributes = many })));
    }

    [Fact]
    public async Task The_size_limit_counts_the_message_and_its_attributes()
    {
        var topic = await TopicAsync("big");
        var sns = Sns();
        await sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = new string('a', 262144) });
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest { TopicArn = topic, Message = new string('a', 262145) })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.PublishAsync(new PublishRequest
        {
            TopicArn = topic, Message = new string('a', 262140), MessageAttributes = new() { ["k"] = new SnsAttribute { DataType = "String", StringValue = "value" } },
        })));
    }

    [Fact]
    public async Task A_batch_reports_each_entry_and_checks_the_batch_rules()
    {
        var topic = await TopicAsync("batch");
        var (url, _, _) = await SubscribedQueueAsync(topic, "q", new() { ["RawMessageDelivery"] = "true" });
        var sns = Sns();
        var result = await sns.PublishBatchAsync(new PublishBatchRequest
        {
            TopicArn = topic,
            PublishBatchRequestEntries =
            [
                new PublishBatchRequestEntry { Id = "a", Message = "one" },
                new PublishBatchRequestEntry { Id = "b", Message = "" },
                new PublishBatchRequestEntry { Id = "c", Message = "three", MessageAttributes = new() { ["k"] = new SnsAttribute { DataType = "String", StringValue = "v" } } },
            ],
        });
        Assert.Equal(["a", "c"], result.Successful.Select(s => s.Id).ToArray());
        var failure = Assert.Single(result.Failed);
        Assert.Equal("b", failure.Id);
        Assert.Equal("InvalidParameter", failure.Code);
        Assert.True(failure.SenderFault);
        var bodies = (await DrainAsync(url, 2)).Select(m => m.Body).Order().ToArray();
        Assert.Equal(["one", "three"], bodies);
        Assert.Equal("EmptyBatchRequest", await CodeOf(() => sns.PublishBatchAsync(new PublishBatchRequest { TopicArn = topic, PublishBatchRequestEntries = [] })));
        var eleven = Enumerable.Range(0, 11).Select(i => new PublishBatchRequestEntry { Id = "e" + i, Message = "m" }).ToList();
        Assert.Equal("TooManyEntriesInBatchRequest", await CodeOf(() => sns.PublishBatchAsync(new PublishBatchRequest { TopicArn = topic, PublishBatchRequestEntries = eleven })));
        Assert.Equal("BatchEntryIdsNotDistinct", await CodeOf(() => sns.PublishBatchAsync(new PublishBatchRequest { TopicArn = topic, PublishBatchRequestEntries = [new() { Id = "x", Message = "1" }, new() { Id = "x", Message = "2" }] })));
        Assert.Equal("InvalidBatchEntryId", await CodeOf(() => sns.PublishBatchAsync(new PublishBatchRequest { TopicArn = topic, PublishBatchRequestEntries = [new() { Id = "bad id", Message = "1" }] })));
        var big = Enumerable.Range(0, 2).Select(i => new PublishBatchRequestEntry { Id = "b" + i, Message = new string('a', 150000) }).ToList();
        Assert.Equal("BatchRequestTooLong", await CodeOf(() => sns.PublishBatchAsync(new PublishBatchRequest { TopicArn = topic, PublishBatchRequestEntries = big })));
    }

    [Fact]
    public async Task A_publisher_without_the_permission_is_denied()
    {
        var topic = await TopicAsync("closed");
        var nobody = Sns(await UserAsync("nobody"));
        Assert.Equal("AuthorizationError", await CodeOf(() => nobody.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x" })));
        Assert.Equal("AuthorizationError", await CodeOf(() => nobody.PublishBatchAsync(new PublishBatchRequest { TopicArn = topic, PublishBatchRequestEntries = [new() { Id = "a", Message = "x" }] })));
        var other = Sns(await UserAsync("other", Allow("sns:Publish", topic)));
        Assert.NotNull((await other.PublishAsync(new PublishRequest { TopicArn = topic, Message = "x" })).MessageId);
    }

    [Fact]
    public async Task A_service_principal_needs_the_topic_policy_to_publish()
    {
        var topic = await TopicAsync("svc");
        var (url, _, _) = await SubscribedQueueAsync(topic, "q");
        var target = Engine.Engine.Services.Targets;
        var delivery = new LocalCloud.Core.TargetDispatcher.Delivery
        {
            TargetArn = topic, SourceArn = "arn:aws:s3:::bucket", SourceService = "s3", Payload = "{\"Records\":[]}",
            Caller = LocalCloud.Core.Principal.Service("s3", Account),
        };
        var denied = await Assert.ThrowsAsync<LocalCloud.Core.AwsException>(() => target.SendAsync(delivery));
        Assert.Equal("AuthorizationError", denied.Code);
        var policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"s3.amazonaws.com"},"Action":"sns:Publish","Resource":"TOPIC","Condition":{"ArnLike":{"aws:SourceArn":"arn:aws:s3:::bucket"},"StringEquals":{"aws:SourceAccount":"ACCOUNT"}}}]}""".Replace("TOPIC", topic).Replace("ACCOUNT", Account);
        await Sns().SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = topic, AttributeName = "Policy", AttributeValue = policy });
        Assert.NotNull(await target.SendAsync(delivery));
        var message = Assert.Single(await DrainAsync(url, 1));
        Assert.Equal("{\"Records\":[]}", (string?)Envelope(message)["Message"]);
        var wrongSource = delivery with { SourceArn = "arn:aws:s3:::other" };
        await Assert.ThrowsAsync<LocalCloud.Core.AwsException>(() => target.SendAsync(wrongSource));
    }
}
