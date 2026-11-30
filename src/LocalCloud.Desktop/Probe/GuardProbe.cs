using System.IO;
using System.Windows;
using LocalCloud.Desktop.Features.Guard;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// The close prompt in each state and the recovery panels (after a crash, a restart limit, an unclean end, and a survived error), drawn in
/// every language and theme and measured with the same detectors as a page. The close prompt is a modal window in use, so the probe draws
/// the same content in an ordinary window.
/// </summary>
internal static class GuardProbe
{
    private static readonly string[] SampleWork = ["Importing 3 objects into photos-archive", "Copying queue orders to dead-letters"];

    public static void Run(MainWindow main, Settings settings, string shots, IEnumerable<string> langs, IEnumerable<string> themes, List<Finding> findings, List<object> checks)
    {
        var drawn = 0;
        foreach (var theme in themes)
        foreach (var lang in langs)
        {
            settings.Set("lang", lang); settings.Set("theme", theme); main.ApplySettings(); LayoutProbe.Pump();
            var states = new (string Name, Func<FrameworkElement> Make)[]
            {
                ("close-running", () => CloseDialog.ForProbe(2, 0, SampleWork)),
                ("close-unsaved", () => CloseDialog.ForProbe(0, 3, [])),
                ("close-both", () => CloseDialog.ForProbe(2, 1, SampleWork)),
                ("recovered-crash", () => GuardPanels.RecoveredCard(null, GuardPanels.RecoveredText("crash"))),
                ("recovered-limit", () => GuardPanels.RecoveredCard(null, GuardPanels.RecoveredText("limit"))),
                ("recovered-unclean", () => GuardPanels.RecoveredCard(null, GuardPanels.RecoveredText("unclean"))),
                ("handled", () => GuardPanels.HandledCard(null, null)),
            };
            foreach (var (name, make) in states)
            {
                var host = new Window { Width = 640, Height = 420, Left = 0, Top = 0, WindowStyle = WindowStyle.None, ShowInTaskbar = false, FontFamily = Tokens.Sans };
                Ui.Paint(host, Window.BackgroundProperty, "Bg");
                host.Content = new System.Windows.Controls.Border { Padding = new Thickness(16), Child = make() };
                host.Show(); LayoutProbe.Settle();
                var where = $"guard/{name}/{lang}/{theme}";
                LayoutProbe.Analyse(host, where, findings);
                LayoutProbe.Save(host, Path.Combine(shots, $"guard-{name}-{lang}-{theme}.png"));
                host.Close(); drawn++;
            }
        }
        checks.Add(new { name = "guard-panels", drawn });
    }
}
