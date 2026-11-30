using System.Diagnostics;

namespace LocalCloud.Client;

/// <summary>Starts and stops the engine process. The engine keeps running after the console closes.</summary>
public static class EngineProcess
{
    public sealed record StartResult(EngineConnection? Connection, string? Error);

    public static string? FindExecutable()
    {
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "engine", "mlc-engine.exe"), Path.Combine(AppContext.BaseDirectory, "mlc-engine.exe") })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    public static bool IsRunning(EngineConnection connection)
    {
        try
        {
            using var process = Process.GetProcessById(connection.Pid);
            return process.ProcessName.Equals("mlc-engine", StringComparison.OrdinalIgnoreCase) && !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
    }

    public static async Task<StartResult> StartAsync(string executable, string dataFolder, IEnumerable<string> arguments, CancellationToken cancel = default)
    {
        if (EngineConnection.Load(dataFolder) is { } existing && IsRunning(existing)) return new(existing, null);
        Directory.CreateDirectory(dataFolder);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = Path.GetDirectoryName(executable)! };
        start.ArgumentList.Add("--data");
        start.ArgumentList.Add(dataFolder);
        foreach (var a in arguments) start.ArgumentList.Add(a);
        using var process = Process.Start(start)!;
        var errors = new List<string>();
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (errors) errors.Add(e.Data); };
        process.OutputDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < TimeSpan.FromSeconds(30))
        {
            cancel.ThrowIfCancellationRequested();
            if (process.HasExited) { lock (errors) return new(null, errors.Count > 0 ? string.Join(Environment.NewLine, errors) : $"The engine stopped with code {process.ExitCode}."); }
            if (EngineConnection.Load(dataFolder) is { } c && c.Pid == process.Id)
            {
                try
                {
                    using var client = new EngineClient(c);
                    await client.ControlAsync<System.Text.Json.Nodes.JsonObject>("/health", cancel);
                    return new(c, null);
                }
                catch (HttpRequestException) { }
            }
            await Task.Delay(100, cancel);
        }
        return new(null, "The engine did not become healthy within 30 seconds.");
    }

    public static async Task<bool> StopAsync(EngineConnection connection, CancellationToken cancel = default)
    {
        if (!IsRunning(connection)) return true;
        using var process = Process.GetProcessById(connection.Pid);
        try
        {
            using var client = new EngineClient(connection);
            await client.ControlAsync<System.Text.Json.Nodes.JsonObject>("/stop", cancel);
        }
        catch (HttpRequestException) { }
        try { await process.WaitForExitAsync(cancel).WaitAsync(TimeSpan.FromSeconds(20), cancel); }
        catch (TimeoutException) { return false; }
        return true;
    }
}
