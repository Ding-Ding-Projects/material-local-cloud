using System.Runtime.InteropServices;

namespace LocalCloud.Guard;

/// <summary>The few Windows calls the guard needs: is a window hung, and a plain message box.</summary>
internal static class Native
{
    private delegate bool EnumProc(IntPtr window, IntPtr state);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    /// <summary>True when the process owns a visible top-level window that Windows reports as not responding.</summary>
    public static bool HasHungWindow(int pid)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var hung = false;
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == (uint)pid && IsWindowVisible(window) && IsHungAppWindow(window)) hung = true;
            return !hung;
        }, IntPtr.Zero);
        return hung;
    }

    /// <summary>Gives idle pages back to Windows so the guard stays well under its memory budget.</summary>
    public static void Trim()
    {
        if (OperatingSystem.IsWindows()) SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
    }

    private const uint YesNo = 0x4, Ok = 0x0, Question = 0x20, Warning = 0x30, Topmost = 0x40000, DefaultDesktopOnly = 0, SetForeground = 0x10000;

    /// <summary>Yes or No. Runs on its own thread so the watch loop keeps going.</summary>
    public static bool AskYesNo(string text, string caption) =>
        MessageBoxW(IntPtr.Zero, text, caption, YesNo | Question | Topmost | SetForeground | DefaultDesktopOnly) == 6;

    public static void Tell(string text, string caption) =>
        MessageBoxW(IntPtr.Zero, text, caption, Ok | Warning | Topmost | SetForeground);
}
