using LocalCloud.Client;
using Amazon.SimpleNotificationService.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>The two operations that exist only in this engine: delivery status and the filter policy tester.</summary>
public sealed class SnsLocalTests : SnsTestBase
{
    private async Task<EngineClient> ClientAsync(Amazon.Runtime.AWSCredentials? credentials = null)
    {
        var key = await (credentials ?? Engine.Root).GetCredentialsAsync();
        return new EngineClient(new EngineConnection(Engine.Url, "us-east-1", Account, key.AccessKey, key.SecretKey, Engine.Engine.ControlToken, 0));
    }

    private static KeyValuePair<string, string> P(string k, string v) => new(k, v);

    private static System.Xml.Linq.XElement Result(System.Xml.Linq.XElement response) => response.Elements().First(e => e.Name.LocalName.EndsWith("Result", StringComparison.Ordinal));

    [Fact]
    public async Task The_tester_checks_a_policy_and_a_sample_the_way_a_subscription_would()
    {
        using var client = await ClientAsync();
        var match = Result(await client.QueryAsync("sns", "LocalCloudTestFilterPolicy", "2010-03-31",
            [P("FilterPolicy", """{"c":["red"]}"""), P("FilterPolicyScope", "MessageAttributes"), P("MessageAttributes.entry.1.Name", "c"), P("MessageAttributes.entry.1.Value.DataType", "String"), P("MessageAttributes.entry.1.Value.StringValue", "red")]));
        Assert.Equal("true", match.Element("Valid")!.Value);
        Assert.Equal("true", match.Element("Matches")!.Value);
        var miss = Result(await client.QueryAsync("sns", "LocalCloudTestFilterPolicy", "2010-03-31",
            [P("FilterPolicy", """{"c":["red"]}"""), P("MessageAttributes.entry.1.Name", "c"), P("MessageAttributes.entry.1.Value.DataType", "String"), P("MessageAttributes.entry.1.Value.StringValue", "blue")]));
        Assert.Equal("false", miss.Element("Matches")!.Value);
        var body = Result(await client.QueryAsync("sns", "LocalCloudTestFilterPolicy", "2010-03-31", [P("FilterPolicy", """{"a":{"b":["x"]}}"""), P("FilterPolicyScope", "MessageBody"), P("Message", """{"a":{"b":"x"}}""")]));
        Assert.Equal("true", body.Element("Matches")!.Value);
        var invalid = Result(await client.QueryAsync("sns", "LocalCloudTestFilterPolicy", "2010-03-31", [P("FilterPolicy", """{"c":[{"nope":1}]}""")]));
        Assert.Equal("false", invalid.Element("Valid")!.Value);
        Assert.Contains("operator", invalid.Element("Error")!.Value);
        var empty = Result(await client.QueryAsync("sns", "LocalCloudTestFilterPolicy", "2010-03-31", [P("FilterPolicy", "")]));
        Assert.Equal("true", empty.Element("Matches")!.Value);
    }

    [Fact]
    public async Task Delivery_status_lists_each_delivery_with_its_state()
    {
        var topic = await TopicAsync("status");
        var (url, _, sub) = await SubscribedQueueAsync(topic, "statusq", new() { ["RawMessageDelivery"] = "true" });
        var closed = await QueueAsync("statusclosed");
        var closedArn = await ArnAsync(closed);
        await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = closedArn });
        var sent = await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "hello" });
        Assert.Single(await DrainAsync(url, 1));
        await Task.Delay(300);
        using var client = await ClientAsync();
        var list = await client.QueryAsync("sns", "LocalCloudListDeliveries", "2010-03-31", [P("TopicArn", topic)]);
        var rows = list.Descendants("member").ToList();
        Assert.Equal(2, rows.Count);
        var done = rows.Single(r => r.Element("Endpoint")!.Value != closedArn);
        Assert.Equal("DONE", done.Element("Status")!.Value);
        Assert.Equal(sent.MessageId, done.Element("MessageId")!.Value);
        Assert.Equal(sub, done.Element("SubscriptionArn")!.Value);
        var waiting = rows.Single(r => r.Element("Endpoint")!.Value == closedArn);
        Assert.Equal("PENDING", waiting.Element("Status")!.Value);
        Assert.NotEqual("0", waiting.Element("NextAttempt")!.Value);
        Assert.Contains("not authorized", waiting.Element("Error")!.Value);
    }

    [Fact]
    public async Task The_local_operations_need_permission_like_every_other()
    {
        var topic = await TopicAsync("guarded");
        using var nobody = await ClientAsync(await UserAsync("nobody"));
        var denied = await Assert.ThrowsAsync<EngineException>(() => nobody.QueryAsync("sns", "LocalCloudListDeliveries", "2010-03-31", [P("TopicArn", topic)]));
        Assert.Equal("AuthorizationError", denied.Code);
        var deniedTest = await Assert.ThrowsAsync<EngineException>(() => nobody.QueryAsync("sns", "LocalCloudTestFilterPolicy", "2010-03-31", [P("FilterPolicy", "{}")]));
        Assert.Equal("AuthorizationError", deniedTest.Code);
    }

    [Fact]
    public void Every_listed_operation_has_a_test_somewhere_in_this_folder()
    {
        var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var text = string.Concat(Directory.EnumerateFiles(Path.Combine(folder, "LocalCloud.Tests"), "Sns*Tests.cs").Select(File.ReadAllText));
        foreach (var operation in Service().Operations)
            Assert.True(text.Contains(operation + "Async", StringComparison.Ordinal) || text.Contains("\"" + operation + "\"", StringComparison.Ordinal), operation + " has no test");
    }
}
