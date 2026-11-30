using System.Collections.Concurrent;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Runtime;
using LocalCloud.Core;

namespace LocalCloud.Tests;

/// <summary>Helpers shared by the observability tests: local users, polling and capturing targets.</summary>
internal static class ObserveSupport
{
    public static async Task<AWSCredentials> UserAsync(EngineFixture engine, string name, string? policy = null)
    {
        using var iam = new AmazonIdentityManagementServiceClient(engine.Root, engine.Configure(new AmazonIdentityManagementServiceConfig()));
        await iam.CreateUserAsync(new CreateUserRequest { UserName = name });
        if (policy is not null) await iam.PutUserPolicyAsync(new PutUserPolicyRequest { UserName = name, PolicyName = "inline", PolicyDocument = policy });
        var key = (await iam.CreateAccessKeyAsync(new CreateAccessKeyRequest { UserName = name })).AccessKey;
        return new BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey);
    }

    public static string Allow(string action, string resource = "*") =>
        $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"{{action}}","Resource":"{{resource}}"}]}""";

    public static async Task<bool> WaitAsync(Func<bool> condition, int milliseconds = 8000)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            if (condition()) return true;
            await Task.Delay(25);
        }
        return condition();
    }

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Stands in for a service that is not built yet and records what it was sent.</summary>
    public sealed class Capture
    {
        public ConcurrentQueue<TargetDispatcher.Delivery> Received { get; } = new();
        public Func<TargetDispatcher.Delivery, Exception?>? Fail { get; set; }

        public void Install(EngineFixture engine, string service) => engine.Engine.Services.Targets.Register(service, (d, _) =>
        {
            if (Fail?.Invoke(d) is { } error) throw error;
            Received.Enqueue(d);
            return Task.FromResult<string?>(null);
        });
    }
}
