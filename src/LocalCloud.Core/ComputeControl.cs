namespace LocalCloud.Core;

/// <summary>What another service needs to launch and watch virtual machines; shared with engine.Share.</summary>
public interface IComputeControl
{
    Task<IReadOnlyList<string>> LaunchAsync(Principal caller, string account, string region, ComputeLaunch launch, CancellationToken cancel);
    Task TerminateAsync(Principal caller, string account, string region, IReadOnlyList<string> instanceIds, CancellationToken cancel);

    /// <summary>States of the named instances; an instance that no longer exists is reported as terminated.</summary>
    IReadOnlyList<ComputeInstance> Describe(string account, string region, IReadOnlyList<string> instanceIds);
}

public sealed record ComputeLaunch
{
    public required string LaunchTemplateId { get; init; }
    public string Version { get; init; } = "$Default";
    public IReadOnlyList<string> SubnetIds { get; init; } = [];
    public int Count { get; init; } = 1;
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
    public string? InstanceType { get; init; }
    public string? ClientToken { get; init; }
}

public sealed record ComputeInstance(string InstanceId, string State, string? AvailabilityZone, string? SubnetId, bool SystemOk, bool GuestOk, DateTimeOffset? Launched);
