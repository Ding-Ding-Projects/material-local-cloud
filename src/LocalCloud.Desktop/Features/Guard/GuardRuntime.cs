using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using LocalCloud.Client;
using LocalCloud.Client.Guard;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;

namespace LocalCloud.Desktop.Features.Guard;

/// <summary>Everything the app does so that nothing is lost: heartbeat, drafts, session, close prompt, handlers, single instance.</summary>
public sealed class GuardRuntime
{
    public static GuardRuntime? Current { get; private set; }

    public const string KeyEnabled = "feature.guard.enabled";
    public const string KeyBackground = "feature.guard.background";
    public const string KeyChoice = "feature.guard.closeChoice";
    public const string KeyAppLimit = "feature.guard.appLimit";
    public const string KeyEngineLimit = "feature.guard.engineLimit";

    private readonly FeatureContext _ctx;
    private readonly ProcessIdentity _self;
    private readonly SingleInstance? _single;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, Func<string?>> _draftSources = new();
    private readonly List<DateTime> _handled = [];
    private int _beats;
    private bool _closeDecided, _fatal, _reported;

    public GuardFiles Files { get; }
    public DraftStore Drafts { get; }
    public SessionStore Session { get; }
    public bool ChecksBuild { get; }
    public Settings Settings => _ctx.Settings;

    private GuardRuntime(FeatureContext ctx, GuardFiles files, ProcessIdentity self, SingleInstance? single)
    {
        _ctx = ctx; Files = files; _self = self; _single = single;
        Drafts = new DraftStore(Path.Combine(ctx.Settings.Folder, "drafts"));
        Session = new SessionStore(files.Folder);
        ChecksBuild = LaunchOptions.EngineData is not null || Environment.GetEnvironmentVariable("MLC_CHECKS") == "1";
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Beat();
    }

    /// <summary>Returns null in probe runs and when another copy is already open (it was asked to come forward and this one exits).</summary>
    public static GuardRuntime? Start(FeatureContext ctx)
    {
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--probe") >= 0) return null;
        var single = SingleInstance.TryAcquire("desktop|" + Path.GetFullPath(ctx.Settings.Folder).ToLowerInvariant());
        if (single is null) { Environment.Exit(0); return null; }
        var files = new GuardFiles(Path.Combine(ctx.Settings.Folder, "guard"));
        var self = ProcessIdentity.Self() ?? new ProcessIdentity(Environment.ProcessId, DateTime.UtcNow.Ticks, Environment.ProcessPath ?? "");
        var runtime = new GuardRuntime(ctx, files, self, single);
        Current = runtime;
        runtime.Begin();
        return runtime;
    }

