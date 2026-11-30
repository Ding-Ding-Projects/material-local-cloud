using System.Diagnostics;

namespace LocalCloud.Client.Guard;

/// <summary>What the guard watches and how patient it is. The app writes it; the guard rereads it when it changes.</summary>
public sealed class GuardConfig
{
    public string AppExe { get; set; } = "";
    public string[] AppArgs { get; set; } = [];
    public bool WatchEngine { get; set; } = true;
    public string EngineExe { get; set; } = "";
    public string EngineData { get; set; } = "";
    public string[] EngineArgs { get; set; } = [];
    /// <summary>Never faster than two seconds.</summary>
    public int PollMs { get; set; } = 2000;
    public int HeartbeatTimeoutSec { get; set; } = 20;
    /// <summary>No heartbeat is only a hang when Windows also reports the window as not responding.</summary>
    public bool HangNeedsWindow { get; set; } = true;
    public int StartupGraceSec { get; set; } = 20;
    public int MaxAppRestarts { get; set; } = 3;
    public int MaxEngineRestarts { get; set; } = 5;
    public int WindowMinutes { get; set; } = 10;
    /// <summary>"dialog" asks the person; "none" only records the offer (used by checks and silent runs).</summary>
    public string Prompt { get; set; } = "dialog";
    public string Language { get; set; } = "en";

    public int SafePollMs => Math.Max(2000, PollMs);
    public TimeSpan Window => TimeSpan.FromMinutes(Math.Max(1, WindowMinutes));
}

/// <summary>Starts the guard and keeps one alive for as long as the app runs.</summary>
public static class GuardLauncher
{
    public static string? FindExecutable()
    {
        foreach (var candidate in new[] { Path.Combine(AppContext.BaseDirectory, "guard", "mlc-guard.exe"), Path.Combine(AppContext.BaseDirectory, "mlc-guard.exe") })
            if (File.Exists(candidate)) return candidate;
        return null;
    }

    public static ProcessIdentity? RunningGuard(GuardFiles files) => GuardFiles.ReadJson<ProcessIdentity>(files.GuardRecord) is { } id && id.Matches() ? id : null;

    /// <summary>Writes the config and starts a guard when none is alive. Two guards never run: the second exits on a mutex.</summary>
    public static bool Ensure(GuardFiles files, GuardConfig config, string? guardExe = null)
    {
        if (!files.GuardEnabled) return false;
        var text = System.Text.Json.JsonSerializer.Serialize(config, GuardFiles.Json);
        if (!File.Exists(files.Config) || File.ReadAllText(files.Config) != text) GuardFiles.Write(files.Config, text);
        if (RunningGuard(files) is not null) return true;
        guardExe ??= FindExecutable();
        if (guardExe is null) return false;
        var start = new ProcessStartInfo(guardExe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(guardExe)! };
        start.ArgumentList.Add("--state");
        start.ArgumentList.Add(files.Folder);
        try { using var _ = Process.Start(start); return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>The person turned the guard off: the guard exits by itself and is not started again.</summary>
    public static void TurnOff(GuardFiles files) => files.GuardEnabled = false;
}
