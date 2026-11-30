using System.Diagnostics;
using LocalCloud.Client;
using LocalCloud.Client.Guard;

namespace LocalCloud.Guard;

/// <summary>
/// Watches the app and the engine. It restarts a crashed app and a crashed engine within strict limits,
/// never kills a hung app by itself, and never treats a deliberate close or stop as a crash.
/// </summary>
internal sealed class GuardRunner(GuardFiles files)
{
    private GuardConfig _config = new();
    private DateTime _configStamp = DateTime.MinValue;
    private ProcessIdentity? _app;
    private ProcessIdentity? _appGone;
    private DateTime _appSince = DateTime.UtcNow;
    private DateTime _hangSnoozeUntil = DateTime.MinValue;
    private bool _hangOffered;
    private volatile bool _killApproved;
    private ProcessIdentity? _engine;
    private bool _engineGaveUp;
    private DateTime _nextEngineAttempt = DateTime.MinValue;
    private readonly DateTime _started = DateTime.UtcNow;

    public async Task<int> RunAsync(CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            if (!files.GuardEnabled) { files.AddIncident("guard-off", "The guard was turned off."); return 0; }
            LoadConfig();
            try { await TickAsync(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { files.AddIncident("guard-error", e.GetType().Name); }
            if (ShouldExit()) return 0;
            Native.Trim();
            try { await Task.Delay(_config.SafePollMs, cancel); } catch (OperationCanceledException) { return 0; }
        }
        return 0;
    }

    private void LoadConfig()
    {
        try
        {
            var stamp = File.GetLastWriteTimeUtc(files.Config);
            if (stamp == _configStamp) return;
            if (GuardFiles.ReadJson<GuardConfig>(files.Config) is { } c) { _config = c; _configStamp = stamp; }
        }
        catch (IOException) { }
    }

    private bool ShouldExit()
    {
        if (DateTime.UtcNow - _started < TimeSpan.FromSeconds(8)) return false;
        var appDone = _app is null;
        var engineDone = !_config.WatchEngine || _engineGaveUp || (_engine is null && _nextEngineAttempt == DateTime.MinValue);
        return appDone && engineDone;
    }

    private async Task TickAsync()
    {
        TickApp();
        if (_config.WatchEngine && !_engineGaveUp) await TickEngineAsync();
    }

    // ---- the app ---------------------------------------------------------------------------------------------

    private void TickApp()
    {
        var announced = GuardFiles.ReadJson<ProcessIdentity>(files.AppRecord);
        if (announced is not null && announced != _app && announced != _appGone && announced.Matches())
        {
            _app = announced; _appSince = DateTime.UtcNow; _hangOffered = false;
        }
        if (_app is null) return;

        if (!_app.Matches())
        {
            var gone = _app;
            _app = null; _appGone = gone;
            if (files.WasClean(gone)) { files.AddIncident("app-closed", "The app was closed on purpose."); return; }
            OnAppCrash(gone);
            return;
        }

        var beat = files.ReadBeat();
        var hasBeat = beat is not null && beat.Pid == _app.Pid;
        var last = hasBeat ? new DateTime(beat!.UtcTicks, DateTimeKind.Utc) : _appSince;
        var limit = TimeSpan.FromSeconds(Math.Max(3, hasBeat ? _config.HeartbeatTimeoutSec : Math.Max(_config.HeartbeatTimeoutSec, _config.StartupGraceSec)));
        if (DateTime.UtcNow - last <= limit)
        {
            if (_hangOffered) { _hangOffered = false; GuardFiles.Delete(files.Offer); files.AddIncident("hang-cleared", "The app answered again."); }
            return;
        }
        if (_config.HangNeedsWindow && !Native.HasHungWindow(_app.Pid)) return;
        OnAppHung();
    }

    private void OnAppHung()
    {
        if (_killApproved && _app is { } app)
        {
            _killApproved = false;
            // The person said yes. Even then the process is ended only if it is still the same one.
            files.AddIncident("hang-ended", "The person chose to end the app that was not responding.");
            app.Kill();
            return;
        }
        if (DateTime.UtcNow < _hangSnoozeUntil) return;
        if (!_hangOffered)
        {
            _hangOffered = true;
            files.AddIncident("hang", "The app stopped answering. It was not ended automatically.");
            GuardFiles.WriteJson(files.Offer, new { kind = "hang", at = DateTime.UtcNow.Ticks });
        }
        if (_config.Prompt == "dialog")
        {
            _hangSnoozeUntil = DateTime.UtcNow.AddSeconds(60);
            var lang = _config.Language;
            _ = Task.Run(() => { if (Native.AskYesNo(GuardStrings.Hang(lang), GuardStrings.Caption(lang))) _killApproved = true; });
        }
        else _hangSnoozeUntil = DateTime.MaxValue;
    }

    private void OnAppCrash(ProcessIdentity gone)
    {
        var ledger = files.ReadLedger();
        var recent = Ledger.Within(ledger.App, _config.Window);
        var report = CrashReport.Latest(files) is { } r && File.GetLastWriteTimeUtc(r) >= new DateTime(gone.StartUtcTicks, DateTimeKind.Utc).AddSeconds(-1) ? Path.GetFileName(r) : null;
        if (recent >= _config.MaxAppRestarts)
        {

            files.AddIncident("restart-limit", $"The app stopped {recent + 1} times within {_config.WindowMinutes} minutes. It is not restarted any more.");
            GuardFiles.WriteJson(files.Recovery, new Recovery(DateTime.UtcNow.Ticks, "limit", "restart-limit", report));
            if (_config.Prompt == "dialog") { var lang = _config.Language; var n = recent + 1; var m = _config.WindowMinutes; _ = Task.Run(() => Native.Tell(GuardStrings.AppLimit(lang, n, m), GuardStrings.Caption(lang))); }
            return;
        }
        files.AddIncident("app-crash", "The app ended without a clean close. Restarting it.");
        GuardFiles.WriteJson(files.Recovery, new Recovery(DateTime.UtcNow.Ticks, "crash", "restored", report));
        if (StartApp()) { ledger.App.Add(DateTime.UtcNow.Ticks); ledger.App.RemoveAll(t => DateTime.UtcNow.Ticks - t > _config.Window.Ticks * 2); files.WriteLedger(ledger); }
    }

    private bool StartApp()
    {
        if (!File.Exists(_config.AppExe)) { files.AddIncident("app-missing", "The app file is missing; it cannot be restarted."); return false; }
        var start = new ProcessStartInfo(_config.AppExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(_config.AppExe)! };
        foreach (var a in _config.AppArgs) start.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return false;
            var identity = ProcessIdentity.Of(process.Id);
            for (var i = 0; identity is null && i < 20; i++) { Thread.Sleep(100); identity = ProcessIdentity.Of(process.Id); }
            _app = identity; _appGone = null; _appSince = DateTime.UtcNow; _hangOffered = false;
            return identity is not null;
        }
        catch (System.ComponentModel.Win32Exception e) { files.AddIncident("app-start-failed", e.Message); return false; }
    }

