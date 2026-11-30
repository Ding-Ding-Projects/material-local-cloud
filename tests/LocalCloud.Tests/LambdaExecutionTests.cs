using System.Text;
using System.Text.Json;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>Errors, limits, reuse, isolation and logs of functions on the real runtimes.</summary>
public sealed class LambdaExecutionTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    public async Task InitializeAsync() => _engine = await EngineFixture.StartAsync();
    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private static string CodeFor(string runtime) => runtime.StartsWith("node", StringComparison.Ordinal) ? LambdaKit.NodeCode : LambdaKit.PythonCode;
    private static string FileFor(string runtime) => runtime.StartsWith("node", StringComparison.Ordinal) ? "index.js" : "index.py";

    private Task<FunctionConfiguration> Make(string name, string runtime, string? role = null, Action<CreateFunctionRequest>? tweak = null) =>
        _engine.CreateAsync(name, runtime, "index.handler", LambdaKit.Zip((FileFor(runtime), CodeFor(runtime))), role, tweak);

    private async Task WaitUpdatedAsync(string name) =>
        await LambdaKit.Eventually(async () => (await _engine.Lambda().GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = name })).LastUpdateStatus == LastUpdateStatus.Successful, "the update to finish");

    // ---------------------------------------------------------------- errors

    [Theory]
    [InlineData("nodejs22.x", "Error")]
    [InlineData("python3.12", "ValueError")]
    public async Task A_function_that_throws_reports_a_handled_error(string runtime, string type)
    {
        var name = "throws-" + runtime.Replace('.', '-');
        await Make(name, runtime);
        var response = await _engine.Lambda().InvokeAsync(new InvokeRequest { FunctionName = name, Payload = """{"op":"throw"}""" });
        Assert.Equal(200, (int)response.HttpStatusCode);
        Assert.Equal("Handled", response.FunctionError);
        var body = JsonDocument.Parse(response.Payload.ToArray()).RootElement;
        Assert.Equal(type, body.GetProperty("errorType").GetString());
        Assert.Equal("boom", body.GetProperty("errorMessage").GetString());
        var ok = await _engine.InvokeAsync(name, new { op = "echo", value = 1 });
        Assert.Equal(1, ok.GetProperty("value").GetInt32());
    }

    [Fact]
    public async Task A_missing_module_fails_initialization_with_a_clear_error()
    {
        await _engine.CreateAsync("badinit", "nodejs22.x", "nothere.handler", LambdaKit.Zip(("index.js", LambdaKit.NodeCode)));
        var response = await _engine.Lambda().InvokeAsync(new InvokeRequest { FunctionName = "badinit", Payload = "{}" });
        Assert.Equal("Unhandled", response.FunctionError);
        var body = JsonDocument.Parse(response.Payload.ToArray()).RootElement;
        Assert.Equal("Runtime.ImportModuleError", body.GetProperty("errorType").GetString());
        Assert.Contains("nothere", body.GetProperty("errorMessage").GetString());
    }

    // ---------------------------------------------------------------- timeout, memory, reuse, concurrency

    [Theory]
    [InlineData("nodejs22.x")]
    [InlineData("python3.12")]
    public async Task A_timeout_ends_the_function_and_every_process_it_started(string runtime)
    {
        var name = "timeout-" + runtime.Replace('.', '-');
        await Make(name, runtime, tweak: r => r.Timeout = 2);
        var spawned = await _engine.InvokeAsync(name, new { op = "spawn" });
        var child = spawned.GetProperty("child").GetInt32();
        var host = spawned.GetProperty("pid").GetInt32();
        Assert.True(LambdaKit.ProcessAlive(child));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var response = await _engine.Lambda().InvokeAsync(new InvokeRequest { FunctionName = name, Payload = """{"op":"sleep","ms":20000}""" });
        watch.Stop();
        Assert.Equal("Unhandled", response.FunctionError);
        Assert.Contains("Task timed out after 2.00 seconds", Encoding.UTF8.GetString(response.Payload.ToArray()));
        Assert.InRange(watch.Elapsed.TotalSeconds, 1.8, 8);
        Assert.True(await LambdaKit.WaitDeadAsync(host), "the function process is still running after the timeout");
        Assert.True(await LambdaKit.WaitDeadAsync(child), "a process the function started is still running after the timeout");
        var fresh = await _engine.InvokeAsync(name, new { op = "info" });
        Assert.NotEqual(host, fresh.GetProperty("pid").GetInt32());
        Assert.Equal(1, fresh.GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task The_memory_limit_ends_a_function_that_allocates_too_much()
    {
        await Make("memory", "nodejs22.x", tweak: r => { r.MemorySize = 128; r.Timeout = 30; });
        Assert.Equal("allocated", (await _engine.InvokeAsync("memory", new { op = "alloc", mb = 20 })).GetString());
        var response = await _engine.Lambda().InvokeAsync(new InvokeRequest { FunctionName = "memory", Payload = """{"op":"alloc","mb":900}""" });
        Assert.Equal("Unhandled", response.FunctionError);
        var body = JsonDocument.Parse(response.Payload.ToArray()).RootElement;
        Assert.Contains(body.GetProperty("errorType").GetString(), new[] { "Runtime.OutOfMemory", "Runtime.ExitError" });
        Assert.Equal(7, (await _engine.InvokeAsync("memory", new { op = "echo", value = 7 })).GetProperty("value").GetInt32());
    }

    [Theory]
    [InlineData("nodejs22.x")]
    [InlineData("python3.13")]
    public async Task A_warm_environment_is_reused_and_new_code_gets_a_new_one(string runtime)
    {
        var name = "warm-" + runtime.Replace('.', '-');
        await Make(name, runtime);
        var first = await _engine.InvokeAsync(name, new { op = "info" });
        var second = await _engine.InvokeAsync(name, new { op = "info" });
        Assert.Equal(first.GetProperty("pid").GetInt32(), second.GetProperty("pid").GetInt32());
        Assert.Equal(1, first.GetProperty("n").GetInt32());
        Assert.Equal(2, second.GetProperty("n").GetInt32());
        var changed = CodeFor(runtime) + (runtime.StartsWith("node") ? "\n// changed\n" : "\n# changed\n");
        await _engine.Lambda().UpdateFunctionCodeAsync(new UpdateFunctionCodeRequest { FunctionName = name, ZipFile = new MemoryStream(LambdaKit.Zip((FileFor(runtime), changed))) });
        await WaitUpdatedAsync(name);
        var third = await _engine.InvokeAsync(name, new { op = "info" });
        Assert.NotEqual(first.GetProperty("pid").GetInt32(), third.GetProperty("pid").GetInt32());
        Assert.Equal(1, third.GetProperty("n").GetInt32());
    }

    [Fact]
    public async Task Parallel_invocations_run_in_separate_environments_at_the_same_time()
    {
        await Make("parallel", "nodejs22.x");
        var client = _engine.Lambda();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => client.InvokeAsync(new InvokeRequest { FunctionName = "parallel", Payload = """{"op":"sleep","ms":1500}""" })));
        watch.Stop();
        Assert.All(results, r => Assert.Null(r.FunctionError));
        Assert.True(watch.Elapsed.TotalSeconds < 5.5, $"four 1.5 second calls took {watch.Elapsed.TotalSeconds:F1} seconds, so they did not overlap");
    }

    [Fact]
    public async Task Reserved_concurrency_throttles_the_second_simultaneous_call()
    {
        await Make("throttle", "nodejs22.x");
        var client = _engine.Lambda();
        await client.PutFunctionConcurrencyAsync(new PutFunctionConcurrencyRequest { FunctionName = "throttle", ReservedConcurrentExecutions = 1 });
        var slow = client.InvokeAsync(new InvokeRequest { FunctionName = "throttle", Payload = """{"op":"sleep","ms":2500}""" });
        await Task.Delay(800);
        var refused = await Assert.ThrowsAsync<TooManyRequestsException>(() => client.InvokeAsync(new InvokeRequest { FunctionName = "throttle", Payload = "{}" }));
        Assert.Equal("ReservedFunctionConcurrentInvocationLimitExceeded", refused.Reason?.Value);
        Assert.Null((await slow).FunctionError);
        var zero = await client.PutFunctionConcurrencyAsync(new PutFunctionConcurrencyRequest { FunctionName = "throttle", ReservedConcurrentExecutions = 0 });
        Assert.Equal(0, zero.ReservedConcurrentExecutions);
        await Assert.ThrowsAsync<TooManyRequestsException>(() => client.InvokeAsync(new InvokeRequest { FunctionName = "throttle", Payload = "{}" }));
    }

    // ---------------------------------------------------------------- logs

    [Theory]
    [InlineData("nodejs22.x")]
    [InlineData("python3.12")]
    public async Task The_log_tail_and_the_log_group_hold_what_the_function_printed(string runtime)
    {
        var name = "logs-" + runtime.Replace('.', '-');
        await Make(name, runtime);
        var response = await _engine.Lambda().InvokeAsync(new InvokeRequest { FunctionName = name, LogType = LogType.Tail, Payload = """{"op":"log","text":"marker-77"}""" });
        var tail = Encoding.UTF8.GetString(Convert.FromBase64String(response.LogResult));
        Assert.Contains("START RequestId:", tail);
        Assert.Contains("hello-log marker-77", tail);
        Assert.Contains("REPORT RequestId:", tail);
        Assert.Contains("Max Memory Used:", tail);
        Assert.Contains("Init Duration:", tail);
        var lines = await _engine.WaitForLogAsync(name, l => l.Any(x => x.Contains("hello-log marker-77")), "the output in the log group");
        Assert.Contains(lines, l => l.StartsWith("END RequestId:"));
    }

    // ---------------------------------------------------------------- environment secrecy

    [Fact]
    public async Task Environment_variables_are_sealed_at_rest_and_the_host_environment_never_reaches_a_function()
    {
        const string value = "plaintext-marker-5f1c9e";
        await Make("envs", "nodejs22.x", tweak: r => r.Environment = new Amazon.Lambda.Model.Environment { Variables = new Dictionary<string, string> { ["MY_SETTING"] = value } });
        var config = await _engine.Lambda().GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "envs" });
        Assert.Equal(value, config.Environment.Variables["MY_SETTING"]);
        Assert.Equal(value, (await _engine.InvokeAsync("envs", new { op = "env", name = "MY_SETTING" })).GetString());
        var info = await _engine.InvokeAsync("envs", new { op = "info" });
        var keys = info.GetProperty("env").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.DoesNotContain(LambdaKit.HostSecretName, keys, StringComparer.OrdinalIgnoreCase);
        foreach (var leaked in new[] { "USERNAME", "COMPUTERNAME", "USERDOMAIN", "APPDATA", "LOCALAPPDATA", "ProgramFiles", "OneDrive", "NUGET_PACKAGES", "DOTNET_ROOT" })
            Assert.DoesNotContain(leaked, keys, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(JsonValueKind.Null, (await _engine.InvokeAsync("envs", new { op = "env", name = LambdaKit.HostSecretName })).ValueKind);
        Assert.NotEqual(System.Environment.CurrentDirectory, info.GetProperty("cwd").GetString(), StringComparer.OrdinalIgnoreCase);
        // No file the engine keeps outside the running environments holds the value.
        var needle = Encoding.UTF8.GetBytes(value);
        foreach (var file in Directory.EnumerateFiles(_engine.Folder, "*", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.Combine("lambda", "env")) || file.Contains(Path.Combine("lambda", "code"))) continue;
            byte[] bytes;
            try { using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); bytes = new byte[stream.Length]; stream.ReadExactly(bytes); }
            catch (IOException) { continue; }
            Assert.True(bytes.AsSpan().IndexOf(needle) < 0, $"{file} holds the environment variable in the clear");
        }
    }

    [Fact]
    public async Task Environment_variables_survive_a_restart_still_sealed()
    {
        await Make("envrestart", "nodejs22.x", tweak: r => r.Environment = new Amazon.Lambda.Model.Environment { Variables = new Dictionary<string, string> { ["KEEP"] = "kept-value" } });
        Assert.Equal("kept-value", (await _engine.InvokeAsync("envrestart", new { op = "env", name = "KEEP" })).GetString());
        await _engine.RestartAsync();
        Assert.Equal("kept-value", (await _engine.InvokeAsync("envrestart", new { op = "env", name = "KEEP" })).GetString());
        var config = await _engine.Lambda().GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "envrestart" });
        Assert.Equal("kept-value", config.Environment.Variables["KEEP"]);
    }

    // ---------------------------------------------------------------- no orphans

    [Fact]
    public async Task Stopping_the_engine_leaves_no_function_process_behind()
    {
        await Make("orphans-node", "nodejs22.x");
        await Make("orphans-py", "python3.12");
        var node = await _engine.InvokeAsync("orphans-node", new { op = "spawn" });
        var python = await _engine.InvokeAsync("orphans-py", new { op = "spawn" });
        var pids = new[] { node.GetProperty("pid").GetInt32(), node.GetProperty("child").GetInt32(), python.GetProperty("pid").GetInt32(), python.GetProperty("child").GetInt32() };
        Assert.All(pids, p => Assert.True(LambdaKit.ProcessAlive(p)));
        await _engine.RestartAsync();
        foreach (var pid in pids) Assert.True(await LambdaKit.WaitDeadAsync(pid), $"process {pid} outlived the engine");
    }

    // ---------------------------------------------------------------- the runtime API

    [Fact]
    public async Task The_runtime_api_listens_on_loopback_and_refuses_a_guessed_token()
    {
        await Make("api", "python3.12");
        var probe = await _engine.InvokeAsync("api", new { op = "api" });
        Assert.Equal("127.0.0.1", probe.GetProperty("listens").GetString());
        Assert.Equal(48, probe.GetProperty("own").GetInt32());
        Assert.Equal(404, probe.GetProperty("badToken").GetInt32());
        Assert.Equal(404, probe.GetProperty("noToken").GetInt32());
        var token = probe.GetProperty("token").GetString()!;
        // The token belongs to one environment: the next environment gets another, and the engine never shows it.
        await _engine.Lambda().UpdateFunctionConfigurationAsync(new UpdateFunctionConfigurationRequest { FunctionName = "api", Description = "again" });
        await WaitUpdatedAsync("api");
        var next = await _engine.InvokeAsync("api", new { op = "api" });
        Assert.NotEqual(token, next.GetProperty("token").GetString());
        var config = await _engine.Lambda().GetFunctionConfigurationAsync(new GetFunctionConfigurationRequest { FunctionName = "api" });
        Assert.DoesNotContain(token, JsonSerializer.Serialize(config.Environment?.Variables ?? []));
        Assert.DoesNotContain(token, string.Join("\n", await _engine.LogLinesAsync("api")));
    }

    // ---------------------------------------------------------------- the function acts as its role

    [Fact]
    public async Task A_function_calls_the_local_engine_as_its_execution_role()
    {
        var role = await _engine.RoleAsync("data-role", """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":["s3:GetObject"],"Resource":"arn:aws:s3:::fn-data/*"}]}""");
        var s3 = new Amazon.S3.AmazonS3Client(_engine.Root, _engine.Configure(new Amazon.S3.AmazonS3Config { ForcePathStyle = true }));
        await s3.PutBucketAsync("fn-data");
        await s3.PutObjectAsync(new Amazon.S3.Model.PutObjectRequest { BucketName = "fn-data", Key = "hello.txt", ContentBody = "hello from s3" });
        await Make("role-caller", "python3.12", role);
        var who = await _engine.InvokeAsync("role-caller", new { op = "whoami" });
        Assert.Equal(200, who[0].GetInt32());
        Assert.Contains("assumed-role/data-role/role-caller", who[1].GetString());
        var get = await _engine.InvokeAsync("role-caller", new { op = "s3get", bucket = "fn-data", key = "hello.txt" });
        Assert.Equal(200, get[0].GetInt32());
        Assert.Equal("hello from s3", get[1].GetString());
        var put = await _engine.InvokeAsync("role-caller", new { op = "s3put", bucket = "fn-data", key = "new.txt", body = "x" });
        Assert.Equal(403, put[0].GetInt32());
        Assert.Contains("AccessDenied", put[1].GetString());
    }
}
