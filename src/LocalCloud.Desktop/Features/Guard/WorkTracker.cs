namespace LocalCloud.Desktop.Features.Guard;

/// <summary>
/// Pages report long operations and unsaved edits here. The close prompt reads it, and "stop safely" cancels it.
/// <code>using var work = WorkTracker.Begin("Uploading backup.zip"); await Upload(work.Cancel);</code>
/// </summary>
public static class WorkTracker
{
    private static readonly object Gate = new();
    private static readonly List<Work> Running = [];
    private static readonly HashSet<string> Unsaved = new(StringComparer.Ordinal);

    public sealed class Work(string label) : IDisposable
    {
        private readonly CancellationTokenSource _cancel = new();
        public string Label { get; } = label;
        public CancellationToken Cancel => _cancel.Token;
        internal void Request() { try { _cancel.Cancel(); } catch (ObjectDisposedException) { } }
        public void Dispose()
        {
            lock (Gate) Running.Remove(this);
            _cancel.Dispose();
        }
    }

    public static Work Begin(string label)
    {
        var work = new Work(label);
        lock (Gate) Running.Add(work);
        return work;
    }

    public static int RunningCount { get { lock (Gate) return Running.Count; } }
    public static IReadOnlyList<string> Labels { get { lock (Gate) return Running.Select(w => w.Label).ToList(); } }

    /// <summary>A page holds edits that are not saved yet. Call again with false once they are.</summary>
    public static void SetUnsaved(string key, bool unsaved)
    {
        lock (Gate) { if (unsaved) Unsaved.Add(key); else Unsaved.Remove(key); }
    }

    public static int UnsavedCount { get { lock (Gate) return Unsaved.Count; } }

    /// <summary>Asks every running operation to stop, then waits up to the limit for them to finish.</summary>
    public static async Task<bool> StopAllAsync(TimeSpan limit)
    {
        List<Work> snapshot;
        lock (Gate) snapshot = [.. Running];
        foreach (var w in snapshot) w.Request();
        var until = DateTime.UtcNow + limit;
        while (RunningCount > 0 && DateTime.UtcNow < until) await Task.Delay(100);
        return RunningCount == 0;
    }
}
