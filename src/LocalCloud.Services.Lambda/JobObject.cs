using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LocalCloud.Services.Lambda;

/// <summary>
/// A Windows job object around one execution environment. It caps committed memory, the number of
/// processes and CPU time, and ends every process in it when closed, so a stopped engine never leaves
/// function processes behind. It limits resources; it is not a security sandbox.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed partial class JobObject : IDisposable
{
    private const int ExtendedLimitInformation = 9;
    private const int CpuRateControlInformation = 15;
    private const uint ActiveProcessLimit = 0x8;
    private const uint JobMemory = 0x200;
    private const uint DieOnUnhandledException = 0x400;
    private const uint KillOnJobClose = 0x2000;
    private const uint CpuRateEnable = 0x1;
    private const uint CpuRateHardCap = 0x4;

    private nint _handle;

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong A, B, C, D, E, F; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CpuRate { public uint ControlFlags; public uint CpuRateValue; }

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObjectW(nint attributes, string? name);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int infoClass, nint info, int length);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryInformationJobObject(nint job, int infoClass, nint info, int length, nint returned);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateJobObject(nint job, uint exitCode);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessInJob(nint process, nint job, [MarshalAs(UnmanagedType.Bool)] out bool result);
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    public JobObject(long memoryLimitBytes, int maxProcesses)
    {
        _handle = CreateJobObjectW(0, null);
        if (_handle == 0) throw new InvalidOperationException("The job object could not be created: " + Marshal.GetLastWin32Error());
        var limit = new ExtendedLimit();
        limit.Basic.LimitFlags = KillOnJobClose | ActiveProcessLimit | JobMemory | DieOnUnhandledException;
        limit.Basic.ActiveProcessLimit = (uint)maxProcesses;
        limit.JobMemoryLimit = (nuint)memoryLimitBytes;
        Set(ExtendedLimitInformation, limit);
    }

    private void Set<T>(int infoClass, T value) where T : struct
    {
        var size = Marshal.SizeOf<T>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(value, buffer, false);
            if (!SetInformationJobObject(_handle, infoClass, buffer, size))
                throw new InvalidOperationException($"The job object limit {infoClass} could not be set: {Marshal.GetLastWin32Error()}");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Caps the CPU the job may use, as a share of the whole machine (0 to 1).</summary>
    public void CapCpu(double share)
    {
        var rate = (uint)Math.Clamp(Math.Round(share * 10000), 1, 10000);
        Set(CpuRateControlInformation, new CpuRate { ControlFlags = CpuRateEnable | CpuRateHardCap, CpuRateValue = rate });
    }

    /// <summary>Removes the CPU cap, such as while the runtime starts.</summary>
    public void ReleaseCpu() => Set(CpuRateControlInformation, new CpuRate { ControlFlags = 0, CpuRateValue = 0 });

    public void Assign(Process process)
    {
        if (!AssignProcessToJobObject(_handle, process.Handle))
            throw new InvalidOperationException("The process could not join its job: " + Marshal.GetLastWin32Error());
        if (!IsProcessInJob(process.Handle, _handle, out var inJob) || !inJob) throw new InvalidOperationException("The process is not in its job.");
    }

    /// <summary>Highest committed memory of every process in the job so far, in bytes.</summary>
    public long PeakMemory()
    {
        var size = Marshal.SizeOf<ExtendedLimit>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            return QueryInformationJobObject(_handle, ExtendedLimitInformation, buffer, size, 0) ? (long)Marshal.PtrToStructure<ExtendedLimit>(buffer).PeakJobMemoryUsed : 0;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    /// <summary>Ends every process in the job at once, children included.</summary>
    public void Terminate()
    {
        if (_handle != 0) TerminateJobObject(_handle, 1);
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, 0);
        if (handle == 0) return;
        TerminateJobObject(handle, 1);
        CloseHandle(handle);
    }
}
