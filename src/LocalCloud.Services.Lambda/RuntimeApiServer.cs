using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace LocalCloud.Services.Lambda;

/// <summary>
/// The Lambda Runtime API on a loopback port chosen by the system. Every environment gets its own
/// unguessable path prefix, so a function can only reach its own invocation.
/// </summary>
internal sealed class RuntimeApiServer : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly Func<string, ExecutionEnvironment?> _find;
    private WebApplication? _app;
    private int _port;

    public RuntimeApiServer(Func<string, ExecutionEnvironment?> find) => _find = find;

    /// <summary>The port, starting the server on first use.</summary>
    public int Port
    {
        get
        {
            lock (_gate)
            {
                if (_app is null) Start();
                return _port;
            }
        }
    }

    private void Start()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.AddServerHeader = false;
            k.Limits.MaxRequestBodySize = ExecutionEnvironment.MaxResponseBytes + 1024;
            k.Listen(IPAddress.Loopback, 0);
        });
        var app = builder.Build();
        app.Run(HandleAsync);
        app.StartAsync().GetAwaiter().GetResult();
        _port = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;
        _app = app;
    }

    private async Task HandleAsync(HttpContext http)
    {
        var parts = http.Request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        // token / 2018-06-01 / runtime / invocation / next  |  invocation / id / response|error  |  init / error
        if (parts.Length < 4 || parts[1] != "2018-06-01" || parts[2] != "runtime" || _find(parts[0]) is not { } env) { http.Response.StatusCode = 404; return; }
        var route = parts[3..];
        if (route is ["invocation", "next"] && HttpMethods.IsGet(http.Request.Method))
        {
            var invocation = await env.NextAsync(http.RequestAborted);
            if (invocation is null) { http.Abort(); return; }
            var h = http.Response.Headers;
            h["Lambda-Runtime-Aws-Request-Id"] = invocation.RequestId;
            h["Lambda-Runtime-Deadline-Ms"] = invocation.DeadlineMs.ToString(System.Globalization.CultureInfo.InvariantCulture);
            h["Lambda-Runtime-Invoked-Function-Arn"] = invocation.FunctionArn;
            h["Lambda-Runtime-Trace-Id"] = "Root=1-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4)) + "-" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)) + ";Parent=" + Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)) + ";Sampled=0";
            if (invocation.ClientContext is { } context) h["Lambda-Runtime-Client-Context"] = context;
            http.Response.ContentType = "application/json";
            await http.Response.Body.WriteAsync(invocation.Payload, http.RequestAborted);
            return;
        }
        if (route is ["invocation", var id, "response" or "error"] && HttpMethods.IsPost(http.Request.Method))
        {
            var (body, tooLarge) = await ReadAsync(http);
            env.Complete(id, body, route[2] == "error" ? http.Request.Headers["Lambda-Runtime-Function-Error-Type"].ToString() is { Length: > 0 } t ? t : "Error" : null, tooLarge);
            http.Response.StatusCode = 202;
            await http.Response.WriteAsync("{\"status\":\"OK\"}");
            return;
        }
        if (route is ["init", "error"] && HttpMethods.IsPost(http.Request.Method))
        {
            var (body, _) = await ReadAsync(http);
            env.InitError(body, http.Request.Headers["Lambda-Runtime-Function-Error-Type"].ToString());
            http.Response.StatusCode = 202;
            await http.Response.WriteAsync("{\"status\":\"OK\"}");
            return;
        }
        http.Response.StatusCode = 404;
    }

    private static async Task<(byte[] Body, bool TooLarge)> ReadAsync(HttpContext http)
    {
        using var memory = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        var tooLarge = false;
        while ((count = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
        {
            if (memory.Length + count > ExecutionEnvironment.MaxResponseBytes) { tooLarge = true; continue; }
            memory.Write(buffer, 0, count);
        }
        return (tooLarge ? [] : memory.ToArray(), tooLarge);
    }

    public async ValueTask DisposeAsync()
    {
        WebApplication? app;
        lock (_gate) { app = _app; _app = null; }
        if (app is null) return;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await app.StopAsync(limit.Token); } catch (OperationCanceledException) { }
        await app.DisposeAsync();
    }
}
