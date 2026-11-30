using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using LocalCloud.Desktop.Features.Guard;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// End-to-end proof that a session survives an abrupt end, with real processes. Phase <c>write</c> opens tabs, registers a draft, saves,
/// writes what it expects and kills its own process without any clean exit. Phase <c>verify</c> starts again on the same profile
/// and compares the open tabs, the active tab and the draft with what was written. Run both with <c>--profile</c> and
/// <c>--session-check &lt;phase&gt; &lt;result file&gt;</c>; <c>scripts/session-restore-check.bat</c> does it.
/// </summary>
internal static class SessionCheck
{
    private static readonly string[] Tabs = ["home", "s3", "sqs", "regex-builder"];
    private const string DraftKey = "session-check";

    public static void Attach(MainWindow window, Settings settings, string phase, string file)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(phase == "write" ? 2 : 5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try { if (phase == "write") Write(window, file); else Verify(window, file); }
            catch (Exception e) { File.WriteAllText(file + ".error", e.ToString()); Environment.Exit(3); }
        };
        timer.Start();
    }

    private static void Write(MainWindow window, string file)
    {
        var guard = GuardRuntime.Current ?? throw new InvalidOperationException("the guard runtime did not start");
        var token = Guid.NewGuid().ToString("N");
        guard.RegisterDraftSource(DraftKey, () => "draft " + token);
        foreach (var id in Tabs) window.OpenPage(id);
        window.OpenPage("sqs");
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        wait.Tick += (_, _) =>
        {
            wait.Stop();
            guard.SaveEverything();
            var expected = new Expected([.. window.Workspace.OpenIds], window.ActivePageId, token);
            File.WriteAllText(file + ".expected", JsonSerializer.Serialize(expected));
            // No window close, no exit event: the end a power cut or a kill gives.
            Process.GetCurrentProcess().Kill();
        };
        wait.Start();
    }

    private static void Verify(MainWindow window, string file)
    {
        var expected = JsonSerializer.Deserialize<Expected>(File.ReadAllText(file + ".expected")) ?? throw new InvalidOperationException("no expected state");
        var guard = GuardRuntime.Current ?? throw new InvalidOperationException("the guard runtime did not start");
        var problems = new List<string>();
        var open = window.Workspace.OpenIds.ToHashSet();
        foreach (var id in expected.Open) if (!open.Contains(id)) problems.Add("tab not restored: " + id);
        if (window.ActivePageId != expected.Active) problems.Add($"active tab is '{window.ActivePageId}', expected '{expected.Active}'");
        var draft = guard.Drafts.Load(DraftKey);
        if (draft != "draft " + expected.Token) problems.Add("draft text did not survive: " + (draft ?? "missing"));
        File.WriteAllText(file, JsonSerializer.Serialize(new { pass = problems.Count == 0, problems, restoredTabs = open.Count, active = window.ActivePageId }, new JsonSerializerOptions { WriteIndented = true }));
        Environment.Exit(problems.Count == 0 ? 0 : 1);
    }

    private sealed record Expected(List<string> Open, string Active, string Token);
}
