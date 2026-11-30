using Amazon.SimpleNotificationService.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class SnsTopicTests : SnsTestBase
{
    [Fact]
    public async Task Creating_a_topic_twice_returns_the_same_arn_and_a_different_setting_is_refused()
    {
        var first = await TopicAsync("orders", new() { ["DisplayName"] = "Orders" });
        Assert.Equal($"arn:aws:sns:us-east-1:{Account}:orders", first);
        Assert.Equal(first, await TopicAsync("orders", new() { ["DisplayName"] = "Orders" }));
        Assert.Equal("InvalidParameter", await CodeOf(() => TopicAsync("orders", new() { ["DisplayName"] = "Other" })));
    }

    [Theory]
    [InlineData("bad name")]
    [InlineData("has.dot")]
    [InlineData("")]
    public async Task A_topic_name_with_unsupported_characters_is_refused(string name) =>
        Assert.Equal("InvalidParameter", await CodeOf(() => TopicAsync(name)));

    [Fact]
    public async Task A_fifo_topic_needs_the_suffix_and_the_attribute()
    {
        Assert.Equal("InvalidParameter", await CodeOf(() => TopicAsync("a.fifo")));
        Assert.Equal("InvalidParameter", await CodeOf(() => TopicAsync("b", new() { ["FifoTopic"] = "true" })));
        var arn = await TopicAsync("c.fifo", new() { ["FifoTopic"] = "true", ["ContentBasedDeduplication"] = "true" });
        var a = (await Sns().GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })).Attributes;
        Assert.Equal("true", a["FifoTopic"]);
        Assert.Equal("true", a["ContentBasedDeduplication"]);
    }

    [Fact]
    public async Task Topic_attributes_are_returned_and_changed()
    {
        var arn = await TopicAsync("t");
        var sns = Sns();
        var a = (await sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })).Attributes;
        Assert.Equal(arn, a["TopicArn"]);
        Assert.Equal(Account, a["Owner"]);
        Assert.Equal("0", a["SubscriptionsConfirmed"]);
        Assert.Contains("__default_statement_ID", a["Policy"]);
        await sns.SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = arn, AttributeName = "DisplayName", AttributeValue = "Hello" });
        Assert.Equal("Hello", (await sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })).Attributes["DisplayName"]);
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = arn, AttributeName = "Nope", AttributeValue = "x" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = arn, AttributeName = "ContentBasedDeduplication", AttributeValue = "true" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = arn, AttributeName = "Policy", AttributeValue = "{not json" })));
    }

    [Fact]
    public async Task Missing_topics_are_reported_and_deleting_twice_is_fine()
    {
        var sns = Sns();
        var missing = $"arn:aws:sns:us-east-1:{Account}:nothing";
        Assert.Equal("NotFound", await CodeOf(() => sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = missing })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = "not-an-arn" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = $"arn:aws:sns:eu-west-1:{Account}:t" })));
        var arn = await TopicAsync("gone");
        await sns.DeleteTopicAsync(new DeleteTopicRequest { TopicArn = arn });
        await sns.DeleteTopicAsync(new DeleteTopicRequest { TopicArn = arn });
        Assert.Equal("NotFound", await CodeOf(() => sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })));
    }

    [Fact]
    public async Task Listing_topics_pages_through_every_topic_once()
    {
        for (var i = 0; i < 230; i++) await TopicAsync($"topic-{i:D3}");
        var seen = new List<string>();
        string? token = null;
        var pages = 0;
        do
        {
            var page = await Sns().ListTopicsAsync(new ListTopicsRequest { NextToken = token });
            seen.AddRange(page.Topics.Select(t => t.TopicArn));
            token = page.NextToken;
            pages++;
        } while (token is not null);
        Assert.Equal(3, pages);
        Assert.Equal(230, seen.Distinct().Count());
        Assert.Equal(seen.Order(StringComparer.Ordinal), seen);
        Assert.Equal("InvalidParameter", await CodeOf(() => Sns().ListTopicsAsync(new ListTopicsRequest { NextToken = "%%%" })));
    }

    [Fact]
    public async Task Tags_are_added_replaced_listed_and_removed()
    {
        var arn = await TopicAsync("t");
        var sns = Sns();
        await sns.TagResourceAsync(new TagResourceRequest { ResourceArn = arn, Tags = [new Tag { Key = "env", Value = "dev" }, new Tag { Key = "team", Value = "a" }] });
        await sns.TagResourceAsync(new TagResourceRequest { ResourceArn = arn, Tags = [new Tag { Key = "env", Value = "prod" }] });
        var tags = (await sns.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceArn = arn })).Tags.ToDictionary(t => t.Key, t => t.Value);
        Assert.Equal(new Dictionary<string, string> { ["env"] = "prod", ["team"] = "a" }, tags);
        await sns.UntagResourceAsync(new UntagResourceRequest { ResourceArn = arn, TagKeys = ["team"] });
        Assert.Single((await sns.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceArn = arn })).Tags);
        Assert.Equal("ResourceNotFound", await CodeOf(() => sns.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceArn = $"arn:aws:sns:us-east-1:{Account}:none" })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.TagResourceAsync(new TagResourceRequest { ResourceArn = arn, Tags = [new Tag { Key = "aws:x", Value = "1" }] })));
        var many = Enumerable.Range(0, 51).Select(i => new Tag { Key = "k" + i, Value = "v" }).ToList();
        Assert.Equal("TagLimitExceeded", await CodeOf(() => sns.TagResourceAsync(new TagResourceRequest { ResourceArn = arn, Tags = many })));
    }

    [Fact]
    public async Task Tags_given_at_creation_are_kept()
    {
        var arn = (await Sns().CreateTopicAsync(new CreateTopicRequest { Name = "tagged", Tags = [new Tag { Key = "a", Value = "1" }] })).TopicArn;
        Assert.Equal("1", (await Sns().ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceArn = arn })).Tags.Single().Value);
    }

    [Fact]
    public async Task Topics_are_kept_across_a_restart()
    {
        var arn = await TopicAsync("kept", new() { ["DisplayName"] = "Kept" });
        await Engine.RestartAsync();
        Assert.Equal("Kept", (await Sns().GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })).Attributes["DisplayName"]);
    }

    [Fact]
    public async Task A_user_without_permission_is_denied_and_one_with_it_is_allowed()
    {
        var arn = await TopicAsync("guarded");
        var nobody = Sns(await UserAsync("nobody"));
        Assert.Equal("AuthorizationError", await CodeOf(() => nobody.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })));
        Assert.Equal("AuthorizationError", await CodeOf(() => nobody.ListTopicsAsync(new ListTopicsRequest())));
        var reader = Sns(await UserAsync("reader", Allow("sns:GetTopicAttributes", arn)));
        Assert.Equal(arn, (await reader.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })).Attributes["TopicArn"]);
        Assert.Equal("AuthorizationError", await CodeOf(() => reader.DeleteTopicAsync(new DeleteTopicRequest { TopicArn = arn })));
    }

    [Fact]
    public async Task Permissions_are_added_to_the_topic_policy_and_removed()
    {
        var arn = await TopicAsync("shared");
        var sns = Sns();
        await sns.AddPermissionAsync(new AddPermissionRequest { TopicArn = arn, Label = "friend", AWSAccountId = ["111122223333"], ActionName = ["Publish", "Subscribe"] });
        var policy = (await sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })).Attributes["Policy"];
        Assert.Contains("friend", policy);
        Assert.Contains("arn:aws:iam::111122223333:root", policy);
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.AddPermissionAsync(new AddPermissionRequest { TopicArn = arn, Label = "friend", AWSAccountId = ["111122223333"], ActionName = ["Publish"] })));
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.AddPermissionAsync(new AddPermissionRequest { TopicArn = arn, Label = "x", AWSAccountId = ["111122223333"], ActionName = ["Explode"] })));
        await sns.RemovePermissionAsync(new RemovePermissionRequest { TopicArn = arn, Label = "friend" });
        Assert.DoesNotContain("friend", (await sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = arn })).Attributes["Policy"]);
        Assert.Equal("InvalidParameter", await CodeOf(() => sns.RemovePermissionAsync(new RemovePermissionRequest { TopicArn = arn, Label = "friend" })));
    }

    [Fact]
    public async Task A_topic_policy_lets_another_user_publish_and_a_deny_beats_an_allow()
    {
        var arn = await TopicAsync("policy");
        var alice = await UserAsync("alice");
        var aliceSns = Sns(alice);
        var publish = new PublishRequest { TopicArn = arn, Message = "hi" };
        Assert.Equal("AuthorizationError", await CodeOf(() => aliceSns.PublishAsync(publish)));
        var allow = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::{{Account}}:user/alice"},"Action":"sns:Publish","Resource":"{{arn}}"}]}""";
        await Sns().SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = arn, AttributeName = "Policy", AttributeValue = allow });
        Assert.NotNull((await aliceSns.PublishAsync(publish)).MessageId);
        var deny = allow.Replace("\"Allow\"", "\"Deny\"");
        await Sns().SetTopicAttributesAsync(new SetTopicAttributesRequest { TopicArn = arn, AttributeName = "Policy", AttributeValue = deny });
        Assert.Equal("AuthorizationError", await CodeOf(() => aliceSns.PublishAsync(publish)));
    }

    [Fact]
    public async Task An_unbuilt_operation_is_reported_as_not_built()
    {
        var error = await Assert.ThrowsAnyAsync<Amazon.Runtime.AmazonServiceException>(() => Sns().CreatePlatformApplicationAsync(new CreatePlatformApplicationRequest { Name = "x", Platform = "GCM" }));
        Assert.Equal("NotImplemented", error.ErrorCode);
    }
}
