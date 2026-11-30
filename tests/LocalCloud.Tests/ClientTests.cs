using System.Diagnostics;
using LocalCloud.Client;
using Xunit;

namespace LocalCloud.Tests;

public sealed class ClientTests
{
    [Theory]
    [InlineData("http://127.0.0.1:4566", true)]
    [InlineData("http://localhost:4566", true)]
    [InlineData("http://[::1]:4566", true)]
    [InlineData("https://iam.amazonaws.com", false)]
    [InlineData("http://192.168.1.4:4566", false)]
    [InlineData("http://127.0.0.1.example.com", false)]
    [InlineData("file:///c:/x", false)]
    public void Only_local_addresses_are_accepted(string endpoint, bool ok)
    {
        Assert.Equal(ok, EngineConnection.IsLocal(endpoint));
        var connection = new EngineConnection(endpoint, "us-east-1", "000000000000", "a", "b", "c", 0);
        if (!ok) Assert.Throws<ArgumentException>(() => new EngineClient(connection));
    }

    [Fact]
    public async Task Signed_calls_work_and_errors_are_typed()
    {
        await using var engine = await EngineFixture.StartAsync();
        var key = await engine.Root.GetCredentialsAsync();
        using var client = new EngineClient(new EngineConnection(engine.Url, "us-east-1", "000000000000", key.AccessKey, key.SecretKey, engine.Engine.ControlToken, 0));
        var me = await client.QueryAsync("sts", "GetCallerIdentity", "2011-06-15");
        Assert.Equal("000000000000", me.Descendants("Account").Single().Value);
        await client.QueryAsync("iam", "CreateUser", "2010-05-08", [new("UserName", "a b".Replace(' ', '+') + "@x")]);
        var error = await Assert.ThrowsAsync<EngineException>(() => client.QueryAsync("iam", "GetUser", "2010-05-08", [new("UserName", "missing")]));
        Assert.Equal("NoSuchEntity", error.Code);
        Assert.Equal(404, error.Status);
    }

    [Fact]
    public async Task The_engine_process_starts_once_reports_and_stops()
    {
        var engine = Path.Combine(AppContext.BaseDirectory, "mlc-engine.exe");
        if (!File.Exists(engine)) engine = Directory.EnumerateFiles(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/LocalCloud.Host/bin")), "mlc-engine.exe", SearchOption.AllDirectories).First();
        var folder = Path.Combine(Path.GetTempPath(), "mlc-tests", Guid.NewGuid().ToString("N"));
        var started = await EngineProcess.StartAsync(engine, folder, ["--port", "0"]);
        Assert.Null(started.Error);
        try
        {
            Assert.True(EngineProcess.IsRunning(started.Connection!));
            var again = await EngineProcess.StartAsync(engine, folder, ["--port", "0"]);
            Assert.Equal(started.Connection!.Pid, again.Connection!.Pid);
            using var client = new EngineClient(started.Connection);
            Assert.Equal("000000000000", (await client.QueryAsync("sts", "GetCallerIdentity", "2011-06-15")).Descendants("Account").Single().Value);
        }
        finally
        {
            Assert.True(await EngineProcess.StopAsync(started.Connection!));
        }
        Assert.Null(EngineConnection.Load(folder));
        Assert.DoesNotContain(Process.GetProcesses(), p => p.Id == started.Connection!.Pid && p.ProcessName == "mlc-engine");
        Directory.Delete(folder, true);
    }
}
