using System.Text.Json.Nodes;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.IdentityManagement.Model;
using Amazon.S3.Model;
using Amazon.SecretsManager.Model;
using Amazon.SQS.Model;
using LocalCloud.Services.CloudFormation;
using Xunit;

namespace LocalCloud.Tests;

[CollectionDefinition("cfn-hooks", DisableParallelization = true)]
public sealed class CloudFormationHooksCollection;

/// <summary>The rules of stacks: secrets, capabilities, policies, protection, exports, rollback, tokens and roles.</summary>
[Collection("cfn-hooks")]
public sealed class CloudFormationRulesTests : CloudFormationTestBase
{
    private static JsonObject BadBucket() => Res("AWS::S3::Bucket", new JsonObject { ["BucketName"] = "NOT_A_VALID_BUCKET_NAME" });

    private static async Task<bool> QueueExistsAsync(Amazon.SQS.AmazonSQSClient sqs, string url)
    {
        try { await sqs.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["QueueArn"] }); return true; }
        catch (QueueDoesNotExistException) { return false; }
    }

    private async Task<List<string>> EventLogAsync(string stack) =>
        (await Cfn().DescribeStackEventsAsync(new DescribeStackEventsRequest { StackName = stack })).StackEvents.AsEnumerable().Reverse()
            .Select(e => $"{e.LogicalResourceId}:{e.ResourceStatus.Value}").ToList();

    // ---- secrets ----

    [Fact]
    public async Task A_no_echo_parameter_is_never_stored_or_returned_in_plain()
    {
        const string secret = "hunter2-unique-value-7731";
        var template = Template(new JsonObject { ["S"] = Res("AWS::SecretsManager::Secret", new JsonObject { ["SecretString"] = Ref("Pwd") }) },
            new JsonObject { ["Pwd"] = new JsonObject { ["Type"] = "String", ["NoEcho"] = true } },
            new JsonObject { ["Echo"] = new JsonObject { ["Value"] = Ref("Pwd") }, ["Where"] = new JsonObject { ["Value"] = Ref("S") } });
        var stack = await CreateAsync("noecho", template, null, ("Pwd", secret));
        Assert.Equal("****", stack.Parameters.Single().ParameterValue);
        Assert.Equal("****", stack.Outputs.Single(o => o.OutputKey == "Echo").OutputValue);
        Assert.Equal(secret, (await Secrets().GetSecretValueAsync(new GetSecretValueRequest { SecretId = stack.Outputs.Single(o => o.OutputKey == "Where").OutputValue })).SecretString);

        var cfn = Cfn();
        var created = await cfn.CreateChangeSetAsync(new CreateChangeSetRequest
        {
            StackName = "noecho", ChangeSetName = "cs", TemplateBody = template, Parameters = [new Parameter { ParameterKey = "Pwd", ParameterValue = secret }],
        });
        var described = await cfn.DescribeChangeSetAsync(new DescribeChangeSetRequest { ChangeSetName = created.Id });
        Assert.Equal("****", described.Parameters.Single().ParameterValue);

        var everything = string.Join("\n", (await cfn.DescribeStackEventsAsync(new DescribeStackEventsRequest { StackName = "noecho" })).StackEvents.Select(e => e.ResourceStatusReason + e.PhysicalResourceId))
            + (await cfn.GetTemplateAsync(new GetTemplateRequest { StackName = "noecho" })).TemplateBody;
        Assert.DoesNotContain(secret, everything);

        var raw = System.Text.Encoding.UTF8.GetBytes(secret);
        foreach (var file in Directory.EnumerateFiles(Engine.Folder, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".lock", StringComparison.Ordinal)))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            Assert.False(memory.ToArray().AsSpan().IndexOf(raw) >= 0, $"{Path.GetFileName(file)} holds the NoEcho value in plain.");
        }
    }

    // ---- capabilities, policy, protection ----

    [Fact]
    public async Task Capabilities_are_required_for_identity_resources()
    {
        var template = Template(new JsonObject { ["R"] = Res("AWS::IAM::Role", new JsonObject { ["AssumeRolePolicyDocument"] = JsonNode.Parse("""{"Version":"2012-10-17","Statement":[]}""") }) });
        var cfn = Cfn();
        var error = await Assert.ThrowsAsync<InsufficientCapabilitiesException>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "caps", TemplateBody = template }));
        Assert.Contains("CAPABILITY_IAM", error.Message);
        Assert.Empty((await cfn.ListStacksAsync(new ListStacksRequest())).StackSummaries ?? []);
        await cfn.CreateStackAsync(new CreateStackRequest { StackName = "caps", TemplateBody = template, Capabilities = ["CAPABILITY_IAM"] });
        await WaitAsync("caps", "CREATE_COMPLETE");
        var named = Template(new JsonObject { ["R"] = Res("AWS::IAM::Role", new JsonObject { ["RoleName"] = "named-role", ["AssumeRolePolicyDocument"] = JsonNode.Parse("""{"Version":"2012-10-17","Statement":[]}""") }) });
        await Assert.ThrowsAsync<InsufficientCapabilitiesException>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "caps2", TemplateBody = named, Capabilities = ["CAPABILITY_IAM"] }));
        await Assert.ThrowsAnyAsync<Exception>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "caps3", TemplateBody = template, Capabilities = ["CAPABILITY_NOPE"] }));
    }

    [Fact]
    public async Task A_stack_policy_blocks_a_replacement_unless_the_update_overrides_it()
    {
        await CreateAsync("pol", Template(new JsonObject { ["Q"] = Queue("pol-one") }));
        var first = await PhysicalAsync("pol", "Q");
        var cfn = Cfn();
        await cfn.SetStackPolicyAsync(new SetStackPolicyRequest
        {
            StackName = "pol",
            StackPolicyBody = """{"Statement":[{"Effect":"Allow","Action":"Update:Modify","Principal":"*","Resource":"*"},{"Effect":"Deny","Action":"Update:Replace","Principal":"*","Resource":"LogicalResourceId/Q"}]}""",
        });
        Assert.Contains("Update:Replace", (await cfn.GetStackPolicyAsync(new GetStackPolicyRequest { StackName = "pol" })).StackPolicyBody);
        var stack = await UpdateAsync("pol", Template(new JsonObject { ["Q"] = Queue("pol-two") }), "UPDATE_ROLLBACK_COMPLETE");
        Assert.Contains((await Cfn().DescribeStackEventsAsync(new DescribeStackEventsRequest { StackName = "pol" })).StackEvents, e => (e.ResourceStatusReason ?? "").Contains("stack policy", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Q", stack.StackStatusReason);
        Assert.Equal(first, await PhysicalAsync("pol", "Q"));
        Assert.True(await QueueExistsAsync(Sqs(), first));

        await cfn.UpdateStackAsync(new UpdateStackRequest
        {
            StackName = "pol", TemplateBody = Template(new JsonObject { ["Q"] = Queue("pol-two") }),
            StackPolicyDuringUpdateBody = """{"Statement":[{"Effect":"Allow","Action":"Update:*","Principal":"*","Resource":"*"}]}""",
        });
        await WaitAsync("pol", "UPDATE_COMPLETE");
        Assert.NotEqual(first, await PhysicalAsync("pol", "Q"));
    }

    [Fact]
    public async Task Termination_protection_blocks_deletion()
    {
        await CreateAsync("prot", Template(new JsonObject { ["Q"] = Queue() }));
        var cfn = Cfn();
        await cfn.UpdateTerminationProtectionAsync(new UpdateTerminationProtectionRequest { StackName = "prot", EnableTerminationProtection = true });
        Assert.True((await cfn.DescribeStacksAsync(new DescribeStacksRequest { StackName = "prot" })).Stacks.Single().EnableTerminationProtection);
        var error = await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.DeleteStackAsync(new DeleteStackRequest { StackName = "prot" }));
        Assert.Contains("TerminationProtection", error.Message);
        await cfn.UpdateTerminationProtectionAsync(new UpdateTerminationProtectionRequest { StackName = "prot", EnableTerminationProtection = false });
        await DeleteAsync("prot");
    }

    // ---- exports ----

    [Fact]
    public async Task Exports_cannot_be_removed_or_deleted_while_another_stack_imports_them()
    {
        var exporter = Template(new JsonObject { ["Q"] = Queue() }, outputs: new JsonObject { ["Url"] = new JsonObject { ["Value"] = Ref("Q"), ["Export"] = new JsonObject { ["Name"] = "shared-url" } } });
        await CreateAsync("exp", exporter);
        var importer = Template(new JsonObject { ["P"] = Res("AWS::SSM::Parameter", new JsonObject { ["Type"] = "String", ["Value"] = new JsonObject { ["Fn::ImportValue"] = "shared-url" } }) });
        await CreateAsync("imp", importer);
        var cfn = Cfn();
        Assert.Equal("imp", (await cfn.ListImportsAsync(new ListImportsRequest { ExportName = "shared-url" })).Imports.Single());
        var error = await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.DeleteStackAsync(new DeleteStackRequest { StackName = "exp" }));
        Assert.Contains("in use", error.Message);
        var withoutExport = Template(new JsonObject { ["Q"] = Queue("changed-name") }, outputs: new JsonObject { ["Url"] = new JsonObject { ["Value"] = Ref("Q") } });
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.UpdateStackAsync(new UpdateStackRequest { StackName = "exp", TemplateBody = withoutExport }));
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.CreateStackAsync(new CreateStackRequest
        {
            StackName = "dup", TemplateBody = Template(new JsonObject { ["Q"] = Queue() }, outputs: new JsonObject { ["Url"] = new JsonObject { ["Value"] = Ref("Q"), ["Export"] = new JsonObject { ["Name"] = "shared-url" } } }),
        }));
        await DeleteAsync("imp");
        await DeleteAsync("exp");
    }

    // ---- rollback ----

    [Fact]
    public async Task A_failed_create_rolls_back_in_reverse_order()
    {
        var template = Template(new JsonObject
        {
            ["A"] = Queue(), ["B"] = Res("AWS::SQS::Queue", null, ("DependsOn", "A")),
            ["C"] = BadBucket().WithDependsOn("B"),
        });
        var stack = await CreateAsync("fail", template, "ROLLBACK_COMPLETE");
        Assert.Contains("C", stack.StackStatusReason);
        var log = await EventLogAsync("fail");
        Assert.True(log.IndexOf("B:DELETE_IN_PROGRESS") < log.IndexOf("A:DELETE_IN_PROGRESS"), string.Join(", ", log));
        Assert.Contains("C:CREATE_FAILED", log);
        Assert.Empty((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls ?? []);
        await DeleteAsync("fail");
    }

    [Fact]
    public async Task Rollback_can_be_turned_off_or_made_to_delete_the_stack()
    {
        var template = Template(new JsonObject { ["A"] = Queue(), ["C"] = BadBucket() });
        var cfn = Cfn();
        await cfn.CreateStackAsync(new CreateStackRequest { StackName = "keep", TemplateBody = template, DisableRollback = true });
        var kept = await WaitAsync("keep", "CREATE_FAILED");
        Assert.Contains("C", kept.StackStatusReason);
        Assert.Single((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls);
        await DeleteAsync("keep");
        Assert.Empty((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls ?? []);
        await cfn.CreateStackAsync(new CreateStackRequest { StackName = "gone", TemplateBody = template, OnFailure = OnFailure.DELETE });
        await WaitAsync("gone", "DELETE_COMPLETE");
    }

    [Fact]
    public async Task A_failed_update_restores_the_earlier_state()
    {
        await CreateAsync("up", Template(new JsonObject { ["Q"] = Queue("up-q", 30) }));
        var queue = await PhysicalAsync("up", "Q");
        var stack = await UpdateAsync("up", Template(new JsonObject { ["Q"] = Queue("up-q", 80), ["Bad"] = BadBucket() }), "UPDATE_ROLLBACK_COMPLETE");
        Assert.Contains("Bad", stack.StackStatusReason);
        Assert.Equal("30", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = queue, AttributeNames = ["VisibilityTimeout"] })).Attributes["VisibilityTimeout"]);
        Assert.Single((await Cfn().ListStackResourcesAsync(new ListStackResourcesRequest { StackName = "up" })).StackResourceSummaries);
        await UpdateAsync("up", Template(new JsonObject { ["Q"] = Queue("up-q", 55) }));
    }

    [Fact]
    public async Task A_rollback_that_fails_can_be_continued_while_skipping_the_resource_that_cannot_be_restored()
    {
        await CreateAsync("cont", Template(new JsonObject { ["Q"] = Queue("cont-q", 30) }));
        var queue = await PhysicalAsync("cont", "Q");
        var once = 0;
        CloudFormationService.BeforeResource = async (stack, logical, cancel) =>
        {
            if (stack == "cont" && logical == "Bad" && Interlocked.Increment(ref once) == 1) await Sqs().DeleteQueueAsync(new DeleteQueueRequest { QueueUrl = queue }, cancel);
        };
        await Cfn().UpdateStackAsync(new UpdateStackRequest { StackName = "cont", TemplateBody = Template(new JsonObject { ["Q"] = Queue("cont-q", 80), ["Bad"] = BadBucket().WithDependsOn("Q") }) });
        var failed = await WaitAsync("cont", "UPDATE_ROLLBACK_FAILED");
        Assert.Contains("Q", failed.StackStatusReason);
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => Cfn().ContinueUpdateRollbackAsync(new ContinueUpdateRollbackRequest { StackName = "cont", ResourcesToSkip = ["NotThere"] }));
        await Cfn().ContinueUpdateRollbackAsync(new ContinueUpdateRollbackRequest { StackName = "cont", ResourcesToSkip = ["Q"] });
        await WaitAsync("cont", "UPDATE_ROLLBACK_COMPLETE");
    }

    [Fact]
    public async Task An_update_in_progress_can_be_cancelled()
    {
        await CreateAsync("can", Template(new JsonObject { ["Q"] = Queue("can-q", 30), ["Second"] = Res("AWS::SQS::Queue", new JsonObject { ["QueueName"] = "can-second" }, ("DependsOn", "Q")) }));
        var release = new TaskCompletionSource();
        var held = new TaskCompletionSource();
        CloudFormationService.BeforeResource = async (stack, logical, cancel) =>
        {
            if (stack == "can" && logical == "Q") { held.TrySetResult(); await release.Task.WaitAsync(cancel); }
        };
        await Cfn().UpdateStackAsync(new UpdateStackRequest { StackName = "can", TemplateBody = Template(new JsonObject { ["Q"] = Queue("can-q", 70), ["Second"] = Res("AWS::SQS::Queue", new JsonObject { ["QueueName"] = "can-second", ["DelaySeconds"] = 3 }, ("DependsOn", "Q")) }) });
        await held.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Cfn().CancelUpdateStackAsync(new CancelUpdateStackRequest { StackName = "can" });
        release.SetResult();
        await WaitAsync("can", "UPDATE_ROLLBACK_COMPLETE");
        var url = await PhysicalAsync("can", "Q");
        Assert.Equal("30", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = url, AttributeNames = ["VisibilityTimeout"] })).Attributes["VisibilityTimeout"]);
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => Cfn().CancelUpdateStackAsync(new CancelUpdateStackRequest { StackName = "can" }));
    }

    [Fact]
    public async Task A_stack_that_runs_past_its_timeout_rolls_back()
    {
        var release = new TaskCompletionSource();
        CloudFormationService.BeforeResource = async (stack, logical, cancel) =>
        {
            if (stack == "slow" && logical == "A") { Engine.Engine.Services.Clock.Set(TimeSpan.FromMinutes(5)); await Task.Delay(1200, cancel); }
        };
        await Cfn().CreateStackAsync(new CreateStackRequest { StackName = "slow", TimeoutInMinutes = 1, TemplateBody = Template(new JsonObject { ["A"] = Queue(), ["B"] = Res("AWS::SQS::Queue", null, ("DependsOn", "A")) }) });
        var stack = await WaitAsync("slow", "ROLLBACK_COMPLETE");
        Assert.Contains("timed out", stack.StackStatusReason);
        release.SetResult();
        Engine.Engine.Services.Clock.Set(TimeSpan.Zero);
    }

    // ---- retention ----

    [Fact]
    public async Task Retain_policies_keep_the_resource_after_delete_and_after_replacement()
    {
        string Make(string name) => Template(new JsonObject { ["Q"] = Res("AWS::SQS::Queue", new JsonObject { ["QueueName"] = name }, ("DeletionPolicy", "Retain"), ("UpdateReplacePolicy", "Retain")) });
        await CreateAsync("ret", Make("ret-one"));
        var first = await PhysicalAsync("ret", "Q");
        await UpdateAsync("ret", Make("ret-two"));
        Assert.True(await QueueExistsAsync(Sqs(), first));
        var second = await PhysicalAsync("ret", "Q");
        await DeleteAsync("ret");
        Assert.True(await QueueExistsAsync(Sqs(), second));
        Assert.True(await QueueExistsAsync(Sqs(), first));

        await CreateAsync("retain-on-call", Template(new JsonObject { ["Q"] = Queue("retained-by-call") }));
        var url = await PhysicalAsync("retain-on-call", "Q");
        await Cfn().DeleteStackAsync(new DeleteStackRequest { StackName = "retain-on-call", RetainResources = ["Q"] });
        await WaitAsync("retain-on-call", "DELETE_COMPLETE");
        Assert.True(await QueueExistsAsync(Sqs(), url));

        var snapshot = Template(new JsonObject { ["B"] = Res("AWS::S3::Bucket", null, ("DeletionPolicy", "Snapshot")) });
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => Cfn().CreateStackAsync(new CreateStackRequest { StackName = "snap", TemplateBody = snapshot }));
    }

    // ---- tokens and roles ----

    [Fact]
    public async Task A_repeated_client_token_does_not_create_a_second_stack()
    {
        var template = Template(new JsonObject { ["Q"] = Queue() });
        var cfn = Cfn();
        var one = await cfn.CreateStackAsync(new CreateStackRequest { StackName = "tok", TemplateBody = template, ClientRequestToken = "token-1" });
        var two = await cfn.CreateStackAsync(new CreateStackRequest { StackName = "tok", TemplateBody = template, ClientRequestToken = "token-1" });
        Assert.Equal(one.StackId, two.StackId);
        await WaitAsync("tok", "CREATE_COMPLETE");
        await Assert.ThrowsAsync<AlreadyExistsException>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "tok", TemplateBody = template, ClientRequestToken = "token-2" }));
        Assert.Single((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls);
    }

    [Fact]
    public async Task A_service_role_limits_what_the_stack_can_do()
    {
        var iam = Iam();
        await iam.CreateRoleAsync(new CreateRoleRequest
        {
            RoleName = "cfn-service", AssumeRolePolicyDocument = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"cloudformation.amazonaws.com"},"Action":"sts:AssumeRole"}]}""",
        });
        await iam.PutRolePolicyAsync(new PutRolePolicyRequest
        {
            RoleName = "cfn-service", PolicyName = "queues-only", PolicyDocument = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"sqs:*","Resource":"*"}]}""",
        });
        var roleArn = (await iam.GetRoleAsync(new GetRoleRequest { RoleName = "cfn-service" })).Role.Arn;
        var cfn = Cfn();
        await cfn.CreateStackAsync(new CreateStackRequest { StackName = "roled", RoleARN = roleArn, TemplateBody = Template(new JsonObject { ["Q"] = Queue() }) });
        await WaitAsync("roled", "CREATE_COMPLETE");
        await cfn.CreateStackAsync(new CreateStackRequest { StackName = "roled2", RoleARN = roleArn, TemplateBody = Template(new JsonObject { ["Q"] = Queue(), ["B"] = Res("AWS::S3::Bucket", new JsonObject { ["BucketName"] = "service-role-bucket" }) }) });
        var stack = await WaitAsync("roled2", "ROLLBACK_COMPLETE");
        Assert.Contains("B", stack.StackStatusReason);
        await Assert.ThrowsAsync<AmazonCloudFormationException>(() => cfn.CreateStackAsync(new CreateStackRequest { StackName = "roled3", RoleARN = "arn:aws:iam::000000000000:role/missing", TemplateBody = Template(new JsonObject { ["Q"] = Queue() }) }));
        await DeleteAsync("roled");
    }

    // ---- concurrency ----

    [Fact]
    public async Task At_most_four_resources_are_provisioned_at_the_same_time()
    {
        var current = 0;
        var peak = 0;
        CloudFormationService.BeforeResource = async (stack, _, cancel) =>
        {
            if (stack != "wide") return;
            var now = Interlocked.Increment(ref current);
            lock (this) peak = Math.Max(peak, now);
            await Task.Delay(120, cancel);
            Interlocked.Decrement(ref current);
        };
        var resources = new JsonObject();
        for (var i = 0; i < 12; i++) resources["Q" + i] = Queue();
        await CreateAsync("wide", Template(resources));
        Assert.InRange(peak, 2, 4);
    }

    // ---- dynamic references ----

    [Fact]
    public async Task Dynamic_references_resolve_from_parameters_and_secrets_without_being_stored()
    {
        await Ssm().PutParameterAsync(new Amazon.SimpleSystemsManagement.Model.PutParameterRequest { Name = "/dyn/source", Type = Amazon.SimpleSystemsManagement.ParameterType.String, Value = "from-ssm" });
        await Secrets().CreateSecretAsync(new CreateSecretRequest { Name = "dyn/secret", SecretString = """{"user":"alice","pass":"dyn-secret-value-9981"}""" });
        var template = Template(new JsonObject
        {
            ["A"] = Res("AWS::SSM::Parameter", new JsonObject { ["Type"] = "String", ["Value"] = "{{resolve:ssm:/dyn/source}}" }),
            ["B"] = Res("AWS::SSM::Parameter", new JsonObject { ["Type"] = "String", ["Value"] = "{{resolve:secretsmanager:dyn/secret:SecretString:pass}}" }),
        });
        var stack = await CreateAsync("dyn", template);
        Assert.Equal("from-ssm", (await Ssm().GetParameterAsync(new Amazon.SimpleSystemsManagement.Model.GetParameterRequest { Name = await PhysicalAsync("dyn", "A") })).Parameter.Value);
        Assert.Equal("dyn-secret-value-9981", (await Ssm().GetParameterAsync(new Amazon.SimpleSystemsManagement.Model.GetParameterRequest { Name = await PhysicalAsync("dyn", "B") })).Parameter.Value);
        Assert.DoesNotContain("dyn-secret-value-9981", (await Cfn().GetTemplateAsync(new GetTemplateRequest { StackName = "dyn" })).TemplateBody);
        var raw = System.Text.Encoding.UTF8.GetBytes("dyn-secret-value-9981");
        foreach (var file in Directory.EnumerateFiles(Engine.Folder, "cloudformation*", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(Engine.Folder, "*cloudformation*", SearchOption.AllDirectories)).Distinct())
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            Assert.False(memory.ToArray().AsSpan().IndexOf(raw) >= 0, $"{Path.GetFileName(file)} holds the secret in plain.");
        }
        Assert.Equal("CREATE_COMPLETE", stack.StackStatus.Value);
        var missing = await CreateAsync("dyn-missing", Template(new JsonObject { ["A"] = Res("AWS::SSM::Parameter", new JsonObject { ["Type"] = "String", ["Value"] = "{{resolve:ssm:/nothing/here}}" }) }), "ROLLBACK_COMPLETE");
        Assert.Contains("A", missing.StackStatusReason);
    }
}

internal static class RuleTemplateExtensions
{
    public static JsonObject WithDependsOn(this JsonObject resource, string dependency)
    {
        resource["DependsOn"] = dependency;
        return resource;
    }
}
