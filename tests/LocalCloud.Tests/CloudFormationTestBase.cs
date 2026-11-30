using System.Text.Json.Nodes;
using Amazon.CloudFormation;
using Amazon.CloudFormation.Model;
using Amazon.IdentityManagement;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.SecretsManager;
using Amazon.SimpleNotificationService;
using Amazon.SimpleSystemsManagement;
using Amazon.SQS;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>A running engine and the official clients for stack tests. Templates are JSON built from small helpers.</summary>
public abstract class CloudFormationTestBase : IAsyncLifetime
{
    protected EngineFixture Engine = null!;
    protected virtual IamMode Mode => IamMode.Enforce;

    public async Task InitializeAsync() => Engine = await EngineFixture.StartAsync(Mode);
    public async Task DisposeAsync()
    {
        LocalCloud.Services.CloudFormation.CloudFormationService.ResetHooks();
        await Engine.DisposeAsync();
    }

    protected AmazonCloudFormationClient Cfn(AWSCredentials? credentials = null) => new(credentials ?? Engine.Root, Engine.Configure(new AmazonCloudFormationConfig()));
    protected AmazonS3Client S3() => new(Engine.Root, Engine.Configure(new AmazonS3Config { ForcePathStyle = true }));
    protected AmazonSQSClient Sqs() => new(Engine.Root, Engine.Configure(new AmazonSQSConfig()));
    protected AmazonSimpleNotificationServiceClient Sns() => new(Engine.Root, Engine.Configure(new AmazonSimpleNotificationServiceConfig()));
    protected AmazonSimpleSystemsManagementClient Ssm() => new(Engine.Root, Engine.Configure(new AmazonSimpleSystemsManagementConfig()));
    protected AmazonSecretsManagerClient Secrets() => new(Engine.Root, Engine.Configure(new AmazonSecretsManagerConfig()));
    protected AmazonIdentityManagementServiceClient Iam() => new(Engine.Root, Engine.Configure(new AmazonIdentityManagementServiceConfig()));

    protected static string Template(JsonObject resources, JsonObject? parameters = null, JsonObject? outputs = null, string? description = null)
    {
        var t = new JsonObject { ["AWSTemplateFormatVersion"] = "2010-09-09", ["Resources"] = resources };
        if (description is not null) t["Description"] = description;
        if (parameters is not null) t["Parameters"] = parameters;
        if (outputs is not null) t["Outputs"] = outputs;
        return t.ToJsonString();
    }

    protected static JsonObject Res(string type, JsonObject? properties = null, params (string Key, JsonNode Value)[] extra)
    {
        var r = new JsonObject { ["Type"] = type };
        if (properties is not null) r["Properties"] = properties;
        foreach (var (k, v) in extra) r[k] = v;
        return r;
    }

    protected static JsonObject Ref(string name) => new() { ["Ref"] = name };
    protected static JsonObject GetAtt(string name, string attribute) => new() { ["Fn::GetAtt"] = new JsonArray(name, attribute) };

    protected static JsonObject Queue(string? name = null, int? visibility = null)
    {
        var p = new JsonObject();
        if (name is not null) p["QueueName"] = name;
        if (visibility is not null) p["VisibilityTimeout"] = visibility;
        return Res("AWS::SQS::Queue", p);
    }

    protected async Task<Stack> WaitAsync(string stack, string status, int seconds = 30, AmazonCloudFormationClient? client = null)
    {
        var cfn = client ?? Cfn();
        var until = DateTime.UtcNow.AddSeconds(seconds);
        Stack? last = null;
        while (DateTime.UtcNow < until)
        {
            try { last = (await cfn.DescribeStacksAsync(new DescribeStacksRequest { StackName = stack })).Stacks.Single(); }
            catch (AmazonCloudFormationException) when (status == "DELETE_COMPLETE") { return new Stack { StackName = stack, StackStatus = "DELETE_COMPLETE" }; }
            if (last.StackStatus.Value == status) return last;
            if (!last.StackStatus.Value.EndsWith("IN_PROGRESS", StringComparison.Ordinal)) break;
            await Task.Delay(50);
        }
        throw new Xunit.Sdk.XunitException($"Stack {stack} ended in {last?.StackStatus} ({last?.StackStatusReason}) rather than {status}.");
    }

    protected async Task<Stack> CreateAsync(string name, string template, string? expected = "CREATE_COMPLETE", params (string, string)[] parameters)
    {
        var request = new CreateStackRequest
        {
            StackName = name, TemplateBody = template, Capabilities = ["CAPABILITY_IAM", "CAPABILITY_NAMED_IAM"],
            Parameters = parameters.Select(p => new Parameter { ParameterKey = p.Item1, ParameterValue = p.Item2 }).ToList(),
        };
        await Cfn().CreateStackAsync(request);
        return await WaitAsync(name, expected ?? "CREATE_COMPLETE");
    }

    protected async Task<Stack> UpdateAsync(string name, string template, string expected = "UPDATE_COMPLETE", params (string, string)[] parameters)
    {
        await Cfn().UpdateStackAsync(new UpdateStackRequest
        {
            StackName = name, TemplateBody = template, Capabilities = ["CAPABILITY_IAM", "CAPABILITY_NAMED_IAM"],
            Parameters = parameters.Select(p => new Parameter { ParameterKey = p.Item1, ParameterValue = p.Item2 }).ToList(),
        });
        return await WaitAsync(name, expected);
    }

    protected async Task<string> PhysicalAsync(string stack, string logical) =>
        (await Cfn().DescribeStackResourceAsync(new DescribeStackResourceRequest { StackName = stack, LogicalResourceId = logical })).StackResourceDetail.PhysicalResourceId;

    protected async Task DeleteAsync(string name)
    {
        await Cfn().DeleteStackAsync(new DeleteStackRequest { StackName = name });
        await WaitAsync(name, "DELETE_COMPLETE");
    }
}
