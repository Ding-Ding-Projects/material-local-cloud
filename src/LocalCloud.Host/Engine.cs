using System.Net;
using System.Reflection;
using System.Text.Json;
using LocalCloud.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LocalCloud.Host;

/// <summary>One running engine: storage, services, gateway and the local web server.</summary>
public sealed class Engine : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _loops = new();
    private readonly FileStream _lock;

    public EngineServices Services { get; }
    public Gateway Gateway { get; }
    public int Port { get; private set; }

    public Engine(EngineOptions options)
    {
        Directory.CreateDirectory(options.DataFolder);
        // Two engines on one data folder would corrupt it.
        _lock = new FileStream(Path.Combine(options.DataFolder, "engine.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        Services = new EngineServices
        {
            Stores = new StoreProvider(options.DataFolder), Blobs = new BlobStore(options.DataFolder), Clock = new EngineClock(), Options = options,
            Targets = new TargetDispatcher(), Log = new RequestLog(), Keys = new MasterKey(options.DataFolder),
        };
        var services = Discover().Select(t => (IAwsService)Activator.CreateInstance(t, Services)!).ToList();
        Gateway = new Gateway(Services, services);
        Services.Share(new InProcessCaller(Services, Gateway.Services));

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = 70 * 1024 * 1024;
            k.Limits.MaxRequestHeadersTotalSize = 64 * 1024;
            k.Listen(options.AllowLan ? IPAddress.Any : IPAddress.Loopback, options.Port);
        });
        _app = builder.Build();
        _app.Map("/_mlc", Admin);
        _app.Run(Gateway.HandleAsync);
    }

    private static IEnumerable<Type> Discover()
    {
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory, "LocalCloud.Services.*.dll").Order(StringComparer.Ordinal))
            foreach (var type in Assembly.LoadFrom(file).GetExportedTypes())
                if (typeof(IAwsService).IsAssignableFrom(type) && type is { IsAbstract: false, IsInterface: false }) yield return type;
    }

    /// <summary>Control calls for the console. They need the local control token and are never open to web pages.</summary>
    private void Admin(IApplicationBuilder app) => app.Run(async http =>
    {
        if (http.Request.Headers.Origin.Count > 0 || !http.Request.Headers["X-Mlc-Token"].ToString().Equals(ControlToken, StringComparison.Ordinal))
        {
            http.Response.StatusCode = 403;
            return;
        }
        object body = http.Request.Path.Value switch
        {
            "/health" => new { status = "running", services = Gateway.Services.Select(s => s.Name).Order().ToList(), iam = Services.Options.IamMode.ToString(), now = Services.Clock.Now },
            "/requests" => Services.Log.Recent(int.TryParse(http.Request.Query["count"], out var n) ? Math.Clamp(n, 1, 2000) : 200),
            "/stop" => Stopping(),
            _ => new { error = "unknown" },
        };
        await http.Response.WriteAsJsonAsync(body, JsonSerializerOptions.Web);
    });

    /// <summary>Raised when the console asks the engine to stop.</summary>
    public event Action? StopRequested;

    private object Stopping()
    {
        _ = Task.Run(async () => { await Task.Delay(100); StopRequested?.Invoke(); });
        return new { status = "stopping" };
    }

    public string ControlToken { get; } = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public async Task StartAsync()
    {
        await _app.StartAsync();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Port = new Uri(address).Port;
        Services.Options.Port = Port;
        foreach (var service in Gateway.Services.OfType<IBackgroundWork>()) _loops.Add(Task.Run(() => service.RunAsync(_stop.Token)));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5))) await _app.StopAsync(limit.Token);
        try { await Task.WhenAll(_loops).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException) { }
        await _app.DisposeAsync();
        foreach (var service in Gateway.Services.OfType<IDisposable>()) service.Dispose();
        Services.Stores.Dispose();
        await _lock.DisposeAsync();
        _stop.Dispose();
    }
}
