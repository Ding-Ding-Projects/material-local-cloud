using System.Text.Json.Nodes;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.CloudWatchLogs.Model;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.IdentityManagement.Model;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Amazon.S3.Model;
using Amazon.SecretsManager.Model;
using Amazon.SimpleNotificationService.Model;
using Amazon.SimpleSystemsManagement.Model;
using Amazon.SQS.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Each resource type is deployed, changed in place, replaced, drifted and removed, and the official client reads the result back.</summary>
public sealed class CloudFormationProviderTests : CloudFormationTestBase
{
    private const string Trust = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"Service":"ec2.amazonaws.com"},"Action":"sts:AssumeRole"}]}""";

    private async Task<List<ResourceDriftEntry>> DriftAsync(string stack)
    {
        var cfn = Cfn();
        var id = (await cfn.DetectStackDriftAsync(new DetectStackDriftRequest { StackName = stack })).StackDriftDetectionId;
        var status = await cfn.DescribeStackDriftDetectionStatusAsync(new DescribeStackDriftDetectionStatusRequest { StackDriftDetectionId = id });
        var rows = (await cfn.DescribeStackResourceDriftsAsync(new DescribeStackResourceDriftsRequest { StackName = stack })).StackResourceDrifts;
        return rows.Select(r => new ResourceDriftEntry(r.LogicalResourceId, r.StackResourceDriftStatus.Value, (r.PropertyDifferences ?? []).Select(p => p.PropertyPath).ToList(), status.StackDriftStatus.Value)).ToList();
    }

    private sealed record ResourceDriftEntry(string Logical, string Status, List<string> Paths, string Stack);

    [Fact]
    public async Task Roles_and_instance_profiles_cover_the_whole_cycle()
    {
        JsonObject Role(string? name, string description) => Res("AWS::IAM::Role", new JsonObject
        {
            ["AssumeRolePolicyDocument"] = JsonNode.Parse(Trust), ["Description"] = description,
            ["Policies"] = new JsonArray(new JsonObject { ["PolicyName"] = "inline", ["PolicyDocument"] = JsonNode.Parse("""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"s3:ListAllMyBuckets","Resource":"*"}]}""") }),
        }.WithName("RoleName", name));
        string Make(string? name, string description) => Template(new JsonObject
        {
            ["R"] = Role(name, description),
            ["P"] = Res("AWS::IAM::InstanceProfile", new JsonObject { ["Roles"] = new JsonArray(Ref("R")) }),
        });

        await CreateAsync("iam1", Make("cf-role-a", "first"));
        var iam = Iam();
        Assert.Equal("first", (await iam.GetRoleAsync(new GetRoleRequest { RoleName = "cf-role-a" })).Role.Description);
        var profile = await PhysicalAsync("iam1", "P");
        Assert.Equal("cf-role-a", (await iam.GetInstanceProfileAsync(new GetInstanceProfileRequest { InstanceProfileName = profile })).InstanceProfile.Roles.Single().RoleName);
        Assert.Equal(["inline"], (await iam.ListRolePoliciesAsync(new ListRolePoliciesRequest { RoleName = "cf-role-a" })).PolicyNames);

        await UpdateAsync("iam1", Make("cf-role-a", "second"));
        Assert.Equal("second", (await iam.GetRoleAsync(new GetRoleRequest { RoleName = "cf-role-a" })).Role.Description);

        await iam.UpdateRoleAsync(new UpdateRoleRequest { RoleName = "cf-role-a", Description = "tampered" });
        var drift = await DriftAsync("iam1");
        var role = Assert.Single(drift, d => d.Logical == "R");
        Assert.Equal("MODIFIED", role.Status);
        Assert.Contains("/Description", role.Paths);
        Assert.Equal("DRIFTED", role.Stack);

        await UpdateAsync("iam1", Make("cf-role-b", "second"), "UPDATE_COMPLETE");
        await Assert.ThrowsAnyAsync<Exception>(() => iam.GetRoleAsync(new GetRoleRequest { RoleName = "cf-role-a" }));
        Assert.Equal("cf-role-b", (await iam.GetInstanceProfileAsync(new GetInstanceProfileRequest { InstanceProfileName = await PhysicalAsync("iam1", "P") })).InstanceProfile.Roles.Single().RoleName);

        await DeleteAsync("iam1");
        await Assert.ThrowsAnyAsync<Exception>(() => iam.GetRoleAsync(new GetRoleRequest { RoleName = "cf-role-b" }));
        await Assert.ThrowsAnyAsync<Exception>(() => iam.GetInstanceProfileAsync(new GetInstanceProfileRequest { InstanceProfileName = profile }));
    }

    [Fact]
    public async Task Buckets_and_bucket_policies_cover_the_whole_cycle()
    {
        string Make(string name, string versioning) => Template(new JsonObject
        {
            ["B"] = Res("AWS::S3::Bucket", new JsonObject { ["BucketName"] = name, ["VersioningConfiguration"] = new JsonObject { ["Status"] = versioning } }),
            ["Policy"] = Res("AWS::S3::BucketPolicy", new JsonObject
            {
                ["Bucket"] = Ref("B"),
                ["PolicyDocument"] = new JsonObject
                {
                    ["Version"] = "2012-10-17",
                    ["Statement"] = new JsonArray(new JsonObject { ["Effect"] = "Deny", ["Principal"] = "*", ["Action"] = "s3:DeleteObject", ["Resource"] = new JsonObject { ["Fn::Sub"] = "arn:aws:s3:::${B}/*" } }),
                },
            }),
        });
        var s3 = S3();
        await CreateAsync("s3a", Make("cfn-bucket-one", "Enabled"));
        Assert.Equal("Enabled", (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = "cfn-bucket-one" })).VersioningConfig.Status.Value);
        Assert.Contains("s3:DeleteObject", (await s3.GetBucketPolicyAsync(new GetBucketPolicyRequest { BucketName = "cfn-bucket-one" })).Policy);

        await UpdateAsync("s3a", Make("cfn-bucket-one", "Suspended"));
        Assert.Equal("Suspended", (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = "cfn-bucket-one" })).VersioningConfig.Status.Value);

        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = "cfn-bucket-one", VersioningConfig = new S3BucketVersioningConfig { Status = Amazon.S3.VersionStatus.Enabled } });
        var drift = await DriftAsync("s3a");
        Assert.Equal("MODIFIED", Assert.Single(drift, d => d.Logical == "B").Status);

        await UpdateAsync("s3a", Make("cfn-bucket-two", "Enabled"));
        await Assert.ThrowsAnyAsync<Exception>(() => s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = "cfn-bucket-one" }));
        Assert.Contains("s3:DeleteObject", (await s3.GetBucketPolicyAsync(new GetBucketPolicyRequest { BucketName = "cfn-bucket-two" })).Policy);

        await s3.DeleteBucketAsync(new DeleteBucketRequest { BucketName = "cfn-bucket-two" });
        var gone = await DriftAsync("s3a");
        Assert.Equal("DELETED", Assert.Single(gone, d => d.Logical == "B").Status);
        await DeleteAsync("s3a");
    }

    [Fact]
    public async Task Queues_and_topics_with_a_subscription_cover_the_whole_cycle()
    {
        string Make(string topic, string display, int visibility) => Template(new JsonObject
        {
            ["Q"] = Queue("cfn-q", visibility),
            ["QPolicy"] = Res("AWS::SQS::QueuePolicy", new JsonObject
            {
                ["Queues"] = new JsonArray(Ref("Q")),
                ["PolicyDocument"] = new JsonObject
                {
                    ["Version"] = "2012-10-17",
                    ["Statement"] = new JsonArray(new JsonObject
                    {
                        ["Effect"] = "Allow", ["Principal"] = new JsonObject { ["Service"] = "sns.amazonaws.com" }, ["Action"] = "sqs:SendMessage", ["Resource"] = GetAtt("Q", "Arn"),
                        ["Condition"] = new JsonObject { ["ArnEquals"] = new JsonObject { ["aws:SourceArn"] = Ref("T") } },
                    }),
                },
            }),
            ["T"] = Res("AWS::SNS::Topic", new JsonObject { ["TopicName"] = topic, ["DisplayName"] = display }),
            ["S"] = Res("AWS::SNS::Subscription", new JsonObject { ["TopicArn"] = Ref("T"), ["Protocol"] = "sqs", ["Endpoint"] = GetAtt("Q", "Arn"), ["RawMessageDelivery"] = "true" }),
        });
        await CreateAsync("fan", Make("cfn-topic-a", "one", 30));
        var sns = Sns();
        var topicArn = await PhysicalAsync("fan", "T");
        var queueUrl = await PhysicalAsync("fan", "Q");
        Assert.Single((await sns.ListSubscriptionsByTopicAsync(new ListSubscriptionsByTopicRequest { TopicArn = topicArn })).Subscriptions);
        await sns.PublishAsync(new PublishRequest { TopicArn = topicArn, Message = "through the stack" });
        var received = await Sqs().ReceiveMessageAsync(new ReceiveMessageRequest { QueueUrl = queueUrl, WaitTimeSeconds = 5 });
        Assert.Equal("through the stack", received.Messages.Single().Body);

        await UpdateAsync("fan", Make("cfn-topic-a", "two", 60));
        Assert.Equal("two", (await sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = topicArn })).Attributes["DisplayName"]);
        Assert.Equal("60", (await Sqs().GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = queueUrl, AttributeNames = ["VisibilityTimeout"] })).Attributes["VisibilityTimeout"]);

        await UpdateAsync("fan", Make("cfn-topic-b", "two", 60));
        var replaced = await PhysicalAsync("fan", "T");
        Assert.NotEqual(topicArn, replaced);
        await Assert.ThrowsAnyAsync<Exception>(() => sns.GetTopicAttributesAsync(new GetTopicAttributesRequest { TopicArn = topicArn }));
        Assert.Single((await sns.ListSubscriptionsByTopicAsync(new ListSubscriptionsByTopicRequest { TopicArn = replaced })).Subscriptions);

        await DeleteAsync("fan");
        Assert.Empty((await sns.ListTopicsAsync(new ListTopicsRequest())).Topics ?? []);
        Assert.Empty((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls ?? []);
    }

    [Fact]
    public async Task Tables_cover_the_whole_cycle()
    {
        string Make(string? name, long reads) => Template(new JsonObject
        {
            ["Table"] = Res("AWS::DynamoDB::Table", new JsonObject
            {
                ["AttributeDefinitions"] = new JsonArray(new JsonObject { ["AttributeName"] = "id", ["AttributeType"] = "S" }),
                ["KeySchema"] = new JsonArray(new JsonObject { ["AttributeName"] = "id", ["KeyType"] = "HASH" }),
                ["ProvisionedThroughput"] = new JsonObject { ["ReadCapacityUnits"] = reads, ["WriteCapacityUnits"] = 5 },
            }.WithName("TableName", name)),
        });
        var db = new AmazonDynamoDBClient(Engine.Root, Engine.Configure(new AmazonDynamoDBConfig()));
        await CreateAsync("tbl", Make("cfn-table-a", 5));
        await db.PutItemAsync("cfn-table-a", new() { ["id"] = new AttributeValue("x") });
        Assert.Equal(5, (await db.DescribeTableAsync("cfn-table-a")).Table.ProvisionedThroughput.ReadCapacityUnits);

        await UpdateAsync("tbl", Make("cfn-table-a", 9));
        Assert.Equal(9, (await db.DescribeTableAsync("cfn-table-a")).Table.ProvisionedThroughput.ReadCapacityUnits);

        await db.UpdateTableAsync(new UpdateTableRequest { TableName = "cfn-table-a", ProvisionedThroughput = new ProvisionedThroughput(11, 5) });
        Assert.Equal("MODIFIED", Assert.Single(await DriftAsync("tbl"), d => d.Logical == "Table").Status);

        await UpdateAsync("tbl", Make("cfn-table-b", 9));
        await Assert.ThrowsAnyAsync<Exception>(() => db.DescribeTableAsync("cfn-table-a"));
        Assert.Equal(TableStatus.ACTIVE, (await db.DescribeTableAsync("cfn-table-b")).Table.TableStatus);
        await DeleteAsync("tbl");
        await Assert.ThrowsAnyAsync<Exception>(() => db.DescribeTableAsync("cfn-table-b"));
    }

    [Fact]
    public async Task Keys_secrets_and_parameters_cover_the_whole_cycle()
    {
        string Make(bool rotation, string secret, string parameter, string secretName, string parameterName) => Template(new JsonObject
        {
            ["Key"] = Res("AWS::KMS::Key", new JsonObject { ["Description"] = "managed key", ["Enabled"] = true, ["EnableKeyRotation"] = rotation }),
            ["Alias"] = Res("AWS::KMS::Alias", new JsonObject { ["AliasName"] = "alias/cfn-key", ["TargetKeyId"] = Ref("Key") }),
            ["Secret"] = Res("AWS::SecretsManager::Secret", new JsonObject { ["Name"] = secretName, ["SecretString"] = secret, ["Description"] = "managed" }),
            ["Param"] = Res("AWS::SSM::Parameter", new JsonObject { ["Name"] = parameterName, ["Type"] = "String", ["Value"] = parameter }),
        });
        var kms = new AmazonKeyManagementServiceClient(Engine.Root, Engine.Configure(new AmazonKeyManagementServiceConfig()));
        await CreateAsync("sec", Make(true, "s1", "p1", "cfn/secret-a", "/cfn/param-a"));
        var key = await PhysicalAsync("sec", "Key");
        Assert.Equal("managed key", (await kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = key })).KeyMetadata.Description);
        Assert.True((await kms.GetKeyRotationStatusAsync(new GetKeyRotationStatusRequest { KeyId = key })).KeyRotationEnabled);
        Assert.Equal(key, (await kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = "alias/cfn-key" })).KeyMetadata.KeyId);
        Assert.Equal("s1", (await Secrets().GetSecretValueAsync(new GetSecretValueRequest { SecretId = "cfn/secret-a" })).SecretString);
        Assert.Equal("p1", (await Ssm().GetParameterAsync(new GetParameterRequest { Name = "/cfn/param-a" })).Parameter.Value);

        await UpdateAsync("sec", Make(false, "s2", "p2", "cfn/secret-a", "/cfn/param-a"));
        Assert.False((await kms.GetKeyRotationStatusAsync(new GetKeyRotationStatusRequest { KeyId = key })).KeyRotationEnabled);
        Assert.Equal("s2", (await Secrets().GetSecretValueAsync(new GetSecretValueRequest { SecretId = "cfn/secret-a" })).SecretString);
        Assert.Equal("p2", (await Ssm().GetParameterAsync(new GetParameterRequest { Name = "/cfn/param-a" })).Parameter.Value);

        await Ssm().PutParameterAsync(new PutParameterRequest { Name = "/cfn/param-a", Type = Amazon.SimpleSystemsManagement.ParameterType.String, Value = "tampered", Overwrite = true });
        await kms.DisableKeyAsync(new DisableKeyRequest { KeyId = key });
        var drift = await DriftAsync("sec");
        Assert.Equal("MODIFIED", Assert.Single(drift, d => d.Logical == "Param").Status);
        Assert.Equal("MODIFIED", Assert.Single(drift, d => d.Logical == "Key").Status);
        Assert.Equal("IN_SYNC", Assert.Single(drift, d => d.Logical == "Secret").Status);

        await UpdateAsync("sec", Make(false, "s2", "p2", "cfn/secret-b", "/cfn/param-b"));
        await Assert.ThrowsAnyAsync<Exception>(() => Ssm().GetParameterAsync(new GetParameterRequest { Name = "/cfn/param-a" }));
        await Assert.ThrowsAnyAsync<Exception>(() => Secrets().GetSecretValueAsync(new GetSecretValueRequest { SecretId = "cfn/secret-a" }));
        Assert.Equal("s2", (await Secrets().GetSecretValueAsync(new GetSecretValueRequest { SecretId = "cfn/secret-b" })).SecretString);

        await DeleteAsync("sec");
        await Assert.ThrowsAnyAsync<Exception>(() => Ssm().GetParameterAsync(new GetParameterRequest { Name = "/cfn/param-b" }));
        await Assert.ThrowsAnyAsync<Exception>(() => Secrets().GetSecretValueAsync(new GetSecretValueRequest { SecretId = "cfn/secret-b" }));
        Assert.Equal(KeyState.PendingDeletion, (await kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = key })).KeyMetadata.KeyState);
    }

    [Fact]
    public async Task Log_groups_cover_the_whole_cycle()
    {
        string Make(string name, int days) => Template(new JsonObject
        {
            ["G"] = Res("AWS::Logs::LogGroup", new JsonObject { ["LogGroupName"] = name, ["RetentionInDays"] = days }),
            ["S"] = Res("AWS::Logs::LogStream", new JsonObject { ["LogGroupName"] = Ref("G"), ["LogStreamName"] = "stream" }),
        });
        var logs = new Amazon.CloudWatchLogs.AmazonCloudWatchLogsClient(Engine.Root, Engine.Configure(new Amazon.CloudWatchLogs.AmazonCloudWatchLogsConfig()));
        await CreateAsync("lg", Make("/cfn/one", 7));
        Assert.Equal(7, (await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "/cfn/one" })).LogGroups.Single().RetentionInDays);
        Assert.Single((await logs.DescribeLogStreamsAsync(new DescribeLogStreamsRequest { LogGroupName = "/cfn/one" })).LogStreams);
        await UpdateAsync("lg", Make("/cfn/one", 14));
        Assert.Equal(14, (await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "/cfn/one" })).LogGroups.Single().RetentionInDays);
        await logs.PutRetentionPolicyAsync(new PutRetentionPolicyRequest { LogGroupName = "/cfn/one", RetentionInDays = 30 });
        Assert.Equal("MODIFIED", Assert.Single(await DriftAsync("lg"), d => d.Logical == "G").Status);
        await UpdateAsync("lg", Make("/cfn/two", 14));
        Assert.Empty((await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "/cfn/one" })).LogGroups ?? []);
        await DeleteAsync("lg");
        Assert.Empty((await logs.DescribeLogGroupsAsync(new DescribeLogGroupsRequest { LogGroupNamePrefix = "/cfn" })).LogGroups ?? []);
    }

    [Fact]
    public async Task Types_whose_service_is_not_built_fail_clearly_and_roll_back()
    {
        var template = Template(new JsonObject
        {
            ["Q"] = Queue(),
            ["F"] = Res("AWS::Lambda::Function", new JsonObject
            {
                ["Role"] = "arn:aws:iam::000000000000:role/none", ["Handler"] = "index.handler", ["Runtime"] = "python3.12", ["Code"] = new JsonObject { ["ZipFile"] = "x" },
            }),
        });
        var stack = await CreateAsync("nolambda", template, "ROLLBACK_COMPLETE");
        Assert.Contains("F", stack.StackStatusReason);
        Assert.Empty((await Sqs().ListQueuesAsync(new ListQueuesRequest())).QueueUrls ?? []);
        var events = (await Cfn().DescribeStackEventsAsync(new DescribeStackEventsRequest { StackName = "nolambda" })).StackEvents;
        Assert.Contains(events, e => e.LogicalResourceId == "F" && e.ResourceStatus.Value == "CREATE_FAILED");
    }
}

internal static class TemplateExtensions
{
    public static JsonObject WithName(this JsonObject properties, string key, string? value)
    {
        if (value is not null) properties[key] = value;
        return properties;
    }
}
