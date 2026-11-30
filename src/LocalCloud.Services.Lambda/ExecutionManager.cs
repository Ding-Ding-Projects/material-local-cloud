using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Lambda;

/// <summary>
/// Owns every running execution environment: starts them, reuses warm ones, ends them when idle,
/// outdated or too slow, and makes sure none outlives the engine.
/// </summary>
internal sealed class ExecutionManager : IDisposable
{
    public const int MaxEnvironments = 256;
    private readonly object _gate = new();
    private readonly List<ExecutionEnvironment> _environments = [];
    private readonly Dictionary<string, ExecutionEnvironment> _byToken = new(StringComparer.Ordinal);

    public ExecutionManager(EngineServices engine)
    {
        Engine = engine;
        Locator = new RuntimeLocator();
        DataFolder = engine.Options.DataFolder;
        Api = new RuntimeApiServer(Find);
        // Folders of environments that an earlier run left behind are of no use to anyone.
        ZipExtractor.DeleteTree(Path.Combine(DataFolder, "lambda", "env"));
    }

    public EngineServices Engine { get; }
    public RuntimeLocator Locator { get; }
    public string DataFolder { get; }
    internal RuntimeApiServer Api { get; }
    public DateTimeOffset Now => Engine.Clock.Now;

    private ExecutionEnvironment? Find(string token)
    {
        lock (_gate) return _byToken.GetValueOrDefault(token);
    }

    /// <summary>The CPU share of the whole machine for a memory size: one vCPU per 1769 MB, never below a quarter vCPU.</summary>
    public double CpuShare(int memoryMb)
    {
        var cores = Environment.ProcessorCount;
        var vcpus = Math.Clamp(memoryMb / 1769d, 0.25, cores);
        return Math.Min(1, vcpus / cores);
    }

    public int LiveCount()
    {
        lock (_gate) return _environments.Count(e => e.Alive);
    }

    public async Task<ExecResult> InvokeAsync(ExecSpec spec, byte[] payload, string requestId, string? clientContext, TimeSpan timeout)
    {
        var (env, created) = Acquire(spec);
        try
        {
            if (created) env.Start();
            if (!await env.Ready)
            {
                var (body, type) = env.InitFailure;
                var log = env.DrainPending();
                Remove(env);
                return new ExecResult { Body = body, FunctionError = "Unhandled", ErrorType = type, Log = log, LogStream = env.LogStream, ColdStart = true };
            }
            var result = await env.RunAsync(new Invocation(requestId, payload, spec.FunctionArn, clientContext), timeout);
            if (env.TemporaryBytes() > spec.EphemeralMb * 1024L * 1024L)
            {
                result.FunctionError = "Unhandled";
                result.ErrorType = "Runtime.DiskFull";
                result.Body = Encoding.UTF8.GetBytes(new JsonObject { ["errorMessage"] = $"RequestId: {requestId} Error: the temporary folder passed {spec.EphemeralMb} MB", ["errorType"] = "Runtime.DiskFull" }.ToJsonString());
                env.Retired = true;
            }
            Release(env, result.TimedOut);
            return result;
        }
        catch
        {
            Remove(env);
            throw;
        }
    }

    private (ExecutionEnvironment Environment, bool Created) Acquire(ExecSpec spec)
    {
        lock (_gate)
        {
            foreach (var e in _environments)
            {
                if (e.Busy || !e.Alive || e.Retired || e.Spec.PoolKey != spec.PoolKey || !e.Ready.IsCompleted) continue;
                e.Busy = true;
                return (e, false);
            }
            if (_environments.Count >= MaxEnvironments)
                throw new AwsException("TooManyRequestsException", "Rate Exceeded.", 429) { Details = { ["Reason"] = "CallerRateLimitExceeded" } };
            var created = new ExecutionEnvironment(this, spec) { Busy = true };
            _environments.Add(created);
            _byToken[created.Token] = created;
            return (created, true);
        }
    }

