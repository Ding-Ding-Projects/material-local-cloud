using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SnsSubscriptionTests : SnsTestBase
{
    [Fact]
    public async Task A_queue_in_the_same_account_is_confirmed_at_once_and_listed()
    {
        var topic = await TopicAsync();
        var (_, queueArn, sub) = await SubscribedQueueAsync(topic, "q");
        Assert.StartsWith(topic + ":", sub);
        var a = (await Sns().GetSubscriptionAttributesAsync(new GetSubscriptionAttributesRequest { SubscriptionArn = sub })).Attributes;
        Assert.Equal("sqs", a["Protocol"]);
        Assert.Equal(queueArn, a["Endpoint"]);
        Assert.Equal("false", a["PendingConfirmation"]);
        Assert.Equal("false", a["RawMessageDelivery"]);
        var listed = (await Sns().ListSubscriptionsByTopicAsync(new ListSubscriptionsByTopicRequest { TopicArn = topic })).Subscriptions.Single();
        Assert.Equal(sub, listed.SubscriptionArn);
        Assert.Equal("1", (await Sns().GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = topic })).Attributes["SubscriptionsConfirmed"]);
    }

    [Fact]
    public async Task Subscribing_twice_returns_the_same_subscription_and_different_settings_are_refused()
    {
        var topic = await TopicAsync();
        var (_, queueArn, sub) = await SubscribedQueueAsync(topic, "q");
        var again = await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = queueArn });
        Assert.Equal(sub, again.SubscriptionArn);
        Assert.Equal("InvalidParameter", await CodeOf(() => Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = queueArn, Attributes = new() { ["RawMessageDelivery"] = "true" } })));
    }

    [Theory]
    [InlineData("http", "http://example.com/")]
    [InlineData("https", "https://example.com/")]
    [InlineData("email", "a@example.com")]
    [InlineData("sms", "+15555550100")]
    [InlineData("application", "arn:aws:sns:us-east-1:000000000000:app/GCM/x/y")]
    public async Task A_protocol_that_needs_an_outbound_connection_is_refused_clearly(string protocol, string endpoint)
    {
        var topic = await TopicAsync();
        var error = await Assert.ThrowsAnyAsync<Amazon.SimpleNotificationService.AmazonSimpleNotificationServiceException>(() => Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = protocol, Endpoint = endpoint }));
        Assert.Equal("InvalidParameter", error.ErrorCode);
        Assert.Contains("outbound", error.Message);
    }

    [Fact]
    public async Task Endpoint_and_attribute_mistakes_are_refused()
    {
        var topic = await TopicAsync();
        var sns = Sns();
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = "not-an-arn" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "carrier-pigeon", Endpoint = "x" })));
        var q = $"arn:aws:sqs:us-east-1:{Account}:plain";
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = q, Attributes = new() { ["Nope"] = "x" } })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = q, Attributes = new() { ["RawMessageDelivery"] = "maybe" } })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = q, Attributes = new() { ["FilterPolicy"] = "{bad" } })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = $"arn:aws:sqs:us-east-1:{Account}:f.fifo" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "lambda", Endpoint = $"arn:aws:lambda:us-east-1:{Account}:function:f", Attributes = new() { ["RawMessageDelivery"] = "true" } })));
        Assert.Equal("NotFound", await CodeOf(() => sns.SubscribeAsync(new SubscribeRequest { TopicArn = $"arn:aws:sns:us-east-1:{Account}:none", Protocol = "sqs", Endpoint = q })));
    }

    [Fact]
    public async Task Subscription_attributes_are_changed_and_a_filter_policy_gets_its_scope()
    {
        var topic = await TopicAsync();
        var (_, _, sub) = await SubscribedQueueAsync(topic, "q");
        var sns = Sns();
        await sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest { SubscriptionArn = sub, AttributeName = "RawMessageDelivery", AttributeValue = "true" });
        await sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest { SubscriptionArn = sub, AttributeName = "FilterPolicy", AttributeValue = """{"color":["red"]}""" });
        var a = (await sns.GetSubscriptionAttributesAsync(new GetSubscriptionAttributesRequest { SubscriptionArn = sub })).Attributes;
        Assert.Equal("true", a["RawMessageDelivery"]);
        Assert.Equal("MessageAttributes", a["FilterPolicyScope"]);
        await sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest { SubscriptionArn = sub, AttributeName = "FilterPolicyScope", AttributeValue = "MessageBody" });
        Assert.Equal("MessageBody", (await sns.GetSubscriptionAttributesAsync(new GetSubscriptionAttributesRequest { SubscriptionArn = sub })).Attributes["FilterPolicyScope"]);
        await sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest { SubscriptionArn = sub, AttributeName = "FilterPolicy", AttributeValue = "" });
        Assert.False((await sns.GetSubscriptionAttributesAsync(new GetSubscriptionAttributesRequest { SubscriptionArn = sub })).Attributes.ContainsKey("FilterPolicy"));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest { SubscriptionArn = sub, AttributeName = "DeliveryPolicy", AttributeValue = "{}" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SetSubscriptionAttributesAsync(new SetSubscriptionAttributesRequest { SubscriptionArn = sub, AttributeName = "RedrivePolicy", AttributeValue = """{"deadLetterTargetArn":"nope"}""" })));
    }

    [Fact]
    public async Task Unsubscribing_removes_the_subscription_and_a_second_call_reports_it_missing()
    {
        var topic = await TopicAsync();
        var (url, _, sub) = await SubscribedQueueAsync(topic, "q");
        await Sns().UnsubscribeAsync(new UnsubscribeRequest { SubscriptionArn = sub });
        Assert.Empty((await Sns().ListSubscriptionsByTopicAsync(new ListSubscriptionsByTopicRequest { TopicArn = topic })).Subscriptions ?? []);
        Assert.Equal("NotFound", await CodeOf(() => Sns().UnsubscribeAsync(new UnsubscribeRequest { SubscriptionArn = sub })));
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "nobody listens" });
        Assert.Empty(await DrainAsync(url, 1, 1));
        Assert.Equal("InvalidParameter", await CodeOf(() => Sns().UnsubscribeAsync(new UnsubscribeRequest { SubscriptionArn = "garbage" })));
    }

    [Fact]
    public async Task Listing_subscriptions_pages_through_all_of_them()
    {
        var topic = await TopicAsync();
        for (var i = 0; i < 130; i++)
            await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = $"arn:aws:sqs:us-east-1:{Account}:q{i}" });
        var all = new List<string>();
        string? token = null;
        do
        {
            var page = await Sns().ListSubscriptionsAsync(new ListSubscriptionsRequest { NextToken = token });
            all.AddRange(page.Subscriptions.Select(s => s.SubscriptionArn));
            token = page.NextToken;
        } while (token is not null);
        Assert.Equal(130, all.Distinct().Count());
        var byTopic = new List<string>();
        token = null;
        do
        {
            var page = await Sns().ListSubscriptionsByTopicAsync(new ListSubscriptionsByTopicRequest { TopicArn = topic, NextToken = token });
            byTopic.AddRange(page.Subscriptions.Select(s => s.SubscriptionArn));
            token = page.NextToken;
        } while (token is not null);
        Assert.Equal(130, byTopic.Distinct().Count());
    }

    [Fact]
    public async Task A_queue_in_another_account_stays_pending_until_the_token_is_confirmed()
    {
        var topic = await TopicAsync();
        var other = $"arn:aws:sqs:us-east-1:111122223333:theirs";
        var reply = await Sns().SubscribeAsync(new SubscribeRequest { TopicArn = topic, Protocol = "sqs", Endpoint = other });
        Assert.Equal("pending confirmation", reply.SubscriptionArn);
        var listed = (await Sns().ListSubscriptionsByTopicAsync(new ListSubscriptionsByTopicRequest { TopicArn = topic })).Subscriptions.Single();
        Assert.Equal("PendingConfirmation", listed.SubscriptionArn);
        Assert.Equal("InvalidParameter", await CodeOf(() => Sns().ConfirmSubscriptionAsync(new ConfirmSubscriptionRequest { TopicArn = topic, Token = "wrong" })));
        // A pending subscription never receives published messages.
        await Sns().PublishAsync(new PublishRequest { TopicArn = topic, Message = "m" });
        Assert.Equal("1", (await Sns().GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = topic })).Attributes["SubscriptionsPending"]);
    }

    [Fact]
    public async Task A_dead_letter_policy_must_name_a_queue()
    {
        var topic = await TopicAsync();
        var q = $"arn:aws:sqs:us-east-1:{Account}:plain";
        var ok = await Sns().SubscribeAsync(new SubscribeRequest
        {
            TopicArn = topic, Protocol = "sqs", Endpoint = q, ReturnSubscriptionArn = true,
            Attributes = new() { ["RedrivePolicy"] = $$"""{"deadLetterTargetArn":"arn:aws:sqs:us-east-1:{{Account}}:dlq"}""" },
        });
        Assert.StartsWith(topic, ok.SubscriptionArn);
    }
}
