using System.Diagnostics;
using System.Text.Json;
using LocalCloud.Client;
using LocalCloud.Client.Guard;

namespace LocalCloud.Guard.Tests;

/// <summary>Real processes: a disposable app, the real engine on temporary data, and the real guard.</summary>
public sealed class GuardProcessTests
{
    [Fact]
    public async Task A_clean_close_is_never_treated_as_a_crash()
    {
        using var rig = new Rig(false, "--clean-exit-after", "1500");
        var fake = rig.StartFake();
        var first = Rig.WaitFor(() => rig.App is not null);
        await first;
        rig.StartGuard();
        await fake.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        var pid = rig.App!.Pid;
        Assert.True(await Rig.WaitFor(() => rig.HasIncident("app-closed"), 15));
        Assert.True(await Rig.WaitFor(() => rig.GuardProcess is null, 25), "The guard exits when both app and engine are gone.");
        Assert.Equal(pid, rig.App!.Pid);
        Assert.False(rig.HasIncident("app-crash"));
        Assert.Null(rig.Files.TakeRecovery());
    }

    [Fact]
    public async Task A_killed_app_comes_back_with_a_recovery_message()
    {
        using var rig = new Rig();
        var fake = rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        var before = rig.App!;
        rig.StartGuard();
        Assert.True(await Rig.WaitFor(() => rig.GuardProcess is not null));
        await Task.Delay(2500);
        fake.Kill(); // the equivalent of kill -9
        Assert.True(await Rig.WaitFor(() => rig.App is { } a && a.Pid != before.Pid && a.Matches(), 20));
        Assert.True(rig.HasIncident("app-crash"));
        var recovery = rig.Files.TakeRecovery();
        Assert.Equal("crash", recovery?.Kind);
    }

    [Fact]
    public async Task An_unhandled_exception_leaves_a_crash_report_without_secrets()
    {
        using var rig = new Rig(false, "--crash-after", "1000", "--crash-times", "1", "--counter", "{root}/run.txt");
        var first = rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        rig.StartGuard();
        Assert.True(await Rig.WaitFor(() => rig.HasIncident("app-crash"), 25));
        var report = CrashReport.Latest(rig.Files);
        Assert.NotNull(report);
        var text = File.ReadAllText(report!);
        Assert.Contains("InvalidOperationException", text);
        Assert.DoesNotContain("crashed on purpose", text); // exception messages never enter a report
        Assert.Equal("restored", rig.Files.TakeRecovery()?.Message);
        first.Dispose();
    }

    [Fact]
    public async Task A_killed_engine_restarts_on_the_same_port_and_data_and_passes_a_signed_call()
    {
        using var rig = new Rig(true);
        rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        var engine = await rig.StartEngineAsync();
        rig.StartGuard();
        Assert.True(await Rig.WaitFor(() => rig.GuardProcess is not null));
        await Task.Delay(3000); // the guard adopts a running engine on its first tick
        Assert.True(ProcessIdentity.Of(engine.Pid)!.Kill());
        Assert.True(await Rig.WaitFor(() => rig.HasIncident("engine-restarted"), 60), string.Join(" | ", rig.Files.ReadIncidents().Select(i => i.Kind + ":" + i.Detail)));
        var back = EngineConnection.Load(rig.EngineData)!;
        Assert.NotEqual(engine.Pid, back.Pid);
        Assert.Equal(engine.Endpoint, back.Endpoint);
        Assert.Contains("signed call ok", rig.Files.ReadIncidents().Last(i => i.Kind == "engine-restarted").Detail);
    }

    [Fact]
    public async Task A_deliberate_engine_stop_is_not_restarted()
    {
        using var rig = new Rig(true);
        rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        var engine = await rig.StartEngineAsync();
        rig.StartGuard();
        Assert.True(await Rig.WaitFor(() => rig.GuardProcess is not null));
        await Task.Delay(3000);
        rig.Files.MarkEngineStopping(engine.Pid);
        Assert.True(await EngineProcess.StopAsync(engine));
        Assert.True(await Rig.WaitFor(() => rig.HasIncident("engine-stopped"), 15));
        await Task.Delay(5000);
        Assert.False(rig.HasIncident("engine-restarted"));
        Assert.False(EngineConnection.Load(rig.EngineData) is { } c && EngineProcess.IsRunning(c));
    }

    [Fact]
    public async Task The_engine_keeps_running_when_the_app_dies()
    {
        using var rig = new Rig(true);
        var fake = rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        var engine = await rig.StartEngineAsync();
        fake.Kill();
        await Task.Delay(1500);
        Assert.True(EngineProcess.IsRunning(engine));
    }

    [Fact]
    public async Task A_hung_app_is_offered_a_restart_and_never_ended_automatically()
    {
        using var rig = new Rig(false, "--hang-after", "1500");
        var fake = rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        rig.StartGuard();
        Assert.True(await Rig.WaitFor(() => File.Exists(rig.Files.Offer), 30));
        Assert.True(rig.HasIncident("hang"));
        await Task.Delay(5000);
        Assert.False(fake.HasExited, "The guard must never end a hung app by itself.");
        Assert.False(rig.HasIncident("hang-ended"));
    }

