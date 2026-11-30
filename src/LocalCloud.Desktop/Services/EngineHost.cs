using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Services;

public enum EngineState { Stopped, Starting, Running, Stopping, Failed }

/// <summary>One engine connection for the whole window: start, stop, restart and a health poll.</summary>
public sealed class EngineHost : IDisposable
{
    private readonly Settings _settings;
    private readonly System.Windows.Threading.DispatcherTimer _timer;
    private EngineClient? _client;
    private bool _busy;

    public EngineHost(Settings settings)
    {
        _settings = settings;
        _timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await PollAsync();
    }

    public event Action? Changed;
    public EngineState State { get; private set; } = EngineState.Stopped;
    public string? Error { get; private set; }
    public EngineConnection? Connection { get; private set; }
    public EngineClient? Client => _client;
    public JsonObject? Health { get; private set; }

    public string DataFolder => LocalCloud.Desktop.Shell.LaunchOptions.EngineData ?? (LocalCloud.Desktop.Shell.LaunchOptions.Profile is { } p ? Path.Combine(p, "engine") : null) ?? _settings.GetString("engine.data", EngineConnection.DefaultDataFolder);
    public int Port => _settings.GetInt("engine.port", 4566);
    public string IamMode => _settings.GetString("engine.iam", "Enforce");
    /// <summary>The region calls are signed for. A person's choice in the title bar wins over the engine's default.</summary>
    public string Region => _settings.GetString("region", "") is { Length: > 0 } r ? r : Connection?.Region ?? "us-east-1";
    public bool CanStart => EngineProcess.FindExecutable() is not null;

    public void Begin()
    {
        _timer.Start();
        _ = PollAsync();
    }

    public async Task PollAsync()
    {
        if (_busy) return;
        var connection = EngineConnection.Load(DataFolder);
        if (connection is null || !EngineProcess.IsRunning(connection))
        {
            if (State is EngineState.Running) SetState(EngineState.Stopped, null, null);
            else if (State is EngineState.Stopped) Changed?.Invoke();
            return;
        }
        try
        {
            if (_client is null || _client.Connection != Effective(connection)) { _client?.Dispose(); _client = new EngineClient(Effective(connection)); }
            Health = await _client.ControlAsync<JsonObject>("/health");
            Connection = connection;
            if (State != EngineState.Running) SetState(EngineState.Running, null, connection);
            else Changed?.Invoke();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
    }

    public async Task StartAsync()
    {
        if (_busy) return;
        var executable = EngineProcess.FindExecutable();
        if (executable is null) { SetState(EngineState.Failed, "The engine file is missing from this installation.", null); return; }
        _busy = true;
        SetState(EngineState.Starting, null, null);
        try
        {
            var args = new List<string> { "--port", Port.ToString(), "--iam", IamMode };
            var result = await EngineProcess.StartAsync(executable, DataFolder, args);
            if (result.Connection is { } c) { Connection = c; _client?.Dispose(); _client = new EngineClient(Effective(c)); }
            _busy = false;
            SetState(result.Connection is null ? EngineState.Failed : EngineState.Running, result.Error, result.Connection);
        }
        finally { _busy = false; }
    }

    public async Task StopAsync()
    {
        if (_busy || Connection is null) return;
        _busy = true;
        SetState(EngineState.Stopping, null, Connection);
        try
        {
            var ok = await EngineProcess.StopAsync(Connection);
            Health = null;
            _busy = false;
            SetState(ok ? EngineState.Stopped : EngineState.Failed, ok ? null : "The engine did not stop in time.", ok ? null : Connection);
        }
        finally { _busy = false; }
    }

    public async Task RestartAsync() { await StopAsync(); await StartAsync(); }

    /// <summary>A signed call, so a green result proves credentials, clock and routing together.</summary>
    public async Task<string> VerifyAsync()
    {
        if (_client is null) throw new InvalidOperationException("The engine is not running.");
        var who = await _client.QueryAsync("sts", "GetCallerIdentity", "2011-06-15");
        return who.Element("Arn")?.Value ?? who.Element("GetCallerIdentityResult")?.Element("Arn")?.Value ?? "ok";
    }

    private EngineConnection Effective(EngineConnection c) => _settings.GetString("region", "") is { Length: > 0 } r && r != c.Region ? c with { Region = r } : c;

    /// <summary>Signs later calls for the chosen region.</summary>
    public void ApplyRegion()
    {
        if (Connection is not { } c) { Changed?.Invoke(); return; }
        _client?.Dispose(); _client = new EngineClient(Effective(c));
        Changed?.Invoke();
    }

    private void SetState(EngineState state, string? error, EngineConnection? connection)
    {
        State = state; Error = error; if (connection is not null) Connection = connection;
        if (state is EngineState.Stopped or EngineState.Failed) { if (state == EngineState.Stopped) Connection = null; }
        Changed?.Invoke();
    }

    public void Dispose() { _timer.Stop(); _client?.Dispose(); }
}
