using System.Text;
using System.Text.Json;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

public enum OperationStatus { Running, Done, Failed, Cancelled }

/// <summary>One long operation: real progress, bounded output, cancel and a checkpoint to resume from.</summary>
public sealed class Operation
{
    public const int MaxLines = 500;
    private readonly List<string> _lines = [];
    public required string Key { get; init; }
    public required string Title { get; init; }
    public bool Resumable { get; init; }
    public OperationStatus Status { get; internal set; } = OperationStatus.Running;
    /// <summary>0 to 1, or null while the amount of work is not known.</summary>
    public double? Progress { get; internal set; }
    public string? Error { get; internal set; }
    public string Checkpoint { get; internal set; } = "";
    public DateTime Started { get; } = DateTime.Now;
    public DateTime? Finished { get; internal set; }
    public CancellationTokenSource Cancel { get; } = new();
    public IReadOnlyList<string> Lines => _lines;
    public TimeSpan Elapsed => (Finished ?? DateTime.Now) - Started;
    public void Log(string line) { lock (_lines) { _lines.Add(line); if (_lines.Count > MaxLines) _lines.RemoveAt(0); } OperationTracker.Raise(); }
}

public sealed record InterruptedOperation(string Key, string Title, string Checkpoint, string At);

/// <summary>
/// Runs long operations where the person started them. A key can run only once at a time, so a second click or a keyboard submit cannot re-enter.
/// A resumable operation saves a checkpoint; if the app closes mid-way the next start offers Resume or Discard.
/// </summary>
public static class OperationTracker
{
    private static readonly List<Operation> Items = [];
    private static string? _file;
    public static IReadOnlyList<Operation> All => Items;
    public static event Action? Changed;
    public static void Raise() => Changed?.Invoke();
    public static void Configure(string folder) { _file = Path.Combine(folder, "operations.json"); }

    public static bool IsRunning(string key) => Items.Any(o => o.Key == key && o.Status == OperationStatus.Running);

    /// <summary>Starts an operation, or returns null when one with this key is already running.</summary>
    public static Operation? Begin(string key, string title, bool resumable = false, string checkpoint = "")
    {
        if (IsRunning(key)) return null;
        var op = new Operation { Key = key, Title = title, Resumable = resumable, Checkpoint = checkpoint };
        Items.Insert(0, op);
        while (Items.Count > 30) Items.RemoveAt(Items.Count - 1);
        if (resumable) Save(op);
        Raise();
        return op;
    }

    public static async Task RunAsync(Operation op, Func<Operation, CancellationToken, Task> work)
    {
        try { await work(op, op.Cancel.Token); op.Status = op.Cancel.IsCancellationRequested ? OperationStatus.Cancelled : OperationStatus.Done; if (op.Status == OperationStatus.Done) op.Progress = 1; }
        catch (OperationCanceledException) { op.Status = OperationStatus.Cancelled; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or LibGit2Sharp.LibGit2SharpException) { op.Status = OperationStatus.Failed; op.Error = e.Message; }
        op.Finished = DateTime.Now;
        if (op.Status is OperationStatus.Done or OperationStatus.Failed) Forget(op.Key); else if (op.Resumable) Save(op);
        Raise();
    }

    public static void Checkpoint(Operation op, string checkpoint) { op.Checkpoint = checkpoint; if (op.Resumable) Save(op); }

    // ---- resume store -------------------------------------------------------------------------------------------------------

    private static List<InterruptedOperation> Read()
    {
        try { return _file is not null && File.Exists(_file) ? JsonSerializer.Deserialize<List<InterruptedOperation>>(File.ReadAllText(_file)) ?? [] : []; }
        catch (Exception e) when (e is IOException or JsonException) { return []; }
    }

    private static void Write(List<InterruptedOperation> list)
    {
        if (_file is null) return;
        try { Directory.CreateDirectory(Path.GetDirectoryName(_file)!); File.WriteAllText(_file, JsonSerializer.Serialize(list)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Save(Operation op) { var l = Read().Where(x => x.Key != op.Key).ToList(); l.Add(new(op.Key, op.Title, op.Checkpoint, DateTime.Now.ToString("o"))); Write(l); }
    public static void Forget(string key) => Write(Read().Where(x => x.Key != key).ToList());

    /// <summary>Operations that did not finish before the app closed, minus any that are running now.</summary>
    public static IReadOnlyList<InterruptedOperation> Interrupted() => Read().Where(x => !IsRunning(x.Key)).ToList();
}

/// <summary>Text for the hand-off to a local coding assistant. It names the real situation and forbids the remedies that lose work.</summary>
public static class RecoveryHandOff
{
    public static readonly string[] Forbidden = ["force-pushing", "rewriting commits that were already pushed", "switching or deleting branches", "deleting the data folder", "discarding uncommitted changes"];

    public static string Build(string appName, Operation op)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"The operation \"{op.Title}\" in {appName} stopped with this error:");
        sb.AppendLine(op.Error ?? "(no error text)");
        sb.AppendLine();
        sb.AppendLine($"It ran for {op.Elapsed:mm\\:ss} and reached {(op.Progress is { } p ? (int)(p * 100) + " percent" : "an unknown point")}. The last checkpoint is: {(op.Checkpoint.Length > 0 ? op.Checkpoint : "none")}.");
        sb.AppendLine("Please diagnose the cause and fix it. Keep all of the person's work. Do not use any of these: " + string.Join(", ", Forbidden) + ".");
        sb.AppendLine("Report what you changed and how to run the operation again.");
        return sb.ToString();
    }
}

[FeatureAttach(35)]
public static class ProgressFeature
{
    public static void Attach(PageContext context)
    {
        OperationTracker.Configure(context.Settings.Folder);
        PaletteRegistry.AddSetting(context, "operations", "ops.page", "operations");
        PaletteRegistry.Add("cmd.ops", "ops.cmd", "palette.group.command", 0xe887, () => context.Open("operations"));
    }
}

/// <summary>The real long operation this app offers for trying the surfaces: hash every file in a folder, reporting each one, with a resume point.</summary>
public static class ProfileVerify
{
    public const string Key = "verify-profile";

    public static List<string> Files(string folder, bool includeGit) =>
        Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => includeGit || !f.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    /// <summary>Hashes the files in order. The checkpoint is the number already done, so a resume continues rather than starts over.</summary>
    public static async Task Run(Operation op, CancellationToken ct, string folder, bool includeGit, int start = 0, bool failAt = false)
    {
        var files = Files(folder, includeGit);
        op.Log($"{files.Count} files in {folder}" + (includeGit ? " (including version history)" : ""));
        for (var i = Math.Clamp(start, 0, files.Count); i < files.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (failAt && i == Math.Min(2, files.Count - 1)) throw new IOException("The check was made to fail here on purpose.");
            try { op.Log((await Task.Run(() => FolderMover.Hash(files[i]), ct))[..12] + "  " + Path.GetRelativePath(folder, files[i])); }
            catch (IOException) { op.Log("(in use, skipped)  " + Path.GetRelativePath(folder, files[i])); }
            op.Progress = (i + 1.0) / files.Count;
            OperationTracker.Checkpoint(op, (i + 1).ToString());
            await Task.Delay(15, ct);
        }
        op.Log("Done.");
    }
}
