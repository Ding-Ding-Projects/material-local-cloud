using System.IO;
using System.Windows;
using LocalCloud.Desktop.Probe;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;

namespace LocalCloud.Desktop;

internal static class Program
{
    /// <summary>Exceptions that reached the dispatcher. A probe turns each into a finding; a person's run keeps them in crash.txt in the profile.</summary>
    internal static readonly List<string> Uncaught = new();

    [STAThread]
    private static int Main(string[] args)
    {
        LaunchOptions.Parse(args);
        string? probe = null;
        string? wording = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--probe" && i + 1 < args.Length) probe = Path.GetFullPath(args[++i]);
            else if (args[i] == "--probe-wording" && i + 1 < args.Length) wording = args[i + 1] == "auto" ? args[++i] : Path.GetFullPath(args[++i]);
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        Motion.HookGlobal();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/MaterialLocalCloud;component/Theme/Styles.xaml") });
        // The profile folder is read from its pointer before the settings store opens; a check names its own folder and never reads it.
        var folder = LaunchOptions.Profile ?? (probe is not null ? Path.Combine(probe, "profile") : LocalCloud.Desktop.Features.ProfileLocation.Resolve().Profile);
        var settings = new Settings(folder);
        app.DispatcherUnhandledException += (_, e) =>
        {
            Uncaught.Add(e.Exception.ToString());
            try { File.AppendAllText(Path.Combine(folder, "crash.txt"), DateTimeOffset.Now.ToString("o") + Environment.NewLine + e.Exception + Environment.NewLine + Environment.NewLine); } catch (IOException) { }
            if (probe is not null) e.Handled = true;
        };
        // Fonts, tokens and wording are ready before the first window exists.
        Theme.Tokens.Apply(app.Resources, settings.GetString("theme", "light"), settings.GetString("accent", Theme.Tokens.DefaultAccent), false);
        if (probe is null) Wording.Restore(folder);
        if (probe is not null) return LayoutProbe.Run(app, settings, probe, wording);
        // The session check runs with the guard's own helper off, so a killed process is not started again behind the check.
        if (LaunchOptions.SessionPhase == "write") settings.Set(LocalCloud.Desktop.Features.Guard.GuardRuntime.KeyEnabled, false);
        var window = new MainWindow(settings, false);
        app.MainWindow = window;
        window.Closed += (_, _) => app.Shutdown();
        window.Show();
        if (LaunchOptions.SessionPhase is { } phase && LaunchOptions.SessionFile is { } file) SessionCheck.Attach(window, settings, phase, file);
        return app.Run();
    }
}
