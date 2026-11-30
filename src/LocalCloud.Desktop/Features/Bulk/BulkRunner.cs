namespace LocalCloud.Desktop.Features;

/// <summary>The outcome for one item of a bulk action.</summary>
public sealed record BulkItemResult<T>(T Item, bool Succeeded, string? Error, bool Skipped);

/// <summary>The summary of a whole bulk action.</summary>
public sealed record BulkResult<T>(IReadOnlyList<BulkItemResult<T>> Items, bool Cancelled)
{
    public int Succeeded => Items.Count(i => i.Succeeded);
    public int Failed => Items.Count(i => !i.Succeeded && !i.Skipped);
    public int Skipped => Items.Count(i => i.Skipped);
    public IEnumerable<BulkItemResult<T>> Failures => Items.Where(i => !i.Succeeded && !i.Skipped);
}

/// <summary>
/// Runs one action over many selected items. Errors never stop the run: every failure is recorded with its reason, and
/// cancelling marks the remaining items as skipped so the summary always accounts for every selected item.
/// </summary>
public static class BulkRunner
{
    public static async Task<BulkResult<T>> RunAsync<T>(IReadOnlyList<T> items, Func<T, CancellationToken, Task> action, IProgress<(int Done, int Total)>? progress = null, CancellationToken cancellation = default)
    {
        var results = new List<BulkItemResult<T>>(items.Count);
        var cancelled = false;
        for (var i = 0; i < items.Count; i++)
        {
            if (cancellation.IsCancellationRequested) { cancelled = true; results.Add(new(items[i], false, null, true)); continue; }
            try { await action(items[i], cancellation); results.Add(new(items[i], true, null, false)); }
            catch (OperationCanceledException) { cancelled = true; results.Add(new(items[i], false, null, true)); }
            catch (Exception e) { results.Add(new(items[i], false, e.Message, false)); }
            progress?.Report((i + 1, items.Count));
        }
        return new(results, cancelled);
    }

    /// <summary>The selection after select-all, clear or invert over the items currently shown.</summary>
    public static HashSet<string> Select(IEnumerable<string> shown, HashSet<string> current, string mode) => mode switch
    {
        "all" => new HashSet<string>(shown),
        "none" => [],
        "invert" => new HashSet<string>(shown.Where(s => !current.Contains(s))),
        _ => throw new ArgumentException("Unknown selection mode: " + mode, nameof(mode)),
    };
}
