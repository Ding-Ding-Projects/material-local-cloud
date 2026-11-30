namespace LocalCloud.Core;

/// <summary>
/// Runs virtual machines for the compute service. The compute service owns all AWS-shaped state;
/// a host owns only machines, disks and networks whose identifiers it created and recorded.
/// </summary>
public interface IMachineHost
{
    /// <summary>The hypervisors found on this computer, best first, with the reason when one cannot be used.</summary>
    Task<IReadOnlyList<HypervisorInfo>> ProbeAsync(CancellationToken cancel);

    /// <summary>Memory, processors and disk that machines may still use without starving this computer.</summary>
    Task<HostCapacity> CapacityAsync(CancellationToken cancel);

    Task<DiskInfo> CreateDiskAsync(DiskRequest request, CancellationToken cancel);
    Task<DiskInfo> CloneDiskAsync(string diskId, string newDiskId, bool linked, CancellationToken cancel);
    Task GrowDiskAsync(string diskId, long bytes, CancellationToken cancel);
    Task DeleteDiskAsync(string diskId, CancellationToken cancel);

    /// <summary>A private network segment. Machines on different networks cannot reach each other.</summary>
    Task<NetworkInfo> CreateNetworkAsync(NetworkRequest request, CancellationToken cancel);
    Task DeleteNetworkAsync(string networkId, CancellationToken cancel);

    /// <summary>Replaces the rules of one interface. Traffic without a rule is dropped.</summary>
    Task ApplyRulesAsync(string machineId, string interfaceId, IReadOnlyList<NetworkRule> rules, CancellationToken cancel);

    Task<MachineInfo> CreateAsync(MachineRequest request, IProgress<MachineProgress> progress, CancellationToken cancel);
    Task StartAsync(string machineId, CancellationToken cancel);

    /// <summary>Asks the guest to shut down, then powers off when force is set or the guest does not answer.</summary>
    Task StopAsync(string machineId, bool force, CancellationToken cancel);
    Task RebootAsync(string machineId, CancellationToken cancel);
    Task HibernateAsync(string machineId, CancellationToken cancel);
    Task DeleteAsync(string machineId, CancellationToken cancel);
    Task ResizeAsync(string machineId, int processors, long memoryBytes, CancellationToken cancel);
    Task AttachDiskAsync(string machineId, string diskId, string device, bool deleteOnTermination, CancellationToken cancel);
    Task DetachDiskAsync(string machineId, string diskId, bool force, CancellationToken cancel);
    Task SnapshotDiskAsync(string diskId, string snapshotId, CancellationToken cancel);
    Task<DiskInfo> DiskFromSnapshotAsync(string snapshotId, string newDiskId, CancellationToken cancel);
    Task DeleteSnapshotAsync(string snapshotId, CancellationToken cancel);

    Task<MachineInfo?> GetAsync(string machineId, CancellationToken cancel);
    Task<IReadOnlyList<MachineInfo>> ListAsync(CancellationToken cancel);
    Task<byte[]> ScreenshotAsync(string machineId, CancellationToken cancel);
    Task<string> ConsoleTextAsync(string machineId, CancellationToken cancel);
    Task<MachineMetrics> MetricsAsync(string machineId, CancellationToken cancel);
    Task<GuestResult> RunInGuestAsync(string machineId, GuestCommand command, CancellationToken cancel);

    /// <summary>Opens a window for the person, such as remote desktop or the machine console.</summary>
    Task OpenConsoleAsync(string machineId, CancellationToken cancel);

    event Action<MachineInfo>? Changed;
}

public sealed record HypervisorInfo(string Id, string Name, string Version, bool Usable, string? Reason);
public sealed record HostCapacity(int Processors, long MemoryBytes, long DiskBytes);
public sealed record DiskRequest(string DiskId, long Bytes, string? FromSnapshotId = null);
public sealed record DiskInfo(string DiskId, long Bytes, long BytesOnDisk);
public sealed record NetworkRequest(string NetworkId, string Cidr, bool InternetAccess);
public sealed record NetworkInfo(string NetworkId, string Cidr, string Gateway);
public sealed record NetworkRule(bool Ingress, string Protocol, int FromPort, int ToPort, string Cidr);
public sealed record NetworkAttachment(string InterfaceId, string NetworkId, string PrivateIp, string MacAddress);

/// <summary>What an image installs. Media always comes from a file the person chose; nothing is downloaded silently.</summary>
public sealed record ImageSource(string Kind, string? IsoPath, string? Edition, string? SnapshotId, string Platform);

public sealed record MachineRequest
{
    public required string MachineId { get; init; }
    public required string Name { get; init; }
    public required ImageSource Image { get; init; }
    public required int Processors { get; init; }
    public required long MemoryBytes { get; init; }
    public required string RootDiskId { get; init; }
    public required long RootDiskBytes { get; init; }
    public IReadOnlyList<(string DiskId, string Device, bool DeleteOnTermination)> Disks { get; init; } = [];
    public IReadOnlyList<NetworkAttachment> Interfaces { get; init; } = [];
    public string? Hypervisor { get; init; }
    public string? UserData { get; init; }

    /// <summary>OpenSSH public key placed in the guest for the administrator.</summary>
    public string? PublicKey { get; init; }

    /// <summary>Administrator password for the guest. The host keeps it sealed and never logs it.</summary>
    public string? Password { get; init; }

    /// <summary>Address the guest uses for instance metadata, and the token that proves which machine asks.</summary>
    public string? MetadataToken { get; init; }
}

public sealed record MachineProgress(string Stage, double? Percent, string Detail);
public sealed record MachineInfo(string MachineId, string State, string Hypervisor, string? HostAddress, IReadOnlyList<string> GuestAddresses, DateTimeOffset? Started, string? Error, bool GuestReady);
public sealed record MachineMetrics(double ProcessorPercent, double NetworkInBytes, double NetworkOutBytes, double DiskReadBytes, double DiskWriteBytes, bool SystemOk, bool GuestOk);
public sealed record GuestCommand(string Program, IReadOnlyList<string> Arguments, string? Input, TimeSpan Timeout);
public sealed record GuestResult(int ExitCode, string Output, string Error);
