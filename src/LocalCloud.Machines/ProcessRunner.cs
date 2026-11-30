using System.Diagnostics;
using System.Text;

namespace LocalCloud.Machines;

/// <summary>One external program call. Arguments are an array and are never passed through a shell.</summary>
public sealed record ProcessSpec(string File, IReadOnlyList<string> Args)
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);
    public string? StdIn { get; init; }
    public int MaxOutputBytes { get; init; } = 1 << 20;
    public string? WorkingDirectory { get; init; }

    /// <summary>Values that must never reach a log line, even when they appear in an argument.</summary>
    public IReadOnlyList<string> Secrets { get; init; } = [];
}

public sealed record ProcessResult(int ExitCode, string Output, string Error, bool TimedOut, bool Truncated)
{
    public bool Ok => ExitCode == 0 && !TimedOut;
}

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancel);
}

/// <summary>Records every call with secrets removed, so a log can be shown to a person.</summary>
public sealed class CommandLog
{
    private readonly object _lock = new();
    private readonly List<string> _lines = [];
    public IReadOnlyList<string> Lines { get { lock (_lock) return [.. _lines]; } }

    public void Add(ProcessSpec spec, ProcessResult? result)
    {
        var text = Redact(spec.File + " " + string.Join(' ', spec.Args.Select(a => a.Contains(' ') ? '"' + a + '"' : a)), spec.Secrets)
            + (result is null ? "" : $" => {result.ExitCode}{(result.TimedOut ? " (timed out)" : "")}");
        lock (_lock) { _lines.Add(text); if (_lines.Count > 2000) _lines.RemoveRange(0, 500); }
    }

    public static string Redact(string text, IReadOnlyList<string> secrets)
    {
        foreach (var secret in secrets) if (secret.Length > 0) text = text.Replace(secret, "***", StringComparison.Ordinal);
        return text;
    }
}

public sealed class ProcessRunner(CommandLog? log = null) : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(spec.File)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = spec.StdIn is not null,
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = spec.WorkingDirectory ?? "",
        };
        foreach (var arg in spec.Args) info.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = info };
        var output = new BoundedText(spec.MaxOutputBytes);
        var error = new BoundedText(spec.MaxOutputBytes);
        try { process.Start(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            var failed = new ProcessResult(-1, "", ex.Message, false, false);
            log?.Add(spec, failed);
            return failed;
        }
        var readers = new[]
        {
            Pump(process.StandardOutput, output), Pump(process.StandardError, error),
        };
        if (spec.StdIn is not null)
        {
            await process.StandardInput.WriteAsync(spec.StdIn).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(spec.Timeout);
        var timedOut = false;
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            timedOut = !cancel.IsCancellationRequested;
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (!timedOut) { log?.Add(spec, null); throw; }
        }
        try { await Task.WhenAll(readers).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch (TimeoutException) { }
        var result = new ProcessResult(timedOut ? -1 : process.ExitCode, output.ToString(), error.ToString(), timedOut, output.Truncated || error.Truncated);
        log?.Add(spec, result);
        return result;
    }

    private static async Task Pump(StreamReader reader, BoundedText sink)
    {
        var buffer = new char[4096];
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0) sink.Append(buffer, read);
    }

    private sealed class BoundedText(int max)
    {
        private readonly StringBuilder _text = new();
        public bool Truncated { get; private set; }
        public void Append(char[] buffer, int count)
        {
            if (_text.Length >= max) { Truncated = true; return; }
            var take = Math.Min(count, max - _text.Length);
            _text.Append(buffer, 0, take);
            if (take < count) Truncated = true;
        }
        public override string ToString() => _text.ToString();
    }
}
