using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Machines;

/// <summary>VirtualBox through VBoxManage. Guest passwords are passed by file, never on the command line.</summary>
public sealed partial class VirtualBoxDriver : IHypervisorDriver
{
    private const string OwnerKey = "mlc/owner";
    private readonly IProcessRunner _runner;
    private readonly string? _home;
    private readonly Dictionary<string, string> _folders = new(StringComparer.Ordinal);

    public VirtualBoxDriver(IProcessRunner runner, string? home = null)
    {
        _runner = runner;
        _home = home ?? Locate();
    }

    public string Id => "virtualbox";
    public string? GuestToolsIso => _home is null ? null : Existing(Path.Combine(_home, "VBoxGuestAdditions.iso"));

    public static string? Locate()
    {
        var candidates = new List<string>();
        if (Environment.GetEnvironmentVariable("VBOX_MSI_INSTALL_PATH") is { Length: > 0 } msi) candidates.Add(msi);
        foreach (var variable in new[] { "ProgramFiles", "ProgramFiles(x86)" })
            if (Environment.GetEnvironmentVariable(variable) is { Length: > 0 } root) candidates.Add(Path.Combine(root, "Oracle", "VirtualBox"));
        candidates.AddRange(Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator) ?? []);
        return candidates.FirstOrDefault(c => File.Exists(Path.Combine(c, "VBoxManage.exe")));
    }

    private static string? Existing(string path) => File.Exists(path) ? path : null;
    private string Manage => Path.Combine(_home ?? throw new MachineUnavailableException("VirtualBox was not found on this computer."), "VBoxManage.exe");

    public void Register(string vm, string folder) => _folders[vm] = folder;

    public async Task<HypervisorInfo> ProbeAsync(CancellationToken cancel)
    {
        if (_home is null) return new HypervisorInfo(Id, "VirtualBox", "", false, "VirtualBox was not found.");
        var result = await Vb(["--version"], cancel, timeout: TimeSpan.FromSeconds(20));
        var version = VersionPattern().Match(result.Output);
        if (!result.Ok || !version.Success) return new HypervisorInfo(Id, "VirtualBox", "", false, "VBoxManage did not report a version.");
        return new HypervisorInfo(Id, "VirtualBox", version.Groups[1].Value, true, null);
    }

    private Task<ProcessResult> Vb(IReadOnlyList<string> args, CancellationToken cancel, TimeSpan? timeout = null, IReadOnlyList<string>? secrets = null) =>
        _runner.RunAsync(new ProcessSpec(Manage, args) { Timeout = timeout ?? TimeSpan.FromMinutes(3), Secrets = secrets ?? [] }, cancel);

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
        if (await ReadOwnerAsync(vm, cancel) is null) throw new NotOwnedException(vm);
    }

    public async Task<string?> ReadOwnerAsync(string vm, CancellationToken cancel)
    {
        var result = await Vb(["getextradata", vm, OwnerKey], cancel, TimeSpan.FromSeconds(30));
        var match = ExtraValue().Match(result.Output);
        return result.Ok && match.Success ? match.Groups[1].Value.Trim() : null;
    }

    public async Task CreateVmAsync(VmDefinition d, CancellationToken cancel)
    {
        Register(d.Name, d.Directory);
        Directory.CreateDirectory(d.Directory);
        await Require(Vb(["createvm", "--name", d.Name, "--basefolder", d.Directory, "--ostype", d.GuestKind == "windows-client" ? "Windows11_64" : "Windows2019_64", "--register"], cancel), "Creating the machine");
        await Require(Vb(["setextradata", d.Name, OwnerKey, d.Owner], cancel), "Marking the machine");
        await Require(Vb(["modifyvm", d.Name, "--memory", (d.MemoryBytes >> 20).ToString(CultureInfo.InvariantCulture), "--cpus", d.Processors.ToString(CultureInfo.InvariantCulture),
            "--firmware", d.Efi ? "efi" : "bios", "--graphicscontroller", "vboxsvga", "--vram", "16", "--rtc-use-utc", "off", "--audio-driver", "none", "--usb-ohci", "off"], cancel), "Sizing the machine");
        await ApplyNics(d.Name, d.Nics, cancel);
        await Require(Vb(["storagectl", d.Name, "--name", "SATA", "--add", "sata", "--controller", "IntelAhci", "--portcount", "30"], cancel), "Adding the disk controller");
        if (d.RootDiskPath is not null) await Require(Vb(["storageattach", d.Name, "--storagectl", "SATA", "--port", "0", "--device", "0", "--type", "hdd", "--medium", d.RootDiskPath], cancel), "Attaching the disk");
    }

    private async Task ApplyNics(string vm, IReadOnlyList<VmNic> nics, CancellationToken cancel)
    {
        var args = new List<string> { "modifyvm", vm };
        for (var i = 1; i <= 8; i++)
        {
            if (i > nics.Count) { args.AddRange([$"--nic{i}", "none"]); continue; }
            var nic = nics[i - 1];
            args.AddRange([$"--nic{i}", nic.Kind == "nat" ? "nat" : "intnet", $"--nictype{i}", "82540EM", $"--cableconnected{i}", "on"]);
            if (nic.Kind != "nat") args.AddRange([$"--intnet{i}", nic.Segment ?? throw new ArgumentException("A segment card needs a segment.")]);
            if (nic.Mac is { Length: > 0 }) args.AddRange([$"--macaddress{i}", nic.Mac.Replace(":", "")]);
        }
        await Require(Vb(args, cancel), "Configuring the network cards");
    }

    public async Task<VmPower> PowerAsync(string vm, CancellationToken cancel)
    {
        var result = await Vb(["showvminfo", vm, "--machinereadable"], cancel, TimeSpan.FromSeconds(30));
        if (!result.Ok) return VmPower.Missing;
        var match = StateValue().Match(result.Output);
        return match.Success ? match.Groups[1].Value switch
        {
            "running" or "starting" or "stopping" or "paused" or "stuck" => VmPower.Running,
            "saved" => VmPower.Suspended,
            _ => VmPower.Stopped,
        } : VmPower.Missing;
    }

    public async Task StartAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vb(["startvm", vm, "--type", "headless"], cancel, TimeSpan.FromMinutes(5)), "Starting the machine");
    }

    public async Task StopAsync(string vm, bool hard, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vb(["controlvm", vm, hard ? "poweroff" : "acpipowerbutton"], cancel), "Stopping the machine");
    }

    public async Task SuspendAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vb(["controlvm", vm, "savestate"], cancel, TimeSpan.FromMinutes(5)), "Suspending the machine");
    }

    public async Task DeleteVmAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        if (await PowerAsync(vm, cancel) == VmPower.Running) await Require(Vb(["controlvm", vm, "poweroff"], cancel), "Stopping the machine");
        await Require(Vb(["unregistervm", vm, "--delete-all"], cancel, TimeSpan.FromMinutes(5)), "Deleting the machine");
    }

    public async Task ReconfigureAsync(string vm, int processors, long memoryBytes, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vb(["modifyvm", vm, "--memory", (memoryBytes >> 20).ToString(CultureInfo.InvariantCulture), "--cpus", processors.ToString(CultureInfo.InvariantCulture)], cancel), "Resizing the machine");
    }

    public async Task<string> AttachDiskAsync(string vm, string diskPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var info = await Require(Vb(["showvminfo", vm, "--machinereadable"], cancel), "Reading the machine");
        for (var port = 1; port < 30; port++)
        {
            if (info.Output.Contains($"\"SATA-{port}-0\"=", StringComparison.Ordinal) && !info.Output.Contains($"\"SATA-{port}-0\"=\"none\"", StringComparison.Ordinal)) continue;
            await Require(Vb(["storageattach", vm, "--storagectl", "SATA", "--port", port.ToString(CultureInfo.InvariantCulture), "--device", "0", "--type", "hdd", "--medium", diskPath], cancel), "Attaching the disk");
            return $"SATA:{port}";
        }
        throw new MachineUnavailableException("No free disk port remains on this machine.");
    }

    public async Task DetachDiskAsync(string vm, string diskPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var info = await Require(Vb(["showvminfo", vm, "--machinereadable"], cancel), "Reading the machine");
        var match = Regex.Match(info.Output, "\"SATA-(\\d+)-0\"=\"" + Regex.Escape(diskPath.Replace("\\", "\\\\")) + "\"", RegexOptions.IgnoreCase);
        if (!match.Success) return;
        await Require(Vb(["storageattach", vm, "--storagectl", "SATA", "--port", match.Groups[1].Value, "--device", "0", "--medium", "none"], cancel), "Detaching the disk");
    }

    public async Task SetMediaAsync(string vm, string slot, string? isoPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        // A slot is "port" of the IDE-like optical controller; the second controller holds media.
        await Vb(["storagectl", vm, "--name", "OPTICAL", "--add", "sata", "--controller", "IntelAhci", "--portcount", "4"], cancel);
        await Require(Vb(["storageattach", vm, "--storagectl", "OPTICAL", "--port", slot, "--device", "0", "--type", "dvddrive", "--medium", isoPath ?? "emptydrive"], cancel), "Setting the media");
    }

    public async Task SetNicsAsync(string vm, IReadOnlyList<VmNic> nics, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await ApplyNics(vm, nics, cancel);
    }

    public async Task SnapshotAsync(string vm, string snapshot, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vb(["snapshot", vm, "take", snapshot], cancel, TimeSpan.FromMinutes(10)), "Taking the snapshot");
    }

    public async Task DeleteSnapshotAsync(string vm, string snapshot, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        await Require(Vb(["snapshot", vm, "delete", snapshot], cancel, TimeSpan.FromMinutes(10)), "Deleting the snapshot");
    }

    public async Task CloneAsync(string sourceVm, string snapshot, VmDefinition target, bool linked, CancellationToken cancel)
    {
        await Owned(sourceVm, cancel);
        Register(target.Name, target.Directory);
        var args = new List<string> { "clonevm", sourceVm, "--name", target.Name, "--basefolder", target.Directory, "--register", "--options", "keepdisknames" };
        if (snapshot.Length > 0) args.AddRange(["--snapshot", snapshot]);
        if (linked) args.AddRange(["--mode", "machine", "--options", "link"]);
        await Require(Vb(args, cancel, TimeSpan.FromMinutes(30)), "Cloning the machine");
        await Require(Vb(["setextradata", target.Name, OwnerKey, target.Owner], cancel), "Marking the machine");
        await Require(Vb(["modifyvm", target.Name, "--memory", (target.MemoryBytes >> 20).ToString(CultureInfo.InvariantCulture), "--cpus", target.Processors.ToString(CultureInfo.InvariantCulture)], cancel), "Sizing the machine");
        await ApplyNics(target.Name, target.Nics, cancel);
    }

    public async Task CreateDiskAsync(string path, long bytes, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await Require(Vb(["createmedium", "disk", "--filename", path, "--size", Math.Max(1, bytes >> 20).ToString(CultureInfo.InvariantCulture), "--format", "VDI", "--variant", "Standard"], cancel, TimeSpan.FromMinutes(5)), "Creating the disk");
    }

    public async Task CopyDiskAsync(string source, string target, CancellationToken cancel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await Require(Vb(["clonemedium", "disk", source, target, "--format", "VDI"], cancel, TimeSpan.FromMinutes(30)), "Copying the disk");
    }

    public async Task GrowDiskAsync(string path, long bytes, CancellationToken cancel) =>
        await Require(Vb(["modifymedium", "disk", path, "--resize", (bytes >> 20).ToString(CultureInfo.InvariantCulture)], cancel, TimeSpan.FromMinutes(10)), "Growing the disk");

    public async Task DeleteDiskAsync(string path, CancellationToken cancel)
    {
        if (!Naming.IsOwnedName(Path.GetFileName(path))) throw new NotOwnedException(path);
        var result = await Vb(["closemedium", "disk", path, "--delete"], cancel, TimeSpan.FromMinutes(5));
        if (!result.Ok && File.Exists(path)) File.Delete(path);
    }

    /// <summary>Writes the password to a file only this user can read, for the duration of one call.</summary>
    private static async Task<string> PasswordFile(GuestLogin login, CancellationToken cancel)
    {
        var path = Path.Combine(Path.GetTempPath(), "mlc-pw-" + Guid.NewGuid().ToString("N"));
        await using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.None))
            await stream.WriteAsync(Encoding.UTF8.GetBytes(login.Password), cancel);
        if (OperatingSystem.IsWindows())
        {
            var info = new FileInfo(path);
            var security = info.GetAccessControl();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        return path;
    }

    private static void Wipe(string path) { try { File.Delete(path); } catch (IOException) { } }

    public async Task<byte[]> ScreenshotAsync(string vm, GuestLogin login, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var file = Path.Combine(Path.GetTempPath(), "mlc-shot-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            await Require(Vb(["controlvm", vm, "screenshotpng", file], cancel), "Capturing the screen");
            return await File.ReadAllBytesAsync(file, cancel);
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    public async Task<GuestResult> GuestRunAsync(string vm, GuestLogin login, GuestCommand command, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var pw = await PasswordFile(login, cancel);
        try
        {
            var args = new List<string> { "guestcontrol", vm, "run", "--username", login.User, "--passwordfile", pw, "--exe", command.Program, "--wait-stdout", "--wait-stderr",
                "--timeout", ((int)command.Timeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture), "--", command.Program };
            args.AddRange(command.Arguments);
            var result = await _runner.RunAsync(new ProcessSpec(Manage, args) { Timeout = command.Timeout + TimeSpan.FromSeconds(30), StdIn = command.Input, MaxOutputBytes = 1 << 20 }, cancel);
            return new GuestResult(result.TimedOut ? -1 : result.ExitCode, result.Output, result.Error);
        }
        finally { Wipe(pw); }
    }

    public async Task GuestCopyToAsync(string vm, GuestLogin login, string hostPath, string guestPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var pw = await PasswordFile(login, cancel);
        try { await Require(Vb(["guestcontrol", vm, "copyto", "--username", login.User, "--passwordfile", pw, "--target-directory", Path.GetDirectoryName(guestPath)!.Replace('/', '\\'), hostPath], cancel, TimeSpan.FromMinutes(10)), "Copying a file into the machine"); }
        finally { Wipe(pw); }
    }

    public async Task GuestCopyFromAsync(string vm, GuestLogin login, string guestPath, string hostPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var pw = await PasswordFile(login, cancel);
        try { await Require(Vb(["guestcontrol", vm, "copyfrom", "--username", login.User, "--passwordfile", pw, "--target-directory", Path.GetDirectoryName(hostPath)!, guestPath], cancel, TimeSpan.FromMinutes(10)), "Copying a file out of the machine"); }
        finally { Wipe(pw); }
    }

    public async Task<bool> GuestFileExistsAsync(string vm, GuestLogin login, string guestPath, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var pw = await PasswordFile(login, cancel);
        try
        {
            var result = await Vb(["guestcontrol", vm, "stat", "--username", login.User, "--passwordfile", pw, guestPath], cancel, TimeSpan.FromSeconds(60));
            return result.Ok;
        }
        finally { Wipe(pw); }
    }

    public async Task<IReadOnlyList<string>> GuestAddressesAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        var addresses = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            var result = await Vb(["guestproperty", "get", vm, $"/VirtualBox/GuestInfo/Net/{i}/V4/IP"], cancel, TimeSpan.FromSeconds(15));
            var match = PropertyValue().Match(result.Output);
            if (result.Ok && match.Success && System.Net.IPAddress.TryParse(match.Groups[1].Value.Trim(), out var ip)) addresses.Add(ip.ToString());
        }
        return addresses;
    }

    public async Task<bool> GuestToolsReadyAsync(string vm, CancellationToken cancel)
    {
        var result = await Vb(["guestproperty", "get", vm, "/VirtualBox/GuestAdd/Version"], cancel, TimeSpan.FromSeconds(15));
        return result.Ok && PropertyValue().IsMatch(result.Output);
    }

    public async Task<string> LogTailAsync(string vm, CancellationToken cancel)
    {
        var result = await Vb(["showvminfo", vm, "--log", "0"], cancel, TimeSpan.FromSeconds(30));
        var text = result.Output;
        return text.Length > 16384 ? text[^16384..] : text;
    }

    public async Task OpenWindowAsync(string vm, CancellationToken cancel)
    {
        await Owned(vm, cancel);
        _ = Vb(["startvm", vm, "--type", "separate"], CancellationToken.None);
    }

    [GeneratedRegex(@"^(\d+(\.\d+)+)")]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"Value:\s*(.+)")]
    private static partial Regex ExtraValue();

    [GeneratedRegex("VMState=\"(\\w+)\"")]
    private static partial Regex StateValue();

    [GeneratedRegex(@"Value:\s*(.+)")]
    private static partial Regex PropertyValue();
}
