using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Machines;

/// <summary>VMware Workstation through vmrun and the disk manager. Machine configuration is a plain text file this driver writes.</summary>
public sealed partial class VmwareDriver : IHypervisorDriver
{
    private readonly IProcessRunner _runner;
    private readonly string? _home;
    private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);

    public VmwareDriver(IProcessRunner runner, string? home = null)
    {
        _runner = runner;
        _home = home ?? Locate();
    }

    public string Id => "vmware";
    public string? GuestToolsIso => _home is null ? null : Existing(Path.Combine(_home, "windows.iso"));

    public static string? Locate()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
            foreach (var key in new[] { @"SOFTWARE\VMware, Inc.\VMware Workstation", @"SOFTWARE\WOW6432Node\VMware, Inc.\VMware Workstation" })
            {
                using var reg = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
                if (reg?.GetValue("InstallPath") is string p) candidates.Add(p);
            }
        foreach (var variable in new[] { "ProgramFiles", "ProgramFiles(x86)" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root) candidates.Add(Path.Combine(root, "VMware", "VMware Workstation"));
        candidates.AddRange(Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? []);
        return candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "vmrun.exe")));
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;
    private string Vmrun => Path.Combine(_home ?? throw new MachineUnavailableException("VMware Workstation was not found on this computer."), "vmrun.exe");
    private string DiskTool => Path.Combine(_home ?? throw new MachineUnavailableException("VMware Workstation was not found on this computer."), "vmware-vdiskmanager.exe");

    public async Task<HypervisorInfo> ProbeAsync(CancellationToken cancel)
    {
        if (_home is null) return new HypervisorInfo(Id, "VMware Workstation", "", false, "VMware Workstation was not found.");
        var result = await _runner.RunAsync(new ProcessSpec(Vmrun, []) { Timeout = TimeSpan.FromSeconds(20) }, cancel);
        var version = VersionPattern().Match(result.Output + result.Error);
        if (!version.Success) return new HypervisorInfo(Id, "VMware Workstation", "", false, "vmrun did not report a version.");
        return new HypervisorInfo(Id, "VMware Workstation", version.Groups[1].Value, true, null);
    }

    private string VmxPath(string vm) => _paths.TryGetValue(vm, out var p) ? p : throw new MachineUnavailableException($"The machine {vm} is not known to this driver.");

    /// <summary>Tells the driver where a machine's configuration lives. The host calls this from its own records.</summary>
    public void Register(string vm, string vmxPath) => _paths[vm] = vmxPath;

    public static string VmxFor(string directory, string name) => Path.Combine(directory, name + ".vmx");

    public Task CreateVmAsync(VmDefinition d, CancellationToken cancel)
    {
        Directory.CreateDirectory(d.Directory);
        var vmx = VmxFor(d.Directory, d.Name);
        Register(d.Name, vmx);
        File.WriteAllText(vmx, BuildVmx(d), new UTF8Encoding(false));
        return Task.CompletedTask;
    }

    public static string BuildVmx(VmDefinition d)
    {
        var sb = new StringBuilder();
        void Set(string key, string value) => sb.Append(key).Append(" = \"").Append(value.Replace("\"", "'")).AppendLine("\"");
        Set(".encoding", "UTF-8");
        Set("config.version", "8");
        Set("virtualHW.version", "21");
        Set("displayName", d.Name);
        Set("guestOS", d.GuestKind == "windows-client" ? "windows11-64" : "windows2019srvnext-64");
        Set("firmware", d.Efi ? "efi" : "bios");
        Set("uefi.secureBoot.enabled", "FALSE");
        Set("numvcpus", d.Processors.ToString(CultureInfo.InvariantCulture));
        Set("memsize", Math.Max(512, d.MemoryBytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture));
        Set("sata0.present", "TRUE");
        Set("sata1.present", "TRUE");
        if (d.RootDiskPath is not null)
        {
            Set("sata0:0.present", "TRUE");
            Set("sata0:0.fileName", d.RootDiskPath);
        }
        for (var i = 0; i < d.Nics.Count; i++) AppendNic(sb, i, d.Nics[i]);
        Set("tools.syncTime", "FALSE");
        Set("tools.upgrade.policy", "manual");
        Set("vmci0.present", "TRUE");
        Set("hpet0.present", "TRUE");
        Set("mks.enable3d", "FALSE");
        Set("svga.autodetect", "TRUE");
        Set("isolation.tools.hgfs.disable", "TRUE");
        Set("serial0.present", "TRUE");
        Set("serial0.fileType", "file");
        Set("serial0.fileName", d.Name + "-serial.log");
        Set("mlc.owner", d.Owner);
        return sb.ToString();
    }

    private static void AppendNic(StringBuilder sb, int index, VmNic nic)
    {
        var p = $"ethernet{index}.";
        void Set(string key, string value) => sb.Append(p).Append(key).Append(" = \"").Append(value).AppendLine("\"");
        Set("present", "TRUE");
        Set("virtualDev", "e1000e");
        Set("startConnected", "TRUE");
        if (nic.Mac is { Length: > 0 }) { Set("addressType", "static"); Set("address", nic.Mac); }
        else Set("addressType", "generated");
        if (nic.Kind == "nat") Set("connectionType", "nat");
        else
        {
            Set("connectionType", "pvn");
            Set("pvnID", PrivateNetworkId(nic.Segment ?? throw new ArgumentException("A segment card needs a segment.")));
        }
    }

    /// <summary>A LAN segment identifier is 16 bytes written as 'xx xx ...-xx ...' and is stable for one segment name.</summary>
    public static string PrivateNetworkId(string segment)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(segment))[..16];
        var hex = hash.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)).ToArray();
        return string.Join(' ', hex[..8]) + "-" + string.Join(' ', hex[8..]);
    }

    public async Task<VmPower> PowerAsync(string vm, CancellationToken cancel)
    {
        var vmx = VmxPath(vm);
        if (!File.Exists(vmx)) return VmPower.Missing;
        var list = await Vm(["list"], cancel);
        if (list.Output.Split('\n').Any(l => string.Equals(l.Trim(), vmx, StringComparison.OrdinalIgnoreCase))) return VmPower.Running;
        return Directory.EnumerateFiles(Path.GetDirectoryName(vmx)!, "*.vmss").Any() ? VmPower.Suspended : VmPower.Stopped;
    }

    private Task<ProcessResult> Vm(IReadOnlyList<string> args, CancellationToken cancel, IReadOnlyList<string>? secrets = null, TimeSpan? timeout = null) =>
        _runner.RunAsync(new ProcessSpec(Vmrun, ["-T", "ws", .. args]) { Secrets = secrets ?? [], Timeout = timeout ?? TimeSpan.FromMinutes(3) }, cancel);

    private static async Task<ProcessResult> Require(Task<ProcessResult> call, string what)
    {
        var result = await call;
        if (!result.Ok) throw new MachineUnavailableException($"{what} failed: {Trim(result.Output + " " + result.Error)}");
        return result;
    }

    private static string Trim(string text) => text.Length > 400 ? text[..400] : text.Trim();

    private async Task Owned(string vm, CancellationToken cancel)
    {
        if (!Naming.IsOwnedName(vm)) throw new NotOwnedException(vm);
        var marker = await ReadOwnerAsync(vm, cancel);
        if (marker is null || !File.Exists(VmxPath(vm))) throw new NotOwnedException(vm);
    }

    public Task<string?> ReadOwnerAsync(string vm, CancellationToken cancel)
    {
        var vmx = VmxPath(vm);
        if (!File.Exists(vmx)) return Task.FromResult<string?>(null);
        var line = File.ReadLines(vmx).FirstOrDefault(l => l.StartsWith("mlc.owner", StringComparison.Ordinal));
        var match = line is null ? null : QuotedValue().Match(line);
        return Task.FromResult(match is { Success: true } ? match.Groups[1].Value : null);
    }

    public async Task StartAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vm(["start", VmxPath(vm), "nogui"], cancel, timeout: TimeSpan.FromMinutes(5)), "Starting the machine");
    }

    public async Task StopAsync(string vm, bool hard, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vm(["stop", VmxPath(vm), hard ? "hard" : "soft"], cancel, timeout: TimeSpan.FromMinutes(5)), "Stopping the machine");
    }

    public async Task SuspendAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vm(["suspend", VmxPath(vm), "soft"], cancel, timeout: TimeSpan.FromMinutes(5)), "Suspending the machine");
    }

    public async Task DeleteVmAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var vmx = VmxPath(vm);
        if (await PowerAsync(vm, cancel) == VmPower.Running) await Require(Vm(["stop", vmx, "hard"], cancel), "Stopping the machine");
        var directory = Path.GetDirectoryName(vmx)!;
        var result = await Vm(["deleteVM", vmx], cancel);
        if (!result.Ok && File.Exists(vmx)) throw new MachineUnavailableException($"Deleting the machine failed: {Trim(result.Output + result.Error)}");
        // A machine folder this host created holds nothing else; remove what deleteVM left behind.
        if (Directory.Exists(directory) && Naming.IsOwnedName(Path.GetFileName(directory)))
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
    }

    public async Task ReconfigureAsync(string vm, int processors, long memoryBytes, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        if (await PowerAsync(vm, cancel) != VmPower.Stopped) throw new MachineUnavailableException("The machine must be stopped to change its size.");
        EditVmx(vm, lines =>
        {
            Replace(lines, "numvcpus", processors.ToString(CultureInfo.InvariantCulture));
            Replace(lines, "memsize", (memoryBytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture));
        });
    }

    private void EditVmx(string vm, Action<List<string>> edit)
    {
        var vmx = VmxPath(vm);
        var lines = File.ReadAllLines(vmx).ToList();
        edit(lines);
        File.WriteAllLines(vmx, lines, new UTF8Encoding(false));
    }

    private static void Replace(List<string> lines, string key, string value)
    {
        var text = $"{key} = \"{value}\"";
        var index = lines.FindIndex(l => l.StartsWith(key + " ", StringComparison.Ordinal) || l.StartsWith(key + "=", StringComparison.Ordinal));
        if (index >= 0) lines[index] = text; else lines.Add(text);
    }

    private static void Remove(List<string> lines, string prefix) => lines.RemoveAll(l => l.StartsWith(prefix, StringComparison.Ordinal));

    public async Task<string> AttachDiskAsync(string vm, string diskPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var port = "";
        EditVmx(vm, lines =>
        {
            for (var i = 1; i < 30; i++)
            {
                var candidate = $"sata0:{i}";
                if (lines.Any(l => l.StartsWith(candidate + ".", StringComparison.Ordinal))) continue;
                port = candidate;
                lines.Add($"{candidate}.present = \"TRUE\"");
                lines.Add($"{candidate}.fileName = \"{diskPath}\"");
                return;
            }
            throw new MachineUnavailableException("No free disk port remains on this machine.");
        });
        return port;
    }

    public async Task DetachDiskAsync(string vm, string diskPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        EditVmx(vm, lines =>
        {
            var entry = lines.FirstOrDefault(l => l.Contains(".fileName", StringComparison.Ordinal) && l.Contains(diskPath, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return;
            Remove(lines, entry[..entry.IndexOf(".fileName", StringComparison.Ordinal)] + ".");
        });
    }

    public async Task SetMediaAsync(string vm, string slot, string? isoPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        EditVmx(vm, lines =>
        {
            Remove(lines, slot + ".");
            if (isoPath is null) return;
            lines.Add($"{slot}.present = \"TRUE\"");
            lines.Add($"{slot}.deviceType = \"cdrom-image\"");
            lines.Add($"{slot}.fileName = \"{isoPath}\"");
            lines.Add($"{slot}.startConnected = \"TRUE\"");
        });
    }

    public async Task SetNicsAsync(string vm, IReadOnlyList<VmNic> nics, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        EditVmx(vm, lines =>
        {
            lines.RemoveAll(l => Ethernet().IsMatch(l));
            var sb = new StringBuilder();
            for (var i = 0; i < nics.Count; i++) AppendNic(sb, i, nics[i]);
            lines.AddRange(sb.ToString().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries));
        });
    }

    public async Task SnapshotAsync(string vm, string snapshot, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vm(["snapshot", VmxPath(vm), snapshot], cancel, timeout: TimeSpan.FromMinutes(10)), "Taking the snapshot");
    }

    public async Task DeleteSnapshotAsync(string vm, string snapshot, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vm(["deleteSnapshot", VmxPath(vm), snapshot], cancel, timeout: TimeSpan.FromMinutes(10)), "Deleting the snapshot");
    }

    public async Task CloneAsync(string sourceVm, string snapshot, VmDefinition target, bool linked, CancellationToken cancel)
    {
        await Owned(sourceVm, cancel);
        var vmx = VmxFor(target.Directory, target.Name);
        Directory.CreateDirectory(target.Directory);
        var args = new List<string> { "clone", VmxPath(sourceVm), vmx, linked ? "linked" : "full", "-cloneName=" + target.Name };
        if (snapshot.Length > 0) args.Add("-snapshot=" + snapshot);
        await Require(Vm(args, cancel, timeout: TimeSpan.FromMinutes(30)), "Cloning the machine");
        Register(target.Name, vmx);
        EditVmx(target.Name, lines =>
        {
            Replace(lines, "displayName", target.Name);
            Replace(lines, "numvcpus", target.Processors.ToString(CultureInfo.InvariantCulture));
            Replace(lines, "memsize", (target.MemoryBytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture));
            Replace(lines, "mlc.owner", target.Owner);
            lines.RemoveAll(l => Ethernet().IsMatch(l));
            Remove(lines, "uuid.");
            Remove(lines, "serial0.");
            lines.Add("serial0.present = \"TRUE\"");
            lines.Add("serial0.fileType = \"file\"");
            lines.Add($"serial0.fileName = \"{target.Name}-serial.log\"");
            var sb = new StringBuilder();
            for (var i = 0; i < target.Nics.Count; i++) AppendNic(sb, i, target.Nics[i]);
            lines.AddRange(sb.ToString().Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries));
        });
    }

    public async Task CreateDiskAsync(string path, long bytes, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await Require(_runner.RunAsync(new ProcessSpec(DiskTool, ["-c", "-s", SizeText(bytes), "-a", "lsilogic", "-t", "0", path]) { Timeout = TimeSpan.FromMinutes(5) }, cancel), "Creating the disk");
    }

    public async Task CopyDiskAsync(string source, string target, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await Require(_runner.RunAsync(new ProcessSpec(DiskTool, ["-r", source, "-t", "0", target]) { Timeout = TimeSpan.FromMinutes(30) }, cancel), "Copying the disk");
    }

    public async Task GrowDiskAsync(string path, long bytes, CancellationToken cancel) =>
        await Require(_runner.RunAsync(new ProcessSpec(DiskTool, ["-x", SizeText(bytes), path]) { Timeout = TimeSpan.FromMinutes(10) }, cancel), "Growing the disk");

    public Task DeleteDiskAsync(string path, CancellationToken cancel)
    {
        if (!Naming.IsOwnedName(Path.GetFileName(path))) throw new NotOwnedException(path);
        var directory = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var pattern = new Regex("^" + Regex.Escape(stem) + @"(-s\d+|-flat|-delta)?\.vmdk(\.lck)?$");
        foreach (var file in Directory.EnumerateFiles(directory, stem + "*").Where(f => pattern.IsMatch(Path.GetFileName(f)))) File.Delete(file);
        return Task.CompletedTask;
    }

    private static string SizeText(long bytes) => Math.Max(1, (bytes + (1L << 20) - 1) >> 20).ToString(CultureInfo.InvariantCulture) + "MB";

    private static string[] Guest(GuestLogin login) => ["-gu", login.User, "-gp", login.Password];

    public async Task<byte[]> ScreenshotAsync(string vm, GuestLogin login, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var file = Path.Combine(Path.GetTempPath(), "mlc-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            await Require(Vm([.. Guest(login), "captureScreen", VmxPath(vm), file], cancel, [login.Password]), "Capturing the screen");
            return await File.ReadAllBytesAsync(file, cancel);
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    public async Task<GuestResult> GuestRunAsync(string vm, GuestLogin login, GuestCommand command, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        // vmrun returns no output, so the program writes files that are copied back and bounded here.
        var id = Guid.NewGuid().ToString("N")[..12];
        const string dir = @"C:\ProgramData\mlc\run";
        static string Quote(string a) => a.Length > 0 && a.IndexOfAny([' ', '"', '&', '|', '<', '>', '^', '%']) < 0 ? a : "\"" + a.Replace("\"", "\"\"") + "\"";
        var line = Quote(command.Program) + (command.Arguments.Count > 0 ? " " + string.Join(' ', command.Arguments.Select(Quote)) : "");
        var wrapper = $"({line}) {(command.Input is null ? "" : $"< {dir}\\{id}.in ")}> {dir}\\{id}.out 2> {dir}\\{id}.err & echo %errorlevel% > {dir}\\{id}.rc";
        var local = Path.Combine(Path.GetTempPath(), "mlc-run-" + id);
        Directory.CreateDirectory(local);
        try
        {
            await Require(Vm([.. Guest(login), "runProgramInGuest", VmxPath(vm), @"C:\Windows\System32\cmd.exe", "/c", $"mkdir {dir} 2>nul & exit 0"], cancel, [login.Password]), "Preparing the guest");
            if (command.Input is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(local, "in"), command.Input, cancel);
                await GuestCopyToAsync(vm, login, Path.Combine(local, "in"), $@"{dir}\{id}.in", cancel);
            }
            var run = await Vm([.. Guest(login), "runProgramInGuest", VmxPath(vm), @"C:\Windows\System32\cmd.exe", "/c", wrapper], cancel, [login.Password], command.Timeout);
            if (run.TimedOut) return new GuestResult(-1, "", "The command did not finish in time.");
            foreach (var ext in new[] { "out", "err", "rc" })
                await Vm([.. Guest(login), "copyFileFromGuestToHost", VmxPath(vm), $@"{dir}\{id}.{ext}", Path.Combine(local, id + "." + ext)], cancel, [login.Password]);
            string Read(string ext, int limit)
            {
                var path = Path.Combine(local, id + "." + ext);
                if (!File.Exists(path)) return "";
                using var f = File.OpenRead(path);
                var buffer = new byte[(int)Math.Min(limit, f.Length)];
                _ = f.Read(buffer, 0, buffer.Length);
                return Encoding.UTF8.GetString(buffer);
            }
            _ = int.TryParse(Read("rc", 32).Trim(), out var code);
            foreach (var ext in new[] { "out", "err", "rc", "in" })
                await Vm([.. Guest(login), "deleteFileInGuest", VmxPath(vm), $@"{dir}\{id}.{ext}"], cancel, [login.Password]);
            return new GuestResult(code, Read("out", 1 << 20), Read("err", 1 << 18));
        }
        finally { try { Directory.Delete(local, true); } catch (IOException) { } }
    }

    public async Task GuestCopyToAsync(string vm, GuestLogin login, string hostPath, string guestPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vm([.. Guest(login), "copyFileFromHostToGuest", VmxPath(vm), hostPath, guestPath], cancel, [login.Password], TimeSpan.FromMinutes(10)), "Copying a file into the machine");
    }

    public async Task GuestCopyFromAsync(string vm, GuestLogin login, string guestPath, string hostPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vm([.. Guest(login), "copyFileFromGuestToHost", VmxPath(vm), guestPath, hostPath], cancel, [login.Password], TimeSpan.FromMinutes(10)), "Copying a file out of the machine");
    }

    public async Task<bool> GuestFileExistsAsync(string vm, GuestLogin login, string guestPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var result = await Vm([.. Guest(login), "fileExistsInGuest", VmxPath(vm), guestPath], cancel, [login.Password]);
        return result.Ok && result.Output.Contains("exists", StringComparison.OrdinalIgnoreCase) && !result.Output.Contains("not exist", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<string>> GuestAddressesAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var result = await Vm(["getGuestIPAddress", VmxPath(vm)], cancel, timeout: TimeSpan.FromSeconds(30));
        return result.Ok && System.Net.IPAddress.TryParse(result.Output.Trim(), out var ip) ? [ip.ToString()] : [];
    }

    public async Task<bool> GuestToolsReadyAsync(string vm, CancellationToken cancel)
    {
        var result = await Vm(["checkToolsState", VmxPath(vm)], cancel, timeout: TimeSpan.FromSeconds(30));
        return result.Ok && result.Output.Trim().StartsWith("running", StringComparison.OrdinalIgnoreCase);
    }

    public Task<string> LogTailAsync(string vm, CancellationToken cancel)
    {
        var dir = Path.GetDirectoryName(VmxPath(vm))!;
        var text = new StringBuilder();
        foreach (var name in new[] { vm + "-serial.log", "vmware.log" })
        {
            var path = Path.Combine(dir, name);
            if (!File.Exists(path)) continue;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = (int)Math.Min(16384, stream.Length);
            stream.Seek(-length, SeekOrigin.End);
            var buffer = new byte[length];
            _ = stream.Read(buffer, 0, length);
            text.AppendLine("== " + name).AppendLine(Encoding.UTF8.GetString(buffer));
        }
        return Task.FromResult(text.ToString());
    }

    public async Task OpenWindowAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        _ = _runner.RunAsync(new ProcessSpec(Path.Combine(_home!, "vmware.exe"), ["-x", VmxPath(vm)]) { Timeout = TimeSpan.FromSeconds(5) }, CancellationToken.None);
    }

    [GeneratedRegex(@"vmrun version (\d+(\.\d+)+)")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("\"(.*)\"")]
    private static partial Regex QuotedValue();

    [GeneratedRegex(@"^ethernet\d+\.")]
    private static partial Regex Ethernet();
}
