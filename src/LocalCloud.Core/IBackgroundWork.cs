namespace LocalCloud.Core;

/// <summary>A service that also runs a loop, such as expiry, schedules or event polling.</summary>
public interface IBackgroundWork
{
    Task RunAsync(CancellationToken stop);
}
