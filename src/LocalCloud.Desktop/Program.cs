using System.IO;
using System.Windows;
using LocalCloud.Desktop.Probe;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;

namespace LocalCloud.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        LaunchOptions.Parse(args);
        string? probe = null;
        string? wording = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--probe" && i + 1 < args.Length) probe = Path.GetFullPath(args[++i]);
            else if (args[i] == "--probe-wording" && i + 1 < args.Length) wording = Path.GetFullPath(args[++i]);
        }
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/MaterialLocalCloud;component/Theme/Styles.xaml") });
        var folder = LaunchOptions.Profile ?? (probe is not null ? Path.Combine(probe, "profile") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaterialLocalCloud", "desktop"));
        var settings = new Settings(folder);
        // Fonts, tokens and wording are ready before the first window exists.
        Theme.Tokens.Apply(app.Resources, settings.GetString("theme", "light"), settings.GetString("accent", Theme.Tokens.DefaultAccent), false);
        if (probe is null) Wording.Restore(folder);
        if (probe is not null) return LayoutProbe.Run(app, settings, probe, wording);
        var window = new MainWindow(settings, false);
        app.MainWindow = window;
        window.Closed += (_, _) => app.Shutdown();
        window.Show();
        return app.Run();
    }
}
