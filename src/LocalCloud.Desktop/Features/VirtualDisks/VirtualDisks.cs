using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LocalCloud.Desktop.Features;

public enum DiskKind { Vhd, Vhdx, Iso, Unknown }

/// <summary>What the file itself says, read from its header with no Windows call and no elevation.</summary>
public sealed record DiskInfo(string Path, DiskKind Kind, long FileBytes, long VirtualBytes, string Detail, bool Dynamic, string? Error);

public sealed record DiskCreateRequest(string Path, DiskKind Kind, long SizeBytes, bool Dynamic);

/// <summary>Virtual disk and ISO files: reading headers, creating VHD and VHDX through the Windows virtual disk API, and attaching through the native elevation prompt.</summary>
public static class VirtualDisks
{
    public const long MinBytes = 3L * 1024 * 1024;

    public static DiskKind KindOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch { ".vhd" => DiskKind.Vhd, ".vhdx" => DiskKind.Vhdx, ".iso" => DiskKind.Iso, _ => DiskKind.Unknown };

    public static long MaxFor(DiskKind kind) => kind == DiskKind.Vhd ? 2040L * 1024 * 1024 * 1024 : 64L * 1024 * 1024 * 1024 * 1024;

    /// <summary>Reads the header or footer of a disk file. Unreadable or unrecognised files report an error instead of throwing.</summary>
    public static DiskInfo Inspect(string path)
    {
        try
        {
            var fi = new FileInfo(path); if (!fi.Exists) return new(path, KindOf(path), 0, 0, "", false, "missing");
            using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var sig = new byte[8]; var head = f.Read(sig, 0, 8);
            if (head == 8 && Encoding.ASCII.GetString(sig) == "vhdxfile") return Vhdx(path, f, fi.Length);
            if (fi.Length >= 512)
            {
                var foot = new byte[512]; f.Seek(-512, SeekOrigin.End); f.ReadExactly(foot);
                if (Encoding.ASCII.GetString(foot, 0, 8) == "conectix") return Vhd(path, foot, fi.Length);
                f.Seek(0, SeekOrigin.Begin); var first = new byte[512]; f.ReadExactly(first);
                if (Encoding.ASCII.GetString(first, 0, 8) == "conectix") return Vhd(path, first, fi.Length);
            }
            if (fi.Length >= 0x8000 + 2048) return Iso(path, f, fi.Length);
            return new(path, DiskKind.Unknown, fi.Length, 0, "", false, "unrecognised");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(path, KindOf(path), 0, 0, "", false, e.Message); }
    }

    private static long BigEndian64(byte[] b, int offset) { long v = 0; for (var i = 0; i < 8; i++) v = (v << 8) | b[offset + i]; return v; }

    private static DiskInfo Vhd(string path, byte[] footer, long file)
    {
        var current = BigEndian64(footer, 48); var type = (footer[60] << 24) | (footer[61] << 16) | (footer[62] << 8) | footer[63];
        var dynamic = type is 3 or 4;
        return new(path, DiskKind.Vhd, file, current, type switch { 2 => "fixed", 3 => "dynamic", 4 => "differencing", _ => "unknown type" }, dynamic, null);
    }

