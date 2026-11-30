using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Amazon.IdentityManagement;
using Amazon.IdentityManagement.Model;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.Runtime;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>What happens to function processes when the engine itself is killed, not stopped.</summary>
public sealed class LambdaIsolationTests
{
    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task Killing_the_engine_process_ends_every_function_process_it_started()
    {
        LambdaKit.Require("nodejs22.x");
        var data = Path.Combine(Path.GetTempPath(), "mlc-tests", Guid.NewGuid().ToString("N"));
        var port = FreePort();
        var dll = Path.Combine(AppContext.BaseDirectory, "mlc-engine.dll");
        Assert.True(File.Exists(dll), $"{dll} is missing, so the engine cannot be started as its own process.");
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { dll, "--data", data, "--port", port.ToString(), "--iam", "enforce" }) info.ArgumentList.Add(a);
        using var engine = Process.Start(info)!;
        _ = engine.StandardOutput.ReadToEndAsync();
        _ = engine.StandardError.ReadToEndAsync();
        var pids = new List<int>();
        try
        {
            var connection = Path.Combine(data, "connection.json");
            await LambdaKit.Eventually(() => Task.FromResult(File.Exists(connection) && new FileInfo(connection).Length > 0), "the engine to write its connection file");
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(connection));
            var credentials = new BasicAWSCredentials(doc.RootElement.GetProperty("accessKeyId").GetString(), doc.RootElement.GetProperty("secretAccessKey").GetString());
            var url = $"http://127.0.0.1:{port}";
            T Configure<T>(T c) where T : ClientConfig { c.ServiceURL = url; c.AuthenticationRegion = "us-east-1"; c.UseHttp = true; c.MaxErrorRetry = 0; return c; }
            var iam = new AmazonIdentityManagementServiceClient(credentials, Configure(new AmazonIdentityManagementServiceConfig()));
            var role = (await iam.CreateRoleAsync(new CreateRoleRequest { RoleName = "killed", AssumeRolePolicyDocument = LambdaKit.Trust })).Role;
            var lambda = new AmazonLambdaClient(credentials, Configure(new AmazonLambdaConfig { Timeout = TimeSpan.FromMinutes(1) }));
            await lambda.CreateFunctionAsync(new CreateFunctionRequest
            {
                FunctionName = "killed-fn", Runtime = Runtime.Nodejs22X, Handler = "index.handler", Role = role.Arn, Code = new FunctionCode { ZipFile = new MemoryStream(LambdaKit.Zip(("index.js", LambdaKit.NodeCode))) },
            });
            await LambdaKit.Eventually(async () => (await lambda.GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "killed-fn" })).State == State.Active, "the function to be active");
            var response = await lambda.InvokeAsync(new InvokeRequest { FunctionName = "killed-fn", Payload = """{"op":"spawn"}""" });
            using var result = JsonDocument.Parse(response.Payload.ToArray());
            pids.Add(result.RootElement.GetProperty("pid").GetInt32());
            pids.Add(result.RootElement.GetProperty("child").GetInt32());
            Assert.All(pids, p => Assert.True(LambdaKit.ProcessAlive(p)));
            engine.Kill();
            await engine.WaitForExitAsync();
            foreach (var pid in pids) Assert.True(await LambdaKit.WaitDeadAsync(pid, 20), $"process {pid} is still running after the engine was killed");
        }
        finally
        {
            if (!engine.HasExited) engine.Kill(true);
            foreach (var pid in pids) { try { using var p = Process.GetProcessById(pid); if (!p.HasExited) p.Kill(true); } catch (ArgumentException) { } }
            try { Directory.Delete(data, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
