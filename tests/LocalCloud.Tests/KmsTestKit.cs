using System.Text;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.KeyManagementService;
using Amazon.Runtime;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Shared helpers for the key, secret and parameter tests.</summary>
internal static class SecurityKit
{
    public static AmazonKeyManagementServiceClient Kms(this EngineFixture engine, AWSCredentials? credentials = null) =>
        new(credentials ?? engine.Root, engine.Configure(new AmazonKeyManagementServiceConfig()));

    public static AmazonIdentityManagementServiceClient Iam(this EngineFixture engine) =>
        new(engine.Root, engine.Configure(new AmazonIdentityManagementServiceConfig()));

    /// <summary>Creates a user and returns its credentials and ARN. A null policy leaves the user with no permissions.</summary>
    public static async Task<(AWSCredentials Credentials, string Arn)> UserAsync(this EngineFixture engine, string name, string? policy = null)
    {
        var iam = engine.Iam();
        var user = (await iam.CreateUserAsync(new CreateUserRequest { UserName = name })).User;
        if (policy is not null) await iam.PutUserPolicyAsync(new PutUserPolicyRequest { UserName = name, PolicyName = "inline", PolicyDocument = policy });
        var key = (await iam.CreateAccessKeyAsync(new CreateAccessKeyRequest { UserName = name })).AccessKey;
        return (new BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey), user.Arn);
    }

    /// <summary>
    /// Moves the engine clock forward, lets every service finish the work that came due, and puts the clock back.
    /// A client signs with real time, so the clock must be restored before the next request.
    /// </summary>
    public static void Advance(this EngineFixture engine, TimeSpan by)
    {
        var clock = engine.Engine.Services.Clock;
        clock.Set(by);
        try { foreach (var service in engine.Engine.Gateway.Services) service.GetType().GetMethod("Sweep")?.Invoke(service, null); }
        finally { clock.Set(TimeSpan.Zero); }
    }

    public static string Allow(string action, string resource = "*") =>
        $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":{{ToJson(action)}},"Resource":"{{resource}}"}]}""";

    private static string ToJson(string action) => action.Contains(',') ? "[" + string.Join(",", action.Split(',').Select(a => $"\"{a}\"")) + "]" : $"\"{action}\"";

    public static MemoryStream Stream(string text) => new(Encoding.UTF8.GetBytes(text));
    public static MemoryStream Stream(byte[] bytes) => new(bytes);

    public static async Task<string> CodeOf(Func<Task> action) => (await Assert.ThrowsAnyAsync<AmazonServiceException>(action)).ErrorCode;

    /// <summary>Fails when any marker appears in a file of the data folder, as raw bytes or as base64 text.</summary>
    public static void AssertAbsent(string folder, params byte[][] markers)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            byte[] data;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                data = copy.ToArray();
            }
            catch (IOException) { continue; }
            foreach (var marker in markers)
            {
                Assert.True(data.AsSpan().IndexOf(marker) < 0, $"A secret value appears in {Path.GetFileName(file)}.");
                Assert.True(data.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Convert.ToBase64String(marker))) < 0, $"A secret value appears as base64 in {Path.GetFileName(file)}.");
            }
        }
    }

    /// <summary>Proves the scan can see stored text, so an absent marker means something.</summary>
    public static void AssertPresent(string folder, byte[] marker)
    {
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                if (copy.ToArray().AsSpan().IndexOf(marker) >= 0) return;
            }
            catch (IOException) { }
        }
        Assert.Fail("The scan cannot see stored text.");
    }
}