    // ---- the engine ------------------------------------------------------------------------------------------

    private async Task TickEngineAsync()
    {
        var connection = _config.EngineData.Length > 0 ? EngineConnection.Load(_config.EngineData) : null;
        if (_engine is null)
        {
            if (connection is not null && EngineProcess.IsRunning(connection) && ProcessIdentity.Of(connection.Pid) is { } id && Path.GetFileNameWithoutExtension(id.Exe).StartsWith("mlc-engine", StringComparison.OrdinalIgnoreCase))
            {
                _engine = id; _nextEngineAttempt = DateTime.MinValue;
            }
            else if (_nextEngineAttempt != DateTime.MinValue && DateTime.UtcNow >= _nextEngineAttempt) await RestartEngineAsync();
            return;
        }
        if (_engine.Matches()) return;

        var gone = _engine;
        _engine = null;
        // A deliberate stop: the app marked it first, or the engine removed its own connection file on a clean exit.
        if (files.EngineStopWasDeliberate(gone.Pid) || connection is null || connection.Pid != gone.Pid)
        {
            files.AddIncident("engine-stopped", "The engine was stopped on purpose.");
            return;
        }
        files.AddIncident("engine-crash", "The engine ended without being stopped. Restarting it.");
        _nextEngineAttempt = DateTime.UtcNow;
        await RestartEngineAsync();
    }

    private async Task RestartEngineAsync()
    {
        var ledger = files.ReadLedger();
        var recent = Ledger.Within(ledger.Engine, _config.Window);
        if (recent >= _config.MaxEngineRestarts)
        {
            _engineGaveUp = true; _nextEngineAttempt = DateTime.MinValue;
            files.AddIncident("engine-restart-limit", $"The engine stopped {recent + 1} times within {_config.WindowMinutes} minutes. It is not restarted any more.");
            if (_config.Prompt == "dialog") { var lang = _config.Language; var n = recent + 1; var m = _config.WindowMinutes; _ = Task.Run(() => Native.Tell(GuardStrings.EngineLimit(lang, n, m), GuardStrings.Caption(lang))); }
            return;
        }
        ledger.Engine.Add(DateTime.UtcNow.Ticks);
        ledger.Engine.RemoveAll(t => DateTime.UtcNow.Ticks - t > _config.Window.Ticks * 2);
        files.WriteLedger(ledger);
        // Back off a little more after each recent restart: 1, 2, 4, 8, 16 seconds.
        _nextEngineAttempt = DateTime.UtcNow.AddSeconds(Math.Pow(2, Math.Min(recent + 1, 5)));
        if (recent > 0) await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, recent - 1)));

        var result = await EngineProcess.StartAsync(_config.EngineExe, _config.EngineData, _config.EngineArgs);
        if (result.Connection is not { } c) { files.AddIncident("engine-restart-failed", result.Error ?? "The engine did not start."); return; }
        var signed = "not checked";
        try
        {
            using var client = new EngineClient(c);
            await client.QueryAsync("sts", "GetCallerIdentity", "2011-06-15");
            signed = "signed call ok";
        }
        catch (Exception e) when (e is EngineException or HttpRequestException or TaskCanceledException) { signed = "signed call failed: " + e.GetType().Name; }
        _engine = ProcessIdentity.Of(c.Pid); _nextEngineAttempt = DateTime.MinValue;
        files.AddIncident("engine-restarted", $"The engine is back on {c.Endpoint}; {signed}.");
        GC.Collect();
    }
}
