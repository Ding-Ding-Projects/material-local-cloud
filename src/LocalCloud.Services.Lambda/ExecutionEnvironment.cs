#pragma warning disable CA1416 // The engine ships for Windows only; job objects are how function trees are bounded.
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using LocalCloud.Core;

namespace LocalCloud.Services.Lambda;

/// <summary>Everything needed to start and describe one execution environment.</summary>
public sealed class ExecSpec
{
    public required string Account { get; init; }
    public required string Region { get; init; }
    public required string FunctionName { get; init; }
    public required string Version { get; init; }
    public required string FunctionArn { get; init; }
    public required string Handler { get; init; }
    public required string PoolKey { get; init; }
    public required string CodeDir { get; init; }
    public string? OptDir { get; init; }
    public required string LogGroup { get; init; }
    public required RuntimeSpec Runtime { get; init; }
    public required int MemoryMb { get; init; }
    public required int TimeoutSeconds { get; init; }
    public required int EphemeralMb { get; init; }
    public required IReadOnlyDictionary<string, string> Environment { get; init; }

    /// <summary>Creates the temporary credentials of the execution role. Called once for each new environment.</summary>
    public required Func<(string KeyId, string Secret, string Token)> Credentials { get; init; }
    public bool Provisioned { get; init; }
}

public sealed class ExecResult
{
    public byte[] Body { get; set; } = [];

    /// <summary>Handled when the runtime caught the error, Unhandled when it did not (crash, timeout, initialization).</summary>
    public string? FunctionError { get; set; }
    public string? ErrorType { get; set; }
    public string Log { get; set; } = "";
    public double DurationMs { get; set; }
    public double InitMs { get; set; }
    public long PeakMemoryBytes { get; set; }
    public bool ColdStart { get; set; }
    public bool TimedOut { get; set; }
    public bool ResponseTooLarge { get; set; }
    public string LogStream { get; set; } = "";
}

