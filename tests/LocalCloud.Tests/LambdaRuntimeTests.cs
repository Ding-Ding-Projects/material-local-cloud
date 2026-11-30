using System.Text;
using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Functions that run on the real Node, Python and .NET runtimes.</summary>
public sealed class LambdaRuntimeTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    public static IEnumerable<object[]> Codes() =>
    [
        ["nodejs22.x", "index.handler", "index.js", LambdaKit.NodeCode, "v22."],
        ["nodejs24.x", "index.handler", "index.js", LambdaKit.NodeCode, "v24."],
        ["python3.12", "index.handler", "index.py", LambdaKit.PythonCode, "3.12."],
        ["python3.13", "index.handler", "index.py", LambdaKit.PythonCode, "3.13."],
    ];

    [Theory]
    [MemberData(nameof(Codes))]
    public async Task A_function_runs_on_its_real_runtime(string runtime, string handler, string file, string code, string version)
    {
        var name = "run-" + runtime.Replace('.', '-');
        await _engine.CreateAsync(name, runtime, handler, LambdaKit.Zip((file, code)));
        var echo = await _engine.InvokeAsync(name, new { op = "echo", value = 42, text = "héllo" });
        Assert.Equal(42, echo.GetProperty("value").GetInt32());
        Assert.Equal("héllo", echo.GetProperty("text").GetString());
        var info = await _engine.InvokeAsync(name, new { op = "info" });
        Assert.StartsWith(version, info.GetProperty("version").GetString());
        Assert.Equal(name, info.GetProperty("name").GetString());
        Assert.Equal("$LATEST", info.GetProperty("fnVersion").GetString());
        Assert.Equal("128", info.GetProperty("memory").ToString());
        Assert.InRange(info.GetProperty("remaining").GetInt32(), 1, 10_000);
    }

    [Fact]
    public async Task A_dotnet_function_runs_on_the_real_runtime()
    {
        await _engine.CreateAsync("run-dotnet", "dotnet10", "LocalCloud.Lambda.Samples::Samples.Handlers::Info", LambdaKit.DotnetZip(), tweak: r => r.MemorySize = 256);
        var info = await _engine.InvokeAsync("run-dotnet", new { });
        Assert.Equal(10, info.GetProperty("runtime").GetInt32());
        var again = await _engine.InvokeAsync("run-dotnet", new { });
        Assert.Equal(2, again.GetProperty("n").GetInt32());
        Assert.Equal(info.GetProperty("pid").GetInt32(), again.GetProperty("pid").GetInt32());
        await _engine.Lambda().UpdateFunctionConfigurationAsync(new UpdateFunctionConfigurationRequest { FunctionName = "run-dotnet", Handler = "LocalCloud.Lambda.Samples::Samples.Handlers::Throw" });
        await LambdaKit.Eventually(async () => (await _engine.Lambda().GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "run-dotnet" })).LastUpdateStatus == LastUpdateStatus.Successful, "the update");
        var failed = await _engine.Lambda().InvokeAsync(new InvokeRequest { FunctionName = "run-dotnet", Payload = "{}" });
        Assert.Equal("Handled", failed.FunctionError);
        var body = JsonDocument.Parse(failed.Payload.ToArray()).RootElement;
        Assert.Equal("InvalidOperationException", body.GetProperty("errorType").GetString());
        Assert.Equal("boom from dotnet", body.GetProperty("errorMessage").GetString());
    }
}
