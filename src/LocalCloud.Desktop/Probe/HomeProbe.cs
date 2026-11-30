using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Home;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// The Home page with a real engine: the waking, running and stopping states, real calls in the numbers, widget changes that
/// survive a restart, and drawn motion that stops while the window is minimised. The engine runs on its own port and data folder.
/// </summary>
internal static class HomeProbe
{
    public static void Run(MainWindow window, Settings settings, string shots, List<Finding> findings, List<object> checks)
    {
        window.Width = 1440; window.Height = 960; window.WindowState = WindowState.Normal;
        settings.Set("lang", "en"); settings.Set("theme", "light"); window.ApplySettings(); LayoutProbe.Pump();
        window.OpenPage("home"); LayoutProbe.Settle();

        // Widget changes are saved and come back.
        settings.Set("home.widgets.set", true); settings.Set("home.widgets", new[] { "calls", "engine" });
        window.RebuildAll(); LayoutProbe.Settle();
        var grid = Detectors.Descendants<WidgetGrid>(window).FirstOrDefault();
        var shown = grid?.Children.Count ?? -1;
        var reloaded = new Settings(settings.Folder).GetList("home.widgets");
        if (shown != 2) findings.Add(new("home-widgets-not-applied", "home", $"{shown} widgets shown after saving two"));
        if (!reloaded.SequenceEqual(["calls", "engine"])) findings.Add(new("home-widgets-not-saved", "home", string.Join(",", reloaded)));
        checks.Add(new { name = "home-widgets-persist", shown, reloaded });
        settings.Remove("home.widgets"); settings.Remove("home.widgets.set"); window.RebuildAll(); LayoutProbe.Settle();

        var engine = window.Engine;
        if (!engine.CanStart) { checks.Add(new { name = "home-engine", skipped = "engine file not found beside the app" }); return; }

        // Waking.
        var start = engine.StartAsync();
        LayoutProbe.PumpUntil(() => engine.State != EngineState.Stopped);
        window.OpenPage("home"); LayoutProbe.Settle();
        LayoutProbe.Analyse(window, "home/waking", findings);
        LayoutProbe.Save(window, Path.Combine(shots, "home-waking.png"));
        LayoutProbe.PumpUntil(() => start.IsCompleted);
        if (engine.State != EngineState.Running) { findings.Add(new("home-engine-not-running", "home", engine.State + " " + engine.Error)); return; }

        // Running, with real calls.
        for (var i = 0; i < 6; i++) { var call = engine.VerifyAsync(); LayoutProbe.PumpUntil(() => call.IsCompleted); }
        window.OpenPage("home"); window.Pages.ToString();
        LayoutProbe.Settle(); LayoutProbe.Settle();
        var text = string.Join("\n", Detectors.Descendants<TextBlock>(window).Where(t => Detectors.IsShown(t)).Select(t => t.Text));
        if (!text.Contains("Running")) findings.Add(new("home-not-running-text", "home", "the Running state is not shown"));
        var callsLine = Detectors.Descendants<TextBlock>(window).Where(Detectors.IsShown).Select(t => t.Text).FirstOrDefault(t => int.TryParse(t, out var n) && n >= 6);
        if (callsLine is null) findings.Add(new("home-calls-missing", "home", "calls today does not show the six real calls"));
        LayoutProbe.Analyse(window, "home/running", findings);
        LayoutProbe.Save(window, Path.Combine(shots, "home-running.png"));
        window.Width = 960; window.Height = 720; LayoutProbe.Settle(); LayoutProbe.Analyse(window, "home/running/960", findings); LayoutProbe.Save(window, Path.Combine(shots, "home-running-960x720.png"));
        window.Width = 1440; window.Height = 960; LayoutProbe.Settle();

        // Drawn motion stops while the window is minimised.
        var graphic = Detectors.Descendants<EngineGraphic>(window).FirstOrDefault();
        if (graphic is not null)
        {
            window.WindowState = WindowState.Minimized; LayoutProbe.Pump();
            var before = FrameClock.Frames; var drawn = graphic.FramesDrawn;
            Wait(600);
            var delta = FrameClock.Frames - before; var drawnDelta = graphic.FramesDrawn - drawn;
            if (delta > 1 || drawnDelta > 1) findings.Add(new("drawing-while-minimised", "home", $"{delta} frames, {drawnDelta} graphic frames while minimised"));
            window.WindowState = WindowState.Normal; LayoutProbe.Pump();
            checks.Add(new { name = "stops-while-minimised", frames = delta, graphicFrames = drawnDelta });
        }

        // Stopping.
        var stop = engine.StopAsync();
        LayoutProbe.PumpUntil(() => engine.State == EngineState.Stopping || stop.IsCompleted);
        LayoutProbe.Settle();
        LayoutProbe.Save(window, Path.Combine(shots, "home-stopping.png"));
        LayoutProbe.PumpUntil(() => stop.IsCompleted);
        LayoutProbe.Settle();
        LayoutProbe.Save(window, Path.Combine(shots, "home-stopped.png"));
        checks.Add(new { name = "home-engine", finalState = engine.State.ToString() });
    }

    private static void Wait(int ms)
    {
        var until = DateTime.Now.AddMilliseconds(ms);
        LayoutProbe.PumpUntil(() => DateTime.Now >= until);
    }
}
