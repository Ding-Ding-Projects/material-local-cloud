using Amazon.Runtime;
using LocalCloud.Core;
using LocalCloud.Host;
using LocalCloud.Services.Iam;

namespace LocalCloud.Tests;

/// <summary>A real engine on a free port. Clients are the official SDK pointed at it with local credentials.</summary>
public sealed class EngineFixture : IAsyncDisposable
{
    public Engine Engine { get; private set; }
    public string Folder { get; }
    public AWSCredentials Root { get; private set; }

    private EngineFixture(Engine engine, string folder)
    {
        Engine = engine;
        Folder = folder;
        Root = RootOf(engine);
    }

    private static BasicAWSCredentials RootOf(Engine engine)
    {
        var (id, secret) = engine.Services.Shared<CredentialStore>()!.RootKey(engine.Services.Options.DefaultAccount);
        return new BasicAWSCredentials(id, secret);
    }

    public static async Task<EngineFixture> StartAsync(IamMode mode = IamMode.Enforce)
    {
        var folder = Path.Combine(Path.GetTempPath(), "mlc-tests", Guid.NewGuid().ToString("N"));
        var engine = new Engine(new EngineOptions { DataFolder = folder, Port = 0, IamMode = mode });
        await engine.StartAsync();
        return new EngineFixture(engine, folder);
    }

    /// <summary>Stops the engine and starts a new one on the same data.</summary>
    public async Task RestartAsync()
    {
        var mode = Engine.Services.Options.IamMode;
        await Engine.DisposeAsync();
        Engine = new Engine(new EngineOptions { DataFolder = Folder, Port = 0, IamMode = mode });
        await Engine.StartAsync();
        Root = RootOf(Engine);
    }

    public string Url => $"http://127.0.0.1:{Engine.Port}";

    public T Configure<T>(T config) where T : ClientConfig
    {
        config.ServiceURL = Url;
        config.AuthenticationRegion = "us-east-1";
        config.MaxErrorRetry = 0;
        config.UseHttp = true;
        return config;
    }

    public async ValueTask DisposeAsync()
    {
        await Engine.DisposeAsync();
        try { Directory.Delete(Folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
