using System.Globalization;
using System.Windows;
using LocalCloud.Client.Guard;
using LocalCloud.Desktop.Features.Guard;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Guard;

[Page("guard", 90, "guard.title", Icon = 0xe32a, Group = "tools", OpenByDefault = true)]
public sealed class GuardPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => GuardStrings.All;

    public override FrameworkElement Build()
    {
        var body = Ui.Column(16);
        if (GuardRuntime.Current is not { } g)
        {
            // No runtime means this is a check or probe run, which never starts the guard; that is not a missing file.
            var checks = Array.IndexOf(Environment.GetCommandLineArgs(), "--probe") >= 0 || LocalCloud.Desktop.Shell.LaunchOptions.EngineData is not null;
            body.Children.Add(Ui.Card(Ui.Muted(Loc.T(checks || LocalCloud.Client.Guard.GuardLauncher.FindExecutable() is not null ? "guard.notStarted" : "guard.unavailable"))));
            return Ui.PageFrame(Loc.T("guard.title"), Loc.T("guard.help"), body);
        }
        var s = g.Settings;
        var column = Ui.Column(12);
        column.Children.Add(Ui.Switch(Loc.T("guard.enable"), g.Enabled, on => { s.Set(GuardRuntime.KeyEnabled, on); g.ApplyEnabled(); Context.Rebuild?.Invoke(); }));
        column.Children.Add(Ui.Switch(Loc.T("guard.background"), s.GetBool(GuardRuntime.KeyBackground, true), on => { s.Set(GuardRuntime.KeyBackground, on); }));
        if (!g.GuardAvailable) column.Children.Add(Ui.Muted(Loc.T("guard.unavailable")));
        column.Children.Add(Ui.Text(Loc.T("guard.closeChoice"), Tokens.Type.Label, "Mut"));
        column.Children.Add(Ui.Segments([("ask", Loc.T("guard.choice.ask")), ("keep", Loc.T("guard.choice.keep")), ("stop", Loc.T("guard.choice.stop"))], s.GetString(GuardRuntime.KeyChoice, "ask"), v => s.Set(GuardRuntime.KeyChoice, v), Loc.T("guard.closeChoice")));
        column.Children.Add(Ui.Heading(Loc.T("guard.limits")));
        column.Children.Add(Ui.Segments([("1", "1"), ("3", "3"), ("5", "5"), ("10", "10")], Math.Clamp(s.GetInt(GuardRuntime.KeyAppLimit, 3), 1, 10).ToString(CultureInfo.InvariantCulture), v => { s.Set(GuardRuntime.KeyAppLimit, int.Parse(v, CultureInfo.InvariantCulture)); g.ApplyEnabled(); }, Loc.T("guard.appLimit")));
        column.Children.Add(Ui.Muted(Loc.T("guard.appLimit")));
        column.Children.Add(Ui.Segments([("1", "1"), ("5", "5"), ("10", "10"), ("20", "20")], Math.Clamp(s.GetInt(GuardRuntime.KeyEngineLimit, 5), 1, 20).ToString(CultureInfo.InvariantCulture), v => { s.Set(GuardRuntime.KeyEngineLimit, int.Parse(v, CultureInfo.InvariantCulture)); g.ApplyEnabled(); }, Loc.T("guard.engineLimit")));
        column.Children.Add(Ui.Muted(Loc.T("guard.engineLimit")));
        column.Children.Add(Ui.Muted(Loc.T("guard.limitHelp")));
        body.Children.Add(Ui.Card(column));

        var incidents = g.Files.ReadIncidents().Reverse().Take(25).ToList();
        var list = Ui.Column(8, Ui.Heading(Loc.T("guard.incidents")));
        if (incidents.Count == 0) list.Children.Add(Ui.Muted(Loc.T("guard.none")));
        foreach (var i in incidents)
        {
            var key = "guard.incident." + i.Kind;
            var when = new DateTime(i.UtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("d MMM HH:mm:ss", CultureInfo.InvariantCulture);
            var title = Ui.Text(when + "  " + (Loc.Has(key) ? Loc.T(key) : i.Kind), Tokens.Type.Body, "Tx", wrap: false);
            var detail = Ui.Muted(i.Detail); detail.Tag = "literal";
            list.Children.Add(Ui.Column(2, title, detail));
        }
        list.Children.Add(Ui.Action(Loc.T("guard.export"), () => { Ui.CopyToClipboard(ExportText(g)); Context.Notify(Loc.T("guard.exported"), "good"); }, "Tonal", 0xe14d));
        list.Children.Add(Ui.Muted(Loc.T("guard.exportNote")));
        body.Children.Add(Ui.Card(list));

        if (g.ChecksBuild)
        {
            var tests = Ui.Column(8, Ui.Heading(Loc.T("guard.checks")),
                Ui.Row(Ui.Action(Loc.T("guard.test.handled"), g.SimulateHandled, "Quiet"), Ui.Action(Loc.T("guard.test.hang"), g.SimulateHang, "Quiet"), Ui.Action(Loc.T("guard.test.crash"), g.SimulateCrash, "Quiet")));
            body.Children.Add(Ui.Card(tests));
        }
        return Ui.PageFrame(Loc.T("guard.title"), Loc.T("guard.help"), body);
    }

    private static string ExportText(GuardRuntime g)
    {
        var lines = g.Files.ReadIncidents().Select(i => $"{new DateTime(i.UtcTicks, DateTimeKind.Utc):o} {i.Kind} {i.Detail}").ToList();
        var crashes = Directory.Exists(g.Files.CrashFolder) ? Directory.GetFiles(g.Files.CrashFolder, "crash-*.json").OrderBy(f => f, StringComparer.Ordinal).TakeLast(5) : [];
        foreach (var c in crashes) { try { lines.Add(File.ReadAllText(c)); } catch (IOException) { } }
        return string.Join(Environment.NewLine, lines);
    }

    public override void Refresh() { }
}
