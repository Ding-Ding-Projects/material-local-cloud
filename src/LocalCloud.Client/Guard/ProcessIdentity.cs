using System.ComponentModel;
using System.Diagnostics;

namespace LocalCloud.Client.Guard;

/// <summary>
/// A process is only ever recognised by its id, its start time and its executable path together.
/// A recycled process id therefore never matches, and the guard never touches an unrelated process.
/// </summary>
public sealed record ProcessIdentity(int Pid, long StartUtcTicks, string Exe)
{
    public static ProcessIdentity? Of(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return null;
            return new ProcessIdentity(pid, process.StartTime.ToUniversalTime().Ticks, process.MainModule?.FileName ?? "");
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException) { return null; }
    }

    public static ProcessIdentity? Self() => Of(Environment.ProcessId);

    /// <summary>True only while a live process has this exact id, start time and executable.</summary>
    public bool Matches()
    {
        if (Exe.Length == 0) return false;
        var now = Of(Pid);
        if (now is null || now.Exe.Length == 0) return false;
        if (Math.Abs(now.StartUtcTicks - StartUtcTicks) > TimeSpan.TicksPerSecond) return false;
        return string.Equals(Path.GetFullPath(now.Exe), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ends the process, but only after proving it is still the one this identity names.</summary>
    public bool Kill()
    {
        if (!Matches()) return false;
        try { using var p = Process.GetProcessById(Pid); p.Kill(); p.WaitForExit(5000); return true; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return false; }
    }
}