    private void Begin()
    {
        var previous = Files.PreviousSessionEnded();
        var recovery = Files.TakeRecovery();
        Files.AnnounceApp(_self);
        _single!.FocusRequested += () => Application.Current?.Dispatcher.BeginInvoke(BringForward);
        _single.Listen();

        Application.Current.DispatcherUnhandledException += OnDispatcherException;
        AppDomain.CurrentDomain.UnhandledException += OnFatal;
        TaskScheduler.UnobservedTaskException += (_, e) => { Files.AddIncident("handled-exception", "Unobserved task: " + (e.Exception.InnerException ?? e.Exception).GetType().Name); e.SetObserved(); };
        Application.Current.SessionEnding += (_, _) => { SaveEverything(); Files.MarkCleanExit(_self, "session-ending"); };
        Application.Current.Exit += (_, _) => { if (!_fatal) { SaveEverything(); Files.MarkCleanExit(_self, "closed"); } };
        _ctx.Engine.Changed += OnEngineChanged;
        _timer.Start();
        Beat();

        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => AttachWindow(previous, recovery));
    }

    private void AttachWindow(GuardFiles.Ending previous, Recovery? recovery)
    {
        if (Application.Current.MainWindow is not Window window) return;
        window.Closing += OnClosing;
        if (Session.Load() is { ActiveId: { } id } && window is MainWindow main && main.Workspace.OpenIds.Contains(id)) main.Workspace.Activate(id);
        var kind = recovery?.Kind ?? (previous == GuardFiles.Ending.Unclean ? "unclean" : null);
        if (kind is not null) GuardPanels.ShowRecovered(_ctx, this, kind, recovery?.CrashReport);
    }

    // ---- configuration and heartbeat -----------------------------------------------------------------------

    public GuardConfig BuildConfig()
    {
        var engine = _ctx.Engine;
        return new GuardConfig
        {
            AppExe = Environment.ProcessPath ?? "",
            AppArgs = Environment.GetCommandLineArgs().Skip(1).ToArray(),
            WatchEngine = engine.CanStart,
            EngineExe = EngineProcess.FindExecutable() ?? "",
            EngineData = engine.DataFolder,
            EngineArgs = ["--port", engine.Port.ToString(), "--iam", engine.IamMode],
            MaxAppRestarts = Math.Clamp(Settings.GetInt(KeyAppLimit, 3), 1, 10),
            MaxEngineRestarts = Math.Clamp(Settings.GetInt(KeyEngineLimit, 5), 1, 20),
            Language = Settings.GetString("lang", "en") == "yue" ? "yue" : "en",
        };
    }

    public bool Enabled => Settings.GetBool(KeyEnabled, true);
    public bool GuardAvailable => GuardLauncher.FindExecutable() is not null;
    public bool GuardRunning => GuardLauncher.RunningGuard(Files) is not null;

    private void Beat()
    {
        try
        {
            Files.BeatNow(_self);
            // Every few beats make sure a guard is alive; one that was ended is started again.
            if (_beats % 3 == 0) ApplyEnabled();
            if (_beats++ % 5 == 4) SaveEverything(); // autosave drafts about every ten seconds
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Starts, reconfigures or turns off the guard to match the setting.</summary>
    public void ApplyEnabled()
    {
        if (Enabled) { Files.GuardEnabled = true; GuardLauncher.Ensure(Files, BuildConfig()); }
        else GuardLauncher.TurnOff(Files);
    }

    private void OnEngineChanged()
    {
        // The guard must not bring back an engine that the person stopped on purpose.
        if (_ctx.Engine.State == EngineState.Stopping && _ctx.Engine.Connection is { } c) Files.MarkEngineStopping(c.Pid);
        else if (_ctx.Engine.State is EngineState.Starting or EngineState.Running) Files.ClearEngineStopping();
    }

    private void BringForward()
    {
        if (Application.Current?.MainWindow is not { } w) return;
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Show(); w.Activate(); w.Topmost = true; w.Topmost = false; w.Focus();
    }

    // ---- drafts and session --------------------------------------------------------------------------------

    /// <summary>A page registers how to capture its edits. They are saved every 10 seconds of changes, on close, at sign-out and before a crash report.</summary>
    public void RegisterDraftSource(string key, Func<string?> capture) { lock (_draftSources) _draftSources[key] = capture; }
    public void UnregisterDraftSource(string key) { lock (_draftSources) _draftSources.Remove(key); }

    /// <summary>Quick save, bounded to under a second so a sign-out is never delayed.</summary>
    public void SaveEverything()
    {
        var limit = Stopwatch.StartNew();
        KeyValuePair<string, Func<string?>>[] sources;
        lock (_draftSources) sources = [.. _draftSources];
        foreach (var (key, capture) in sources)
        {
            if (limit.ElapsedMilliseconds > 800) break;
            try { if (capture() is { } text) Drafts.Save(key, text); else Drafts.Clear(key); }
            catch (Exception e) when (e is not OutOfMemoryException) { }
        }
        if (Application.Current?.MainWindow is MainWindow main) Session.Save(main.ActivePageId, main.Workspace.OpenIds);
    }

    // ---- closing -------------------------------------------------------------------------------------------

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_closeDecided) return;
        var running = WorkTracker.RunningCount;
        var unsaved = WorkTracker.UnsavedCount;
        SaveEverything();
        var background = Settings.GetBool(KeyBackground, true);
        if (running == 0 && unsaved == 0)
        {
            if (!background) { e.Cancel = true; _ = FinishAsync(stopWork: false, stopEngine: true); }
            return;
        }
        var choice = Settings.GetString(KeyChoice, "ask");
        if (choice == "ask")
        {
            var answer = CloseDialog.Ask(sender as Window, running, unsaved, out var remember);
            if (answer == CloseDialog.Answer.Cancel) { e.Cancel = true; return; }
            choice = answer == CloseDialog.Answer.Stop ? "stop" : "keep";
            if (remember) Settings.Set(KeyChoice, choice);
        }
        if (choice == "stop") { e.Cancel = true; _ = FinishAsync(stopWork: true, stopEngine: true); }
        else if (!background) { e.Cancel = true; _ = FinishAsync(stopWork: false, stopEngine: true); }
    }

    private async Task FinishAsync(bool stopWork, bool stopEngine)
    {
        if (stopWork) await WorkTracker.StopAllAsync(TimeSpan.FromSeconds(10));
        SaveEverything();
        if (stopEngine) { try { await _ctx.Engine.StopAsync(); } catch (Exception e) when (e is HttpRequestException or InvalidOperationException) { } }
        _closeDecided = true;
        Application.Current.MainWindow?.Close();
    }

    // ---- unhandled exceptions ------------------------------------------------------------------------------

    private static bool IsFatal(Exception e) => e is OutOfMemoryException or AccessViolationException or InvalidProgramException or BadImageFormatException or StackOverflowException;

    private string Version => typeof(GuardRuntime).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        SaveEverything(); // drafts first
        var report = CrashReport.From(e.Exception, Version, "dispatcher");
        _handled.RemoveAll(t => DateTime.UtcNow - t > TimeSpan.FromMinutes(1));
        _handled.Add(DateTime.UtcNow);
        if (IsFatal(e.Exception) || _handled.Count > 3)
        {
            // Not safe to keep running: leave the report and let the app end so the guard restores the session.
            _fatal = true; _reported = true;
            report.Save(Files);
            Files.AddIncident("app-fatal", report.ExceptionType);
            return;
        }
        var path = report.Save(Files);
        Files.AddIncident("handled-exception", report.ExceptionType);
        e.Handled = true;
        GuardPanels.ShowHandled(_ctx, this, path);
    }

    private void OnFatal(object sender, UnhandledExceptionEventArgs e)
    {
        var first = !_reported;
        _fatal = true; _reported = true;
        try { SaveEverything(); } catch (Exception) { }
        if (first && e.ExceptionObject is Exception ex) CrashReport.From(ex, Version, "appdomain").Save(Files);
    }

    /// <summary>Checks build only: raise the same paths a real fault would.</summary>
    public void SimulateHandled() => Application.Current.Dispatcher.BeginInvoke(() => throw new InvalidOperationException("A handled error raised from the Guard page."));
    public void SimulateCrash() => Application.Current.Dispatcher.BeginInvoke(() => { _fatal = true; SaveEverything(); CrashReport.From(new InvalidProgramException("Crash on purpose"), Version, "check").Save(Files); Environment.FailFast("Guard check: crash on purpose"); });
    public void SimulateHang() => Application.Current.Dispatcher.BeginInvoke(() => Thread.Sleep(TimeSpan.FromSeconds(25)));
}