    private void Release(ExecutionEnvironment env, bool discard)
    {
        lock (_gate)
        {
            env.Busy = false;
            env.LastUsed = Now;
            if (env.Alive && !env.Retired && !discard) return;
        }
        Remove(env);
    }

    private void Remove(ExecutionEnvironment env)
    {
        lock (_gate)
        {
            _environments.Remove(env);
            _byToken.Remove(env.Token);
        }
        env.Kill();
        _ = Task.Run(env.Dispose);
    }

    /// <summary>Ends idle environments of a function and marks busy ones to end when they finish. A null version means every version.</summary>
    public void Retire(string account, string region, string function, string? version)
    {
        List<ExecutionEnvironment> idle = [];
        lock (_gate)
        {
            foreach (var e in _environments.ToList())
            {
                if (e.Spec.Account != account || e.Spec.Region != region || e.Spec.FunctionName != function || (version is not null && e.Spec.Version != version)) continue;
                e.Retired = true;
                if (!e.Busy) idle.Add(e);
            }
        }
        foreach (var e in idle) Remove(e);
    }

    /// <summary>Ends environments that sat idle for too long. Environments kept warm for provisioned concurrency stay.</summary>
    public void Reap(TimeSpan idleFor)
    {
        List<ExecutionEnvironment> stale;
        lock (_gate)
            stale = _environments.Where(e => !e.Busy && (!e.Alive || (!e.Spec.Provisioned && Now - e.LastUsed > idleFor))).ToList();
        foreach (var e in stale) Remove(e);
    }

    /// <summary>Starts or ends warm environments until the count of a pool matches the wish. Returns how many are ready.</summary>
    public async Task<int> EnsureWarmAsync(ExecSpec spec, int wanted)
    {
        List<ExecutionEnvironment> add = [], drop = [];
        lock (_gate)
        {
            var mine = _environments.Where(e => e.Spec.PoolKey == spec.PoolKey && e.Spec.Provisioned && e.Alive && !e.Retired).ToList();
            for (var i = mine.Count; i < wanted && _environments.Count < MaxEnvironments; i++)
            {
                var e = new ExecutionEnvironment(this, spec) { Busy = true };
                _environments.Add(e);
                _byToken[e.Token] = e;
                add.Add(e);
            }
            foreach (var e in mine.Where(e => !e.Busy).Take(Math.Max(0, mine.Count - wanted))) drop.Add(e);
        }
        foreach (var e in drop) Remove(e);
        foreach (var e in add)
        {
            try
            {
                e.Start();
                if (!await e.Ready) { Remove(e); continue; }
                Release(e, false);
            }
            catch (Exception ex) when (ex is AwsException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Remove(e);
            }
        }
        lock (_gate) return _environments.Count(e => e.Spec.PoolKey == spec.PoolKey && e.Spec.Provisioned && e.Alive && !e.Retired && e.Ready.IsCompleted);
    }

    /// <summary>Ends idle warm environments whose pool is no longer wanted.</summary>
    public void DropStaleWarm(HashSet<string> validKeys)
    {
        List<ExecutionEnvironment> stale;
        lock (_gate) stale = _environments.Where(e => e.Spec.Provisioned && !e.Busy && !validKeys.Contains(e.Spec.PoolKey)).ToList();
        foreach (var e in stale) Remove(e);
    }

    public (int Allocated, int Available) WarmCounts(string poolKey)
    {
        lock (_gate)
        {
            var mine = _environments.Where(e => e.Spec.PoolKey == poolKey && e.Spec.Provisioned && e.Alive && !e.Retired && e.Ready.IsCompleted).ToList();
            return (mine.Count, mine.Count(e => !e.Busy));
        }
    }

    public void Dispose()
    {
        List<ExecutionEnvironment> all;
        lock (_gate)
        {
            all = _environments.ToList();
            _environments.Clear();
            _byToken.Clear();
        }
        foreach (var e in all) e.Kill();
        foreach (var e in all) e.Dispose();
        Api.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}