    [Fact]
    public async Task The_automatic_restart_limit_stops_after_three_in_ten_minutes()
    {
        using var rig = new Rig(false, "--crash-after", "600");
        rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        rig.StartGuard();
        Assert.True(await Rig.WaitFor(() => rig.HasIncident("restart-limit"), 60), string.Join(" | ", rig.Files.ReadIncidents().Select(i => i.Kind)));
        await Task.Delay(5000);
        Assert.Equal(3, rig.Files.ReadLedger().App.Count);
        Assert.Equal(3, rig.Files.ReadIncidents().Count(i => i.Kind == "app-crash"));
        Assert.False(rig.App!.Matches(), "No fourth start may happen.");
        Assert.Equal("limit", rig.Files.TakeRecovery()?.Kind);
    }

    [Fact]
    public async Task A_recycled_process_id_is_never_matched_or_ended()
    {
        var me = ProcessIdentity.Self()!;
        Assert.True(me.Matches());
        Assert.False((me with { StartUtcTicks = me.StartUtcTicks + TimeSpan.TicksPerHour }).Matches());
        Assert.False((me with { Exe = Path.Combine(Path.GetTempPath(), "other.exe") }).Matches());
        Assert.False((me with { StartUtcTicks = me.StartUtcTicks + TimeSpan.TicksPerHour }).Kill());
        Assert.False(Process.GetProcessById(me.Pid).HasExited);

        // A forged app record that names a live, unrelated process with the wrong start time is ignored by the guard.
        using var rig = new Rig();
        using var sleeper = new Rig();
        var other = sleeper.StartFake();
        Assert.True(await Rig.WaitFor(() => sleeper.App is not null));
        var real = sleeper.App!;
        GuardFiles.WriteJson(rig.Files.AppRecord, real with { StartUtcTicks = real.StartUtcTicks + TimeSpan.TicksPerHour });
        rig.StartGuard();
        await Task.Delay(9000);
        Assert.False(other.HasExited, "The guard must not touch a process whose start time does not match.");
        Assert.False(rig.HasIncident("app-crash"));
    }

    [Fact]
    public async Task Both_app_and_engine_ending_abruptly_leave_an_unclean_session_and_intact_data()
    {
        using var rig = new Rig(true);
        var fake = rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        var engine = await rig.StartEngineAsync();
        rig.StartGuard();
        Assert.True(await Rig.WaitFor(() => rig.GuardProcess is not null));
        var guard = rig.GuardProcess!;
        Assert.True(guard.Kill());
        fake.Kill();
        Assert.True(ProcessIdentity.Of(engine.Pid)!.Kill());
        Assert.Equal(GuardFiles.Ending.Unclean, rig.Files.PreviousSessionEnded());
        var again = await rig.StartEngineAsync();
        using var client = new EngineClient(again);
        await client.QueryAsync("sts", "GetCallerIdentity", "2011-06-15");
    }

    [Fact]
    public async Task A_guard_that_dies_is_started_again_by_the_app()
    {
        using var rig = new Rig();
        var cfgFile = Path.Combine(rig.Root, "cfg.json");
        File.WriteAllText(cfgFile, JsonSerializer.Serialize(rig.Config, GuardFiles.Json));
        rig.StartFake("--config", cfgFile, "--guard-exe", Rig.GuardExe);
        Assert.True(await Rig.WaitFor(() => rig.GuardProcess is not null, 20));
        var first = rig.GuardProcess!;
        var app = rig.App!;
        Assert.True(first.Kill());
        Assert.True(await Rig.WaitFor(() => rig.GuardProcess is { } g && g.Pid != first.Pid && g.Matches(), 20));
        Assert.Equal(app.Pid, rig.App!.Pid);
    }

    [Fact]
    public async Task Many_guards_started_at_once_leave_exactly_one()
    {
        using var rig = new Rig();
        rig.StartFake();
        Assert.True(await Rig.WaitFor(() => rig.App is not null));
        GuardFiles.WriteJson(rig.Files.Config, rig.Config);
        var guards = Enumerable.Range(0, 6).Select(_ =>
        {
            var s = new ProcessStartInfo(Rig.GuardExe) { UseShellExecute = false, CreateNoWindow = true };
            s.ArgumentList.Add("--state"); s.ArgumentList.Add(rig.Files.Folder);
            return Process.Start(s)!;
        }).ToList();
        await Task.Delay(4000);
        Assert.Equal(1, guards.Count(g => !g.HasExited));
        // The guard stays light while it watches.
        var alive = guards.Single(g => !g.HasExited);
        alive.Refresh();
        Assert.True(alive.WorkingSet64 < 30L * 1024 * 1024, $"Working set was {alive.WorkingSet64 / 1024 / 1024} MB.");
        foreach (var g in guards) { if (!g.HasExited) ProcessIdentity.Of(g.Id)?.Kill(); g.Dispose(); }
    }
}
