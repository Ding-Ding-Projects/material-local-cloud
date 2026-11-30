using Amazon.Runtime;
using Amazon.SecretsManager;
using Amazon.SimpleSystemsManagement;

namespace LocalCloud.Tests;

/// <summary>Clients for the secret and parameter tests.</summary>
internal static class SecretsKit
{
    public static AmazonSecretsManagerClient Secrets(this EngineFixture engine, AWSCredentials? credentials = null) =>
        new(credentials ?? engine.Root, engine.Configure(new AmazonSecretsManagerConfig()));

    public static AmazonSimpleSystemsManagementClient Ssm(this EngineFixture engine, AWSCredentials? credentials = null) =>
        new(credentials ?? engine.Root, engine.Configure(new AmazonSimpleSystemsManagementConfig()));

    public static string Token() => Guid.NewGuid().ToString();
}
