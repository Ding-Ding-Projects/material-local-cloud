using System.Text.Json.Nodes;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.S3.Model;
using Amazon.SimpleNotificationService.Model;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class CloudFormationStackTests : CloudFormationTestBase
{
    [Fact]
    public async Task A_stack_creates_its_resources_and_the_official_clients_see_them()
    {
        var template = Template(new JsonObject
        {
            ["Bucket"] = Res("AWS::S3::Bucket", new JsonObject { ["VersioningConfiguration"] = new JsonObject { ["Status"] = "Enabled" } }),
            ["Q"] = Queue(visibility: 45),
            ["T"] = Res("AWS::SNS::Topic", new JsonObject { ["DisplayName"] = "shown" }),
        }, outputs: new JsonObject
        {
            ["QueueArn"] = new JsonObject { ["Value"] = GetAtt("Q", "Arn"), ["Export"] = new JsonObject { ["Name"] = "q-arn" } },
            ["BucketName"] = new JsonObject { ["Value"] = Ref("Bucket") },
        });
        var stack = await CreateAsync("basic", template);
        Assert.Equal("CREATE_COMPLETE", stack.StackStatus.Value);
        var bucket = await PhysicalAsync("basic", "Bucket");
        var versioning = await S3().GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket });
        Assert.Equal("Enabled", versioning.VersioningConfig.Status.Value);
        var queueUrl = await PhysicalAsync("basic", "Q");
        var attributes = (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = queueUrl, AttributeNames = ["VisibilityTimeout", "QueueArn"] })).Attributes;
        Assert.Equal("45", attributes["VisibilityTimeout"]);
        var topic = await PhysicalAsync("basic", "T");
        Assert.Equal("shown", (await Sns().GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = topic })).Attributes["DisplayName"]);
        Assert.Equal(attributes["QueueArn"], stack.Outputs.Single(o => o.OutputKey == "QueueArn").OutputValue);
        Assert.Equal(bucket, stack.Outputs.Single(o => o.OutputKey == "BucketName").OutputValue);
        var exports = (await Cfn().ListExportsAsync(new ListExportsRequest())).Exports;
        Assert.Equal(attributes["QueueArn"], exports.Single(e => e.Name == "q-arn").Value);

        var events = (await Cfn().DescribeStackEventsAsync(new DescribeStackEventsRequest { StackName = "basic" })).StackEvents;
        Assert.Contains(events, e => e.ResourceType == "AWS::CloudFormation::Stack" && e.ResourceStatus.Value == "CREATE_COMPLETE");
        Assert.Contains(events, e => e.LogicalResourceId == "Q" && e.ResourceStatus.Value == "CREATE_IN_PROGRESS");
        var resources = (await Cfn().ListStackResourcesAsync(new ListStackResourcesRequest { StackName = "basic" })).StackResourceSummaries;
        Assert.Equal(3, resources.Count);

        await DeleteAsync("basic");
        await Assert.ThrowsAnyAsync<Exception>(() => Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = queueUrl, AttributeNames = ["All"] }));
        await Assert.ThrowsAnyAsync<Exception>(() => S3().GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket }));
        Assert.Empty((await Cfn().ListExportsAsync(new ListExportsRequest())).Exports ?? []);
    }

    [Fact]
    public async Task An_update_changes_a_resource_in_place_and_a_replacement_swaps_it()
    {
        await CreateAsync("swap", Template(new JsonObject { ["Q"] = Queue("one", 30) }));
        var first = await PhysicalAsync("swap", "Q");
        await UpdateAsync("swap", Template(new JsonObject { ["Q"] = Queue("one", 90) }));
        Assert.Equal(first, await PhysicalAsync("swap", "Q"));
        Assert.Equal("90", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = first, AttributeNames = ["VisibilityTimeout"] })).Attributes["VisibilityTimeout"]);

        await UpdateAsync("swap", Template(new JsonObject { ["Q"] = Queue("two", 90) }));
        var second = await PhysicalAsync("swap", "Q");
        Assert.NotEqual(first, second);
        Assert.EndsWith("/two", second);
        await Assert.ThrowsAnyAsync<Exception>(() => Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = first, AttributeNames = ["All"] }));
        await DeleteAsync("swap");
        await Assert.ThrowsAnyAsync<Exception>(() => Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = second, AttributeNames = ["All"] }));
    }

    [Fact]
    public async Task Describe_and_list_calls_round_trip_the_stack()
    {
        await CreateAsync("shape", Template(new JsonObject { ["Q"] = Queue() }, description: "hello"));
        var described = (await Cfn().DescribeStacksAsync(new DescribeStacksRequest { StackName = "shape" })).Stacks.Single();
        Assert.Equal("hello", described.Description);
        var listed = (await Cfn().ListStacksAsync(new ListStacksRequest())).StackSummaries;
        Assert.Contains(listed, s => s.StackName == "shape");
        var template = (await Cfn().GetTemplateAsync(new GetTemplateRequest { StackName = "shape" })).TemplateBody;
        Assert.Contains("AWS::SQS::Queue", template);
        var summary = await Cfn().GetTemplateSummaryAsync(new GetTemplateSummaryRequest { StackName = "shape" });
        Assert.Contains("AWS::SQS::Queue", summary.ResourceTypes);
        var validated = await Cfn().ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = template });
        Assert.Equal("hello", validated.Description);
        await Assert.ThrowsAnyAsync<Exception>(() => Cfn().ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = "{\"Resources\":{\"A\":{\"Type\":\"AWS::Nope::Thing\"}}}" }));
        var one = (await Cfn().DescribeStackResourcesAsync(new DescribeStackResourcesRequest { StackName = "shape" })).StackResources.Single();
        Assert.Equal("Q", one.LogicalResourceId);
        await Assert.ThrowsAnyAsync<Exception>(() => Cfn().CreateStackAsync(new CreateStackRequest { StackName = "shape", TemplateBody = template }));
    }
}
