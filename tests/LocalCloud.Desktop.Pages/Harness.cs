using System.Xml.Linq;
using LocalCloud.Client;

namespace LocalCloud.Desktop.PageChecks;

/// <summary>Plain checks: a name, a verdict and a failure count. No test framework, so the run is one process.</summary>
internal static class T
{
    public static int Failures;
    public static int Passed;

    public static void Check(string name, bool ok, string? detail = null)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (ok || detail is null ? "" : "  -> " + detail));
        if (ok) Passed++; else Failures++;
    }

    /// <summary>True when the call failed with an engine error, optionally with this code.</summary>
    public static async Task<bool> Throws(Func<Task> call, string? code = null, int? status = null)
    {
        try { await call(); return false; }
        catch (EngineException e) { return (code is null || e.Code.Contains(code, StringComparison.OrdinalIgnoreCase)) && (status is null || e.Status == status); }
    }

    public static async Task<EngineException?> Failure(Func<Task> call)
    {
        try { await call(); return null; }
        catch (EngineException e) { return e; }
    }

    /// <summary>Waits until the condition holds, up to the limit.</summary>
    public static async Task<bool> Until(Func<Task<bool>> condition, int seconds = 10)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { if (await condition()) return true; await Task.Delay(150); }
        return await condition();
    }
}

/// <summary>A real mlc-engine process on a temporary data folder, with the root credentials the console would use.</summary>
internal sealed class EngineRun : IDisposable
{
    public string Folder { get; }
    public EngineConnection Connection { get; }
    public EngineClient Root { get; }

    private EngineRun(string folder, EngineConnection connection)
    {
        Folder = folder; Connection = connection; Root = new EngineClient(connection);
    }

    public static string? FindEngine()
    {
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "engine", "mlc-engine.exe") })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    public static async Task<EngineRun> StartAsync(string? executable = null, string iam = "Enforce")
    {
        executable ??= Environment.GetEnvironmentVariable("MLC_ENGINE") is { Length: > 0 } custom ? custom : FindEngine() ?? throw new FileNotFoundException("mlc-engine.exe was not found beside the checks.");
        var folder = Path.Combine(Path.GetTempPath(), "mlc-pages", Guid.NewGuid().ToString("N"));
        var result = await EngineProcess.StartAsync(executable, folder, ["--port", "0", "--iam", iam]);
        if (result.Connection is null) throw new InvalidOperationException("The engine did not start: " + result.Error);
        return new EngineRun(folder, result.Connection);
    }

    /// <summary>A client signed with other credentials, for the denied checks.</summary>
    public EngineClient ClientFor(string accessKeyId, string secret) => new(Connection with { AccessKeyId = accessKeyId, SecretAccessKey = secret });

    /// <summary>A user with no permissions at all, and a client signed as that user.</summary>
    public async Task<EngineClient> NobodyAsync()
    {
        await Root.QueryAsync("iam", "CreateUser", "2010-05-08", [new("UserName", "nobody")]);
        XElement key = await Root.QueryAsync("iam", "CreateAccessKey", "2010-05-08", [new("UserName", "nobody")]);
        return ClientFor(key.Descendants("AccessKeyId").First().Value, key.Descendants("SecretAccessKey").First().Value);
    }

    public void Dispose()
    {
        try { Task.Run(() => EngineProcess.StopAsync(Connection)).GetAwaiter().GetResult(); } catch (Exception) { }
        Root.Dispose();
        try { Directory.Delete(Folder, true); } catch (Exception) { }
    }
}
