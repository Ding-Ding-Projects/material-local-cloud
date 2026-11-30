using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using LocalCloud.Client;
using LocalCloud.Client.Guard;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace LocalCloud.Guard.Tests;

/// <summary>A disposable state folder, engine data folder and the real processes a test starts inside them.</summary>
public sealed class Rig : IDisposable
{
    public string Root { get; } = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "mlc-guard-test-" + Guid.NewGuid().ToString("N")[..10])).FullName;
    public GuardFiles Files { get; }
    public string EngineData { get; }
    public int Port { get; } = FreePort();
    public GuardConfig Config { get; }
    private readonly List<Process> _started = [];

    public static string RepoRoot { get; } = FindRoot();
    private static string Configuration => AppContext.BaseDirectory.Contains(Path.DirectorySeparatorChar + "Release" + Path.DirectorySeparatorChar) ? "Release" : "Debug";
    public static string GuardExe => Path.Combine(RepoRoot, "src", "LocalCloud.Guard", "bin", Configuration, "net10.0", "mlc-guard.exe");
    public static string EngineExe => Path.Combine(RepoRoot, "src", "LocalCloud.Host", "bin", Configuration, "net10.0", "mlc-engine.exe");
    public static string FakeExe => Path.Combine(RepoRoot, "tests", "LocalCloud.Guard.FakeApp", "bin", Configuration, "net10.0", "mlc-fake-app.exe");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "LocalCloud.Guard"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    public Rig(bool watchEngine = false, params string[] appArgs)
    {
        Files = new GuardFiles(Path.Combine(Root, "state"));
        EngineData = Path.Combine(Root, "engine");
        Config = new GuardConfig
        {
            AppExe = FakeExe,
            AppArgs = ["--state", Files.Folder, .. appArgs.Select(a => a.Replace("{root}", Root))],
            WatchEngine = watchEngine,
            EngineExe = EngineExe,
            EngineData = EngineData,
            EngineArgs = ["--port", Port.ToString()],
            Prompt = "none",
            HangNeedsWindow = false,
            HeartbeatTimeoutSec = 4,
            StartupGraceSec = 6,
        };
    }

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public Process StartFake(params string[] extra)
    {
        var start = new ProcessStartInfo(FakeExe) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in Config.AppArgs) start.ArgumentList.Add(a);
        foreach (var a in extra) start.ArgumentList.Add(a);
        var p = Process.Start(start)!;
        _started.Add(p);
        return p;
    }

    public void StartGuard() { Assert.True(GuardLauncher.Ensure(Files, Config, GuardExe)); }

    public async Task<EngineConnection> StartEngineAsync()
    {
        var result = await EngineProcess.StartAsync(EngineExe, EngineData, Config.EngineArgs);
        Assert.True(result.Connection is not null, result.Error);
        return result.Connection!;
    }

    public ProcessIdentity? App => GuardFiles.ReadJson<ProcessIdentity>(Files.AppRecord);
    public ProcessIdentity? GuardProcess => GuardFiles.ReadJson<ProcessIdentity>(Files.GuardRecord);
    public bool HasIncident(string kind) => Files.ReadIncidents().Any(i => i.Kind == kind);

    public static async Task<bool> WaitFor(Func<bool> condition, int seconds = 30)
    {
        var limit = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < limit)
        {
            try { if (condition()) return true; } catch (IOException) { }
            await Task.Delay(150);
        }
        return false;
    }

    public void Dispose()
    {
        // Only processes this rig started, directly or through its own guard, are ended, each after proving identity.
        foreach (var identity in new[] { GuardProcess, App })
            if (identity is not null && identity.Exe.StartsWith(Path.Combine(RepoRoot), StringComparison.OrdinalIgnoreCase)) identity.Kill();
        if (EngineConnection.Load(EngineData) is { } c && ProcessIdentity.Of(c.Pid) is { } e && Path.GetFileName(e.Exe).StartsWith("mlc-engine", StringComparison.OrdinalIgnoreCase)) e.Kill();
        foreach (var p in _started) { try { if (!p.HasExited && ProcessIdentity.Of(p.Id) is { } id) id.Kill(); p.Dispose(); } catch (InvalidOperationException) { } }
        for (var i = 0; i < 5; i++)
        {
            try { Directory.Delete(Root, true); break; } catch (IOException) { Thread.Sleep(300); } catch (UnauthorizedAccessException) { Thread.Sleep(300); }
        }
    }
}