internal sealed class Invocation(string requestId, byte[] payload, string functionArn, string? clientContext)
{
    public string RequestId { get; } = requestId;
    public byte[] Payload { get; } = payload;
    public string FunctionArn { get; } = functionArn;
    public string? ClientContext { get; } = clientContext;
    public long DeadlineMs { get; set; }
    public StringBuilder Log { get; } = new();
    public TaskCompletionSource<Completion> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource EndMarker { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

internal sealed record Completion(byte[] Body, string? ErrorType, bool Posted, bool TooLarge = false);

/// <summary>One child process that runs a function, in its own job object, folder and environment.</summary>
internal sealed class ExecutionEnvironment : IDisposable
{
    private const int MaxLogBytes = 256 * 1024;
    public const int MaxResponseBytes = 7 * 1024 * 1024;

    private readonly ExecutionManager _owner;
    private readonly Channel<Invocation> _inbox = Channel.CreateUnbounded<Invocation>();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly StringBuilder _pending = new();
    private readonly Queue<string> _stderrTail = new();
    private readonly Stopwatch _age = Stopwatch.StartNew();
    private Process? _process;
    private JobObject? _job;
    private Invocation? _current;
    private int _dead;
    private double _initMs;
    private bool _firstInvocation = true;
    private byte[] _initError = [];
    private string? _initErrorType;

    public ExecutionEnvironment(ExecutionManager owner, ExecSpec spec)
    {
        _owner = owner;
        Spec = spec;
        Token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        Id = Guid.NewGuid().ToString("N")[..12];
        var now = owner.Now;
        LogStream = $"{now:yyyy/MM/dd}/[{spec.Version}]{Guid.NewGuid():N}";
        Folder = Path.Combine(owner.DataFolder, "lambda", "env", Id);
        LastUsed = now;
    }

    public ExecSpec Spec { get; }
    public string Id { get; }
    public string Token { get; }
    public string Folder { get; }
    public string LogStream { get; }
    public DateTimeOffset LastUsed { get; set; }
    public bool Busy { get; set; }
    public bool Retired { get; set; }
    public bool Alive => Volatile.Read(ref _dead) == 0;
    public Task<bool> Ready => _ready.Task;

    public void Start()
    {
        var (program, arguments, runtimeDirectory) = _owner.Locator.CommandFor(Spec.Runtime, _owner.DataFolder);
        var temp = Path.Combine(Folder, "tmp");
        var home = Path.Combine(Folder, "home");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(home);
        var (keyId, secret, token) = Spec.Credentials();

        var info = new ProcessStartInfo(program)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Spec.CodeDir,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        // The child starts from nothing: no variable of the engine or the user reaches a function.
        info.Environment.Clear();
        var system = System.Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = system, ["windir"] = system,
            ["PATH"] = runtimeDirectory + Path.PathSeparator + Path.Combine(system, "System32"),
            ["TEMP"] = temp, ["TMP"] = temp, ["TMPDIR"] = temp, ["HOME"] = home, ["USERPROFILE"] = home,
            ["TZ"] = ":UTC", ["LANG"] = "en_US.UTF-8", ["PYTHONUTF8"] = "1", ["PYTHONUNBUFFERED"] = "1", ["PYTHONDONTWRITEBYTECODE"] = "1",
            ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_gcServer"] = "0", ["DOTNET_TieredPGO"] = "0",
            ["AWS_ENDPOINT_URL"] = _owner.Engine.Options.BaseUrl, ["AWS_EC2_METADATA_DISABLED"] = "true",
        };
        foreach (var (k, v) in Spec.Environment) variables[k] = v;
        var reserved = new Dictionary<string, string>
        {
            ["AWS_REGION"] = Spec.Region, ["AWS_DEFAULT_REGION"] = Spec.Region, ["AWS_EXECUTION_ENV"] = "AWS_Lambda_" + Spec.Runtime.Identifier,
            ["AWS_LAMBDA_FUNCTION_NAME"] = Spec.FunctionName, ["AWS_LAMBDA_FUNCTION_VERSION"] = Spec.Version,
            ["AWS_LAMBDA_FUNCTION_MEMORY_SIZE"] = Spec.MemoryMb.ToString(CultureInfo.InvariantCulture),
            ["AWS_LAMBDA_LOG_GROUP_NAME"] = Spec.LogGroup, ["AWS_LAMBDA_LOG_STREAM_NAME"] = LogStream,
            ["AWS_LAMBDA_INITIALIZATION_TYPE"] = Spec.Provisioned ? "provisioned-concurrency" : "on-demand",
            ["AWS_LAMBDA_RUNTIME_API"] = $"127.0.0.1:{_owner.Api.Port}/{Token}", ["LAMBDA_TASK_ROOT"] = Spec.CodeDir,
            ["LAMBDA_RUNTIME_DIR"] = _owner.Locator.BootstrapFolder, ["_HANDLER"] = Spec.Handler,
            ["AWS_ACCESS_KEY_ID"] = keyId, ["AWS_SECRET_ACCESS_KEY"] = secret, ["AWS_SESSION_TOKEN"] = token,
        };
        if (Spec.OptDir is { } opt)
        {
            reserved["AWS_LAMBDA_OPT_DIR"] = opt;
            variables["NODE_PATH"] = Path.Combine(opt, "nodejs", "node_modules");
        }
        foreach (var (k, v) in reserved) variables[k] = v;
        foreach (var (k, v) in variables) info.Environment[k] = v;

        // Windows counts committed memory, runtime included, so the limit is the memory size plus a fixed runtime allowance.
        _job = new JobObject((Spec.MemoryMb + Spec.Runtime.MemoryAllowanceMb) * 1024L * 1024L, 64);
        _process = new Process { StartInfo = info, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, e) => OnLine(e.Data, false);
        _process.ErrorDataReceived += (_, e) => OnLine(e.Data, true);
        _process.Exited += (_, _) => OnExited();
        try
        {
            _process.Start();
            _job.Assign(_process);
        }
        catch
        {
            Kill();
            throw;
        }
        _process.StandardInput.Close();
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _ = Task.Run(async () =>
        {
            // The runtime reports ready when it first asks for work. Initialization has its own limit.
            var done = await Task.WhenAny(_ready.Task, Task.Delay(TimeSpan.FromSeconds(30)));
            if (done != _ready.Task)
            {
                _initError = Encoding.UTF8.GetBytes(new JsonObject { ["errorMessage"] = "Initialization took longer than 30 seconds.", ["errorType"] = "Runtime.InitTimeout" }.ToJsonString());
                _initErrorType = "Runtime.InitTimeout";
                _ready.TrySetResult(false);
                Kill();
            }
        });
    }

    public string DrainPending()
    {
        lock (_pending) { var text = _pending.ToString(); _pending.Clear(); return text; }
    }

    public (byte[] Body, string Type) InitFailure => (_initError, _initErrorType ?? "Runtime.InitError");

    // Called by the Runtime API.
    public async Task<Invocation?> NextAsync(CancellationToken cancel)
    {
        if (_ready.TrySetResult(true))
        {
            _initMs = _age.Elapsed.TotalMilliseconds;
            try { _job?.CapCpu(_owner.CpuShare(Spec.MemoryMb)); } catch (InvalidOperationException) { }
        }
        try { return await _inbox.Reader.ReadAsync(cancel); }
        catch (ChannelClosedException) { return null; }
    }

    public void InitError(byte[] body, string? type)
    {
        _initError = body;
        _initErrorType = type;
        _ready.TrySetResult(false);
        Kill();
    }

    public void Complete(string requestId, byte[] body, string? errorType, bool tooLarge)
    {
        if (_current is { } current && current.RequestId == requestId) current.Done.TrySetResult(new Completion(body, errorType, true, tooLarge));
    }

    private void OnLine(string? line, bool stderr)
    {
        if (line is null) return;
        if (!stderr && line.StartsWith("\u0001MLC-END ", StringComparison.Ordinal))
        {
            if (Volatile.Read(ref _current) is { } cur && cur.RequestId == line[9..]) cur.EndMarker.TrySetResult();
            return;
        }
        if (stderr) lock (_stderrTail) { _stderrTail.Enqueue(line); if (_stderrTail.Count > 12) _stderrTail.Dequeue(); }
        var target = Volatile.Read(ref _current)?.Log ?? _pending;
        lock (target)
            if (target.Length < MaxLogBytes) target.Append(line).Append('\n');
    }

    private void OnExited()
    {
        var already = Interlocked.Exchange(ref _dead, 1) == 1;
        _inbox.Writer.TryComplete();
        var code = 0;
        try { code = _process!.ExitCode; } catch (InvalidOperationException) { }
        if (!_ready.Task.IsCompleted)
        {
            string tail;
            lock (_stderrTail) tail = string.Join("\n", _stderrTail);
            _initError = Encoding.UTF8.GetBytes(new JsonObject { ["errorMessage"] = $"Runtime exited with error: exit status {code}. {tail}".Trim(), ["errorType"] = "Runtime.ExitError" }.ToJsonString());
            _initErrorType = "Runtime.ExitError";
            _ready.TrySetResult(false);
        }
        if (_current is { } current)
        {
            var peak = _job?.PeakMemory() ?? 0;
            var limit = (Spec.MemoryMb + Spec.Runtime.MemoryAllowanceMb) * 1024L * 1024L;
            var type = peak >= limit * 0.9 ? "Runtime.OutOfMemory" : "Runtime.ExitError";
            var message = type == "Runtime.OutOfMemory"
                ? $"RequestId: {current.RequestId} Error: Runtime exited with error: out of memory (limit {Spec.MemoryMb} MB)"
                : $"RequestId: {current.RequestId} Error: Runtime exited with error: exit status {code}";
            current.Done.TrySetResult(new Completion(Encoding.UTF8.GetBytes(new JsonObject { ["errorMessage"] = message, ["errorType"] = type }.ToJsonString()), type, false));
        }
        _ = already;
    }

    public async Task<ExecResult> RunAsync(Invocation invocation, TimeSpan timeout)
    {
        var cold = _firstInvocation;
        _firstInvocation = false;
        lock (_pending) { invocation.Log.Append(_pending); _pending.Clear(); }
        Volatile.Write(ref _current, invocation);
        invocation.DeadlineMs = DateTimeOffset.UtcNow.Add(timeout).ToUnixTimeMilliseconds();
        var watch = Stopwatch.StartNew();
        _inbox.Writer.TryWrite(invocation);
        var finished = await Task.WhenAny(invocation.Done.Task, Task.Delay(timeout));
        var result = new ExecResult { ColdStart = cold, InitMs = cold ? _initMs : 0, LogStream = LogStream };
        if (finished != invocation.Done.Task)
        {
            result.TimedOut = true;
            var seconds = timeout.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture);
            result.Body = Encoding.UTF8.GetBytes(new JsonObject { ["errorMessage"] = $"{_owner.Now:yyyy-MM-dd'T'HH:mm:ss.fff'Z'} {invocation.RequestId} Task timed out after {seconds} seconds" }.ToJsonString());
            result.FunctionError = "Unhandled";
            result.ErrorType = "Sandbox.Timedout";
            result.PeakMemoryBytes = _job?.PeakMemory() ?? 0;
            Kill();
        }
        else
        {
            var completion = await invocation.Done.Task;
            if (completion.Posted) await Task.WhenAny(invocation.EndMarker.Task, Task.Delay(1500));
            result.Body = completion.Body;
            result.ErrorType = completion.ErrorType;
            result.FunctionError = completion.ErrorType is null ? null : completion.Posted ? "Handled" : "Unhandled";
            result.ResponseTooLarge = completion.TooLarge;
            result.PeakMemoryBytes = _job?.PeakMemory() ?? 0;
        }
        watch.Stop();
        result.DurationMs = watch.Elapsed.TotalMilliseconds;
        Volatile.Write(ref _current, null);
        lock (invocation.Log) result.Log = invocation.Log.ToString();
        return result;
    }

    /// <summary>Ends the process and everything it started.</summary>
    public void Kill()
    {
        Interlocked.Exchange(ref _dead, 1);
        _inbox.Writer.TryComplete();
        try { _job?.Terminate(); } catch (InvalidOperationException) { }
        try { if (_process is { HasExited: false }) _process.Kill(true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        Kill();
        try { _process?.WaitForExit(3000); } catch (InvalidOperationException) { }
        _job?.Dispose();
        _process?.Dispose();
        ZipExtractor.DeleteTree(Folder);
    }

    /// <summary>Size of the temporary folder, for the ephemeral storage check.</summary>
    public long TemporaryBytes()
    {
        var temp = Path.Combine(Folder, "tmp");
        try { return Directory.Exists(temp) ? Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length) : 0; }
        catch (IOException) { return 0; }
    }
}