    private static DiskInfo Vhdx(string path, FileStream f, long file)
    {
        // The virtual disk size lives in the metadata region as a 64-bit little-endian item; the region table is at 192 KiB.
        long size = 0;
        try
        {
            var table = new byte[64 * 1024]; f.Seek(192 * 1024, SeekOrigin.Begin); f.ReadExactly(table);
            if (Encoding.ASCII.GetString(table, 0, 4) == "regi")
            {
                var count = BitConverter.ToUInt32(table, 8);
                for (var i = 0; i < Math.Min(count, 2048u); i++)
                {
                    var e = 16 + i * 32; var guid = new Guid(table.AsSpan(e, 16));
                    if (guid != new Guid("8B7CA206-4790-4B9A-B8FE-575F050F886E")) continue;
                    var offset = BitConverter.ToInt64(table, e + 16); var length = BitConverter.ToUInt32(table, e + 24);
                    if (offset <= 0 || offset + Math.Min(length, 1u << 20) > file) break;
                    var meta = new byte[Math.Min(length, 1u << 20)]; f.Seek(offset, SeekOrigin.Begin); f.ReadExactly(meta);
                    if (Encoding.ASCII.GetString(meta, 0, 8) != "metadata") break;
                    var items = BitConverter.ToUInt16(meta, 10);
                    for (var j = 0; j < Math.Min((int)items, 2047); j++)
                    {
                        var m = 32 + j * 32; if (new Guid(meta.AsSpan(m, 16)) != new Guid("2FA54224-CD1B-4876-B211-5DBED83BF4B8")) continue;
                        var o = BitConverter.ToUInt32(meta, m + 16); if (o + 8 <= meta.Length) size = BitConverter.ToInt64(meta, (int)o);
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or ArgumentException or EndOfStreamException) { size = 0; }
        return new(path, DiskKind.Vhdx, file, size, "VHDX", false, null);
    }

    private static DiskInfo Iso(string path, FileStream f, long file)
    {
        var d = new byte[2048]; f.Seek(0x8000, SeekOrigin.Begin); f.ReadExactly(d);
        if (Encoding.ASCII.GetString(d, 1, 5) != "CD001") return new(path, DiskKind.Unknown, file, 0, "", false, "unrecognised");
        var label = Encoding.ASCII.GetString(d, 40, 32).Trim(); var blocks = BitConverter.ToUInt32(d, 80);
        return new(path, DiskKind.Iso, file, blocks * 2048L, label, false, null);
    }

    public static string? ValidateCreate(DiskCreateRequest r)
    {
        if (r.Kind is not (DiskKind.Vhd or DiskKind.Vhdx)) return "kind";
        if (string.IsNullOrWhiteSpace(r.Path) || !System.IO.Path.IsPathFullyQualified(r.Path) || r.Path.StartsWith(@"\\", StringComparison.Ordinal)) return "path";
        if (KindOf(r.Path) != r.Kind) return "extension";
        if (File.Exists(r.Path)) return "exists";
        if (r.SizeBytes < MinBytes || r.SizeBytes > MaxFor(r.Kind)) return "size";
        if (r.Kind == DiskKind.Vhd && r.SizeBytes % 512 != 0) return "alignment";
        if (!r.Dynamic) { var root = System.IO.Path.GetPathRoot(r.Path); try { if (root is not null && new DriveInfo(root).AvailableFreeSpace < r.SizeBytes + 16 * 1024 * 1024) return "space"; } catch (ArgumentException) { return "path"; } }
        return null;
    }

    // ---- Windows virtual disk API ----
    [StructLayout(LayoutKind.Sequential)] private struct VirtualStorageType { public int DeviceId; public Guid VendorId; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CreateParametersV1 { public int Version; public int Pad; public Guid UniqueId; public ulong MaximumSize; public uint BlockSizeInBytes; public uint SectorSizeInBytes; public IntPtr ParentPath; public IntPtr SourcePath; }
    [DllImport("virtdisk.dll", CharSet = CharSet.Unicode)]
    private static extern int CreateVirtualDisk(ref VirtualStorageType type, string path, int access, IntPtr security, int flags, int provider, ref CreateParametersV1 parameters, IntPtr overlapped, out IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    /// <summary>Creates an empty VHD or VHDX file with the Windows API. The file is only created, never attached or formatted. Needs no elevation on a normal folder.</summary>
    public static void Create(DiskCreateRequest r)
    {
        var problem = ValidateCreate(r); if (problem is not null) throw new ArgumentException("The disk cannot be created: " + problem);
        var type = new VirtualStorageType { DeviceId = r.Kind == DiskKind.Vhd ? 2 : 3, VendorId = new Guid("EC984AEC-A0F9-47E9-901F-71415A66345B") };
        var p = new CreateParametersV1 { Version = 1, MaximumSize = (ulong)r.SizeBytes };
        const int NoAccess = 0x100000; var flags = r.Dynamic ? 0 : 0x1; // CREATE_VIRTUAL_DISK_FLAG_FULL_PHYSICAL_ALLOCATION
        var rc = CreateVirtualDisk(ref type, r.Path, NoAccess, IntPtr.Zero, flags, 0, ref p, IntPtr.Zero, out var handle);
        if (rc != 0) { try { if (File.Exists(r.Path) && new FileInfo(r.Path).Length == 0) File.Delete(r.Path); } catch (IOException) { } throw new Win32Exception(rc); }
        CloseHandle(handle);
    }

    // ---- attach and detach: only through the native elevation prompt ----
    public static string QuotePs(string path) => "'" + path.Replace("'", "''") + "'";

    /// <summary>The PowerShell text that mounts or dismounts an image. Built from a validated path, never from free text.</summary>
    public static string MountScript(string path, bool attach, bool readOnly = true)
    {
        if (!File.Exists(path) || KindOf(path) == DiskKind.Unknown) throw new ArgumentException("Only an existing .vhd, .vhdx or .iso file can be attached.");
        return attach ? "Mount-DiskImage -ImagePath " + QuotePs(path) + (readOnly ? " -Access ReadOnly" : "") : "Dismount-DiskImage -ImagePath " + QuotePs(path);
    }

    /// <summary>Starts the change through Windows own elevation prompt (the person approves it) and returns the exit code. Cancelling the prompt returns -1 and changes nothing.</summary>
    public static async Task<int> RunElevatedAsync(string script, CancellationToken ct = default)
    {
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script + "; exit $LASTEXITCODE"));
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encoded) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        try
        {
            using var p = Process.Start(psi); if (p is null) return -1;
            await p.WaitForExitAsync(ct); return p.ExitCode;
        }
        catch (Win32Exception) { return -1; }
    }

    /// <summary>Whether the image is attached now, read without elevation.</summary>
    public static async Task<bool?> IsAttachedAsync(string path, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"(Get-DiskImage -ImagePath " + QuotePs(path).Replace("\"", "\\\"") + ").Attached\"") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        try
        {
            using var p = Process.Start(psi); if (p is null) return null;
            var text = await p.StandardOutput.ReadToEndAsync(ct); await p.WaitForExitAsync(ct);
            return p.ExitCode != 0 ? null : text.Trim().Equals("True", StringComparison.OrdinalIgnoreCase) ? true : text.Trim().Equals("False", StringComparison.OrdinalIgnoreCase) ? false : null;
        }
        catch (Win32Exception) { return null; }
    }

    public static string FormatBytes(long b) => OllamaClient.FormatSize(b);
}
