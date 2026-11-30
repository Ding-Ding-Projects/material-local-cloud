using LocalCloud.Core;

namespace LocalCloud.Machines;

public enum VmPower { Missing, Stopped, Running, Suspended }

/// <summary>A network card. Kind is "nat" (outbound only, shared by the hypervisor) or "segment" (a private segment).</summary>
public sealed record VmNic(string Kind, string? Segment, string? Mac = null);

public sealed record VmDefinition(
    string Name, string Directory, int Processors, long MemoryBytes, bool Efi, string GuestKind,
    string Owner, IReadOnlyList<VmNic> Nics, string? RootDiskPath);

public sealed record GuestLogin(string User, string Password);

public sealed record MediaSlot(string Id, string? Path);

/// <summary>
/// The smallest set of operations the machine host needs from a hypervisor. Every method takes a
/// machine name that starts with the ownership prefix, and implementations must refuse to touch a
/// machine that does not carry this host's ownership marker.
/// </summary>
public interface IHypervisorDriver
{
    string Id { get; }
    Task<HypervisorInfo> ProbeAsync(CancellationToken cancel);

    Task CreateVmAsync(VmDefinition definition, CancellationToken cancel);
    Task<VmPower> PowerAsync(string vm, CancellationToken cancel);
    Task StartAsync(string vm, CancellationToken cancel);
    Task StopAsync(string vm, bool hard, CancellationToken cancel);
    Task SuspendAsync(string vm, CancellationToken cancel);
    Task DeleteVmAsync(string vm, CancellationToken cancel);
    Task ReconfigureAsync(string vm, int processors, long memoryBytes, CancellationToken cancel);

    /// <summary>Attaches a disk file to a free port and returns the port, or detaches the file. The machine is powered off.</summary>
    Task<string> AttachDiskAsync(string vm, string diskPath, CancellationToken cancel);
    Task DetachDiskAsync(string vm, string diskPath, CancellationToken cancel);
    Task SetMediaAsync(string vm, string slot, string? isoPath, CancellationToken cancel);
    Task SetNicsAsync(string vm, IReadOnlyList<VmNic> nics, CancellationToken cancel);

    Task SnapshotAsync(string vm, string snapshot, CancellationToken cancel);
    Task DeleteSnapshotAsync(string vm, string snapshot, CancellationToken cancel);
    Task CloneAsync(string sourceVm, string snapshot, VmDefinition target, bool linked, CancellationToken cancel);

    Task CreateDiskAsync(string path, long bytes, CancellationToken cancel);
    Task CopyDiskAsync(string source, string target, CancellationToken cancel);
    Task GrowDiskAsync(string path, long bytes, CancellationToken cancel);
    Task DeleteDiskAsync(string path, CancellationToken cancel);

    Task<byte[]> ScreenshotAsync(string vm, GuestLogin login, CancellationToken cancel);
    Task<GuestResult> GuestRunAsync(string vm, GuestLogin login, GuestCommand command, CancellationToken cancel);
    Task GuestCopyToAsync(string vm, GuestLogin login, string hostPath, string guestPath, CancellationToken cancel);
    Task GuestCopyFromAsync(string vm, GuestLogin login, string guestPath, string hostPath, CancellationToken cancel);
    Task<bool> GuestFileExistsAsync(string vm, GuestLogin login, string guestPath, CancellationToken cancel);
    Task<IReadOnlyList<string>> GuestAddressesAsync(string vm, CancellationToken cancel);
    Task<bool> GuestToolsReadyAsync(string vm, CancellationToken cancel);

    /// <summary>The ownership marker stored inside the machine's own configuration, or null when absent.</summary>
    Task<string?> ReadOwnerAsync(string vm, CancellationToken cancel);
    Task<string> LogTailAsync(string vm, CancellationToken cancel);
    Task OpenWindowAsync(string vm, CancellationToken cancel);

    /// <summary>The path of the first install media tools disc, or null when the hypervisor ships none.</summary>
    string? GuestToolsIso { get; }
}

public sealed class NotOwnedException(string what) : InvalidOperationException($"{what} was not created by this host and will not be touched.");

public sealed class MachineUnavailableException(string message) : InvalidOperationException(message);
