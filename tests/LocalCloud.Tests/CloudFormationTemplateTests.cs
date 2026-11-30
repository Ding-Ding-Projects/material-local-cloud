using System.Text;
using System.Text.Json.Nodes;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.S3.Model;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Template input: nested stacks fetched from local S3, YAML, hostile documents and malformed intrinsics.</summary>
public sealed class CloudFormationTemplateTests : CloudFormationTestBase
{
    private async Task<string> UploadAsync(string bucket, string key, string body)
    {
        var s3 = S3();
        try { await s3.PutBucketAsync(new PutBucketRequest { BucketName = bucket }); } catch (Amazon.S3.AmazonS3Exception) { }
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = body });
        return $"{Engine.Url}/{bucket}/{key}";
    }

    private static string Child() => Template(new JsonObject { ["Q"] = Res("AWS::SQS::Queue", new JsonObject { ["QueueName"] = Ref("Name"), ["VisibilityTimeout"] = Ref("Visibility") }) },
        new JsonObject { ["Name"] = new JsonObject { ["Type"] = "String" }, ["Visibility"] = new JsonObject { ["Type"] = "Number", ["Default"] = "30" } },
        new JsonObject { ["QueueUrl"] = new JsonObject { ["Value"] = Ref("Q") }, ["QueueArn"] = new JsonObject { ["Value"] = GetAtt("Q", "Arn") } });

    [Fact]
    public async Task A_nested_stack_is_read_from_local_storage_and_follows_its_parent()
    {
        var url = await UploadAsync("templates", "child.json", Child());
        string Parent(string name, int visibility) => Template(new JsonObject
        {
            ["Inner"] = Res("AWS::CloudFormation::Stack", new JsonObject { ["TemplateURL"] = url, ["Parameters"] = new JsonObject { ["Name"] = name, ["Visibility"] = visibility.ToString() } }),
        }, outputs: new JsonObject { ["Url"] = new JsonObject { ["Value"] = GetAtt("Inner", "Outputs.QueueUrl") } });

        var stack = await CreateAsync("outer", Parent("nested-q", 30));
        var queue = (await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls.Single();
        Assert.Equal(queue, stack.Outputs.Single().OutputValue);
        var childId = await PhysicalAsync("outer", "Inner");
        var child = (await Cfn().DescribeStacksAsync(new DescribeStacksRequest { StackName = childId })).Stacks.Single();
        Assert.Equal(stack.StackId, child.ParentId);
        Assert.Equal(stack.StackId, child.RootId);

        await UpdateAsync("outer", Parent("nested-q", 77));
        Assert.Equal("77", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = queue, AttributeNames = ["VisibilityTimeout"] })).Attributes["VisibilityTimeout"]);

        await DeleteAsync("outer");
        Assert.Empty((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls ?? []);
        Assert.Equal("DELETE_COMPLETE", (await Cfn().DescribeStacksAsync(new DescribeStacksRequest { StackName = childId })).Stacks.Single().StackStatus.Value);
    }

    [Fact]
    public async Task A_nested_stack_that_fails_fails_its_parent_and_leaves_nothing()
    {
        var bad = Template(new JsonObject { ["Q"] = Queue("half-made"), ["B"] = Res("AWS::S3::Bucket", new JsonObject { ["BucketName"] = "NOT_VALID" }, ("DependsOn", "Q")) });
        var url = await UploadAsync("templates", "bad.json", bad);
        var stack = await CreateAsync("outer-bad", Template(new JsonObject { ["Inner"] = Res("AWS::CloudFormation::Stack", new JsonObject { ["TemplateURL"] = url }) }), "ROLLBACK_COMPLETE");
        Assert.Contains("Inner", stack.StackStatusReason);
        Assert.Empty((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls ?? []);
    }

    [Fact]
    public async Task Templates_may_only_come_from_local_storage()
    {
        var cfn = Cfn();
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "remote", TemplateURL = "https://example.com/template.json" }));
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "missing", TemplateURL = $"{Engine.Url}/nobucket/none.json" }));
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "both", TemplateURL = $"{Engine.Url}/a/b.json", TemplateBody = Template(new JsonObject { ["Q"] = Queue() }) }));
    }

    [Fact]
    public async Task Yaml_templates_with_short_form_intrinsics_deploy()
    {
        const string yaml = """
            AWSTemplateFormatVersion: '2010-09-09'
            Parameters:
              Env: {Type: String, Default: dev, AllowedValues: [dev, prod]}
            Conditions:
              IsProd: !Equals [!Ref Env, prod]
            Mappings:
              Sizes: {dev: {Timeout: '20'}, prod: {Timeout: '90'}}
            Resources:
              Q:
                Type: AWS::SQS::Queue
                Properties:
                  QueueName: !Sub 'yaml-${Env}'
                  VisibilityTimeout: !FindInMap [Sizes, !Ref Env, Timeout]
              ProdOnly:
                Type: AWS::SNS::Topic
                Condition: IsProd
            Outputs:
              Arn: {Value: !GetAtt Q.Arn}
            """;
        var stack = await CreateAsync("yaml", yaml);
        Assert.EndsWith(":yaml-dev", stack.Outputs.Single().OutputValue);
        Assert.Single((await Cfn().ListStackResourcesAsync(new ListStackResourcesRequest { StackName = "yaml" })).StackResourceSummaries);
        var url = (await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls.Single();
        Assert.Equal("20", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["VisibilityTimeout"] })).Attributes["VisibilityTimeout"]);
        await UpdateAsync("yaml", yaml, "UPDATE_COMPLETE", ("Env", "prod"));
        Assert.Equal(2, (await Cfn().ListStackResourcesAsync(new ListStackResourcesRequest { StackName = "yaml" })).StackResourceSummaries.Count);
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => UpdateAsync("yaml", yaml, "UPDATE_COMPLETE", ("Env", "staging")));
    }

    [Fact]
    public async Task Hostile_templates_are_refused_quickly()
    {
        var cfn = Cfn();
        var bomb = new StringBuilder("a0: &a0 [x, x, x, x, x, x, x, x, x, x]\n");
        for (var i = 1; i < 12; i++) bomb.Append($"a{i}: &a{i} [{string.Join(", ", Enumerable.Repeat("*a" + (i - 1), 10))}]\n");
        bomb.Append("Resources:\n  Q:\n    Type: AWS::SQS::Queue\n");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = bomb.ToString() }));
        Assert.Equal("ValidationError", error.ErrorCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The alias bomb took too long to refuse.");

        var deepJson = new string('[', 5000) + new string(']', 5000);
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = "{\"Resources\":{\"Q\":{\"Type\":\"AWS::SQS::Queue\",\"Properties\":{\"X\":" + deepJson + "}}}}" }));
        var deepYaml = "Resources:\n  Q:\n    Type: AWS::SQS::Queue\n    Properties:\n      X: " + string.Concat(Enumerable.Repeat("[", 3000)) + string.Concat(Enumerable.Repeat("]", 3000));
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = deepYaml }));
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = "Resources: {Q: {Type: AWS::SQS::Queue}}\n---\nResources: {}" }));
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = new string('x', 60_000) }));
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.ValidateTemplateAsync(new ValidateTemplateRequest { TemplateBody = "Resources:\n  Q: !Unknown [a]\n" }));
    }

    [Fact]
    public async Task Malformed_intrinsics_give_validation_errors_and_never_internal_ones()
    {
        var random = new Random(20261130);
        string[] functions = ["Ref", "Fn::Join", "Fn::Sub", "Fn::Select", "Fn::Split", "Fn::GetAtt", "Fn::If", "Fn::Equals", "Fn::And", "Fn::Or", "Fn::Not", "Fn::FindInMap", "Fn::ImportValue", "Fn::Base64", "Fn::Cidr", "Fn::GetAZs", "Fn::Length", "Fn::ToJsonString", "Condition", "Fn::Transform", "Fn::Nope"];
        JsonNode? Junk(int depth)
        {
            switch (depth > 3 ? random.Next(5) : random.Next(9))
            {
                case 0: return null;
                case 1: return random.Next(-5, 100);
                case 2: return "text" + random.Next(10);
                case 3: return random.Next(2) == 0;
                case 4: return "${Q} and ${Missing} and ${!literal} and ${Q.Arn}";
                case 5: return new JsonArray(Enumerable.Range(0, random.Next(0, 4)).Select(_ => Junk(depth + 1)).ToArray());
                case 6: return new JsonObject { [functions[random.Next(functions.Length)]] = Junk(depth + 1) };
                case 7: return new JsonObject { [functions[random.Next(functions.Length)]] = Junk(depth + 1), ["Second"] = Junk(depth + 1) };
                default: return new JsonObject { ["Fn::Join"] = new JsonArray(Junk(depth + 1), Junk(depth + 1)) };
            }
        }
        var cfn = Cfn();
        for (var i = 0; i < 120; i++)
        {
            var template = new JsonObject
            {
                ["Parameters"] = new JsonObject { ["P"] = new JsonObject { ["Type"] = "String", ["Default"] = "d" } },
                ["Conditions"] = new JsonObject { ["C"] = new JsonObject { ["Fn::Equals"] = new JsonArray(Junk(2), Junk(2)) } },
                ["Resources"] = new JsonObject { ["Q"] = new JsonObject { ["Type"] = "AWS::SQS::Queue", ["Properties"] = new JsonObject { ["QueueName"] = Junk(0) } } },
                ["Outputs"] = new JsonObject { ["O"] = new JsonObject { ["Value"] = Junk(0) } },
            }.ToJsonString();
            try
            {
                await cfn.CreateStackAsync(new CreateStackRequest { StackName = "fuzz" + i, TemplateBody = template, Capabilities = ["CAPABILITY_IAM"] });
                var until = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < until && (await cfn.DescribeStacksAsync(new DescribeStacksRequest { StackName = "fuzz" + i })).Stacks.Single().StackStatus.Value.EndsWith("IN_PROGRESS", StringComparison.Ordinal)) await Task.Delay(30);
                var final = (await cfn.DescribeStacksAsync(new DescribeStacksRequest { StackName = "fuzz" + i })).Stacks.Single();
                Assert.False(final.StackStatus.Value.EndsWith("IN_PROGRESS", StringComparison.Ordinal), $"Case {i} never finished: {template}");
                Assert.DoesNotContain("Internal failure", final.StackStatusReason ?? "");
                Assert.DoesNotContain("Internal failure", string.Join(" ", (await cfn.DescribeStackEventsAsync(new DescribeStackEventsRequest { StackName = "fuzz" + i })).StackEvents.Select(e => e.ResourceStatusReason)));
            }
            catch (AmazonCloudFormationException e)
            {
                Assert.True(e.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.NotImplemented, $"Case {i} gave {e.StatusCode} {e.ErrorCode}: {e.Message}\n{template}");
                Assert.NotEqual("InternalFailure", e.ErrorCode);
            }
        }
    }
}
