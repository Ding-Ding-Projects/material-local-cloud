using System.Text.Json.Nodes;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.SQS.Model;
using LocalCloud.Services.CloudFormation;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>The engine is stopped at every step of a deployment. Starting it again must finish the work, or undo it, without making anything twice.</summary>
[Collection("cfn-hooks")]
public sealed class CloudFormationResumeTests : CloudFormationTestBase
{
    private static string Chain(int visibility = 30, string suffix = "") => Template(new JsonObject
    {
        ["A"] = Queue("res-a" + suffix, visibility),
        ["B"] = Res("AWS::SQS::Queue", new JsonObject { ["QueueName"] = "res-b" + suffix, ["VisibilityTimeout"] = visibility }, ("DependsOn", "A")),
        ["C"] = Res("AWS::SQS::Queue", new JsonObject { ["QueueName"] = "res-c" + suffix, ["VisibilityTimeout"] = visibility }, ("DependsOn", "B")),
    });

    private async Task StopAt(string stack, string logical, bool after, Func<Task> start)
    {
        var reached = new TaskCompletionSource();
        Func<string, string, CancellationToken, Task> hook = async (s, l, cancel) =>
        {
            if (s != stack || l != logical) return;
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancel);
        };
        if (after) CloudFormationService.AfterResource = hook; else CloudFormationService.BeforeResource = hook;
        await start();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
        CloudFormationService.ResetHooks();
        await Engine.RestartAsync();
    }

    private async Task<List<string>> QueuesAsync() => ((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls ?? []).Select(u => u[(u.LastIndexOf('/') + 1)..]).Order().ToList();

    [Theory]
    [InlineData("A", false)]
    [InlineData("A", true)]
    [InlineData("B", false)]
    [InlineData("B", true)]
    [InlineData("C", false)]
    [InlineData("C", true)]
    public async Task A_create_that_is_stopped_midway_finishes_without_double_creating(string logical, bool after)
    {
        await StopAt("rc", logical, after, () => Cfn().CreateStackAsync(new CreateStackRequest { StackName = "rc", TemplateBody = Chain() }));
        await WaitAsync("rc", "CREATE_COMPLETE");
        Assert.Equal(["res-a", "res-b", "res-c"], await QueuesAsync());
        var resources = (await Cfn().ListStackResourcesAsync(new ListStackResourcesRequest { StackName = "rc" })).StackResourceSummaries;
        Assert.Equal(3, resources.Count);
        Assert.All(resources, r => Assert.Equal("CREATE_COMPLETE", r.ResourceStatus.Value));
        await DeleteAsync("rc");
        Assert.Empty(await QueuesAsync());
    }

    [Theory]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("C", false)]
    public async Task A_create_that_fails_and_is_stopped_while_rolling_back_still_ends_clean(string logical, bool after)
    {
        var template = Template(new JsonObject
        {
            ["A"] = Queue("fail-a"), ["B"] = Res("AWS::SQS::Queue", new JsonObject { ["QueueName"] = "fail-b" }, ("DependsOn", "A")),
            ["C"] = Res("AWS::S3::Bucket", new JsonObject { ["BucketName"] = "NOT_VALID" }, ("DependsOn", "B")),
        });
        var armed = false;
        var reached = new TaskCompletionSource();
        Func<string, string, CancellationToken, Task> hook = async (s, l, cancel) =>
        {
            if (s != "rf" || l != logical || !armed || (logical == "C")) return;
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancel);
        };
        // The rollback deletes B then A; the hook only fires for a resource that is already created, so it fires during that rollback.
        if (after) CloudFormationService.AfterResource = hook; else CloudFormationService.BeforeResource = hook;
        armed = logical != "C";
        await Cfn().CreateStackAsync(new CreateStackRequest { StackName = "rf", TemplateBody = template });
        if (logical != "C") await reached.Task.WaitAsync(TimeSpan.FromSeconds(20));
        CloudFormationService.ResetHooks();
        await Engine.RestartAsync();
        var stack = await WaitAsync("rf", "ROLLBACK_COMPLETE");
        Assert.Contains("C", stack.StackStatusReason);
        Assert.Empty(await QueuesAsync());
    }

    [Theory]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("C", false)]
    public async Task A_delete_that_is_stopped_midway_finishes(string logical, bool after)
    {
        await CreateAsync("rd", Chain());
        await StopAt("rd", logical, after, () => Cfn().DeleteStackAsync(new DeleteStackRequest { StackName = "rd" }));
        await WaitAsync("rd", "DELETE_COMPLETE");
        Assert.Empty(await QueuesAsync());
    }

    [Theory]
    [InlineData("A", false)]
    [InlineData("B", true)]
    [InlineData("C", false)]
    public async Task An_update_with_a_replacement_that_is_stopped_midway_finishes(string logical, bool after)
    {
        await CreateAsync("ru", Chain(30));
        var before = await PhysicalAsync("ru", "B");
        await StopAt("ru", logical, after, () => Cfn().UpdateStackAsync(new UpdateStackRequest { StackName = "ru", TemplateBody = Chain(45, "-2") }));
        await WaitAsync("ru", "UPDATE_COMPLETE");
        Assert.Equal(["res-a-2", "res-b-2", "res-c-2"], await QueuesAsync());
        Assert.NotEqual(before, await PhysicalAsync("ru", "B"));
        await DeleteAsync("ru");
        Assert.Empty(await QueuesAsync());
    }

    [Theory]
    [InlineData("A", false)]
    [InlineData("A", true)]
    [InlineData("B", true)]
    [InlineData("C", true)]
    public async Task Types_that_refuse_a_second_create_are_found_again_after_a_stop(string logical, bool after)
    {
        var template = Template(new JsonObject
        {
            ["A"] = Res("AWS::S3::Bucket", new JsonObject { ["BucketName"] = "resume-bucket" }),
            ["B"] = Res("AWS::DynamoDB::Table", new JsonObject
            {
                ["TableName"] = "resume-table", ["BillingMode"] = "PAY_PER_REQUEST",
                ["AttributeDefinitions"] = new JsonArray(new JsonObject { ["AttributeName"] = "id", ["AttributeType"] = "S" }),
                ["KeySchema"] = new JsonArray(new JsonObject { ["AttributeName"] = "id", ["KeyType"] = "HASH" }),
            }, ("DependsOn", "A")),
            ["C"] = Res("AWS::IAM::Role", new JsonObject { ["RoleName"] = "resume-role", ["AssumeRolePolicyDocument"] = JsonNode.Parse("""{"Version":"2012-10-17","Statement":[]}""") }, ("DependsOn", "B")),
        });
        await StopAt("rm", logical, after, () => Cfn().CreateStackAsync(new CreateStackRequest { StackName = "rm", TemplateBody = template, Capabilities = ["CAPABILITY_NAMED_IAM"] }));
        await WaitAsync("rm", "CREATE_COMPLETE");
        Assert.Equal(3, (await Cfn().ListStackResourcesAsync(new ListStackResourcesRequest { StackName = "rm" })).StackResourceSummaries.Count);
        await DeleteAsync("rm");
    }
}
