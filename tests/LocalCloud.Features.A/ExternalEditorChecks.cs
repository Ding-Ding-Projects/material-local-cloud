using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class ExternalEditorChecks
{
    public static async Task Run(Action<string, bool> check)
    {
        check("editor: arguments keep a quoted path with spaces as one argument", ExternalEditor.BuildArguments("--wait \"{file}\"", "C:\\a b\\x.txt").SequenceEqual(["--wait", "C:\\a b\\x.txt"]));
        check("editor: shell characters in the path stay inside one argument", ExternalEditor.BuildArguments("\"{file}\"", "a & del *.txt").SequenceEqual(["a & del *.txt"]));
        check("editor: unclosed quote refused", Throws(() => ExternalEditor.BuildArguments("\"{file}", "x")));
        check("editor: template validation", ExternalEditor.ValidateTemplate("", "{file}") == "executable" && ExternalEditor.ValidateTemplate("C:\\nope.exe", "{file}") == "missing" && ExternalEditor.ValidateTemplate(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\notepad.exe", "no placeholder") == "placeholder" && ExternalEditor.ValidateTemplate(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\notepad.exe", "\"{file}\"") is null);
        check("editor: extension is sanitised", ExternalEditor.SafeExtension(".JSON") == "json" && ExternalEditor.SafeExtension("../x") == "txt" && ExternalEditor.SafeExtension(null) == "txt" && ExternalEditor.SafeExtension("waytoolongextension") == "txt");
        check("editor: detection lists only editors that exist", ExternalEditor.Known().All(e => File.Exists(e.Executable)) && ExternalEditor.Known().Any(e => e.Id == "notepad"));
        var dir = Path.Combine(Path.GetTempPath(), "mlc-ee-" + Guid.NewGuid().ToString("N"));
        using var session = ExternalEditor.Create("first", "txt", dir);
        var received = new List<string>(); session.Saved += received.Add;
        check("editor: the temporary file holds the text", File.ReadAllText(session.Path) == "first" && session.Poll() is null);
        await Task.Delay(30); File.WriteAllText(session.Path, "second"); File.SetLastWriteTimeUtc(session.Path, DateTime.UtcNow.AddSeconds(5));
        check("editor: a save is read back once", session.Poll() == "second" && received.SequenceEqual(["second"]) && session.Poll() is null);
        // a real external program that edits the file: PowerShell appends text
        var ps = Environment.GetFolderPath(Environment.SpecialFolder.System) + "\\WindowsPowerShell\\v1.0\\powershell.exe";
        if (File.Exists(ps))
        {
            var choice = new EditorChoice("ps", "PowerShell", ps, "-NoProfile -Command \"Add-Content -LiteralPath '{file}' 'edited by program'\"");
            using var live = ExternalEditor.Open(choice, "start", "txt", dir);
            live.Process!.WaitForExit(20000);
            await Task.Delay(300); live.Poll();
            check("editor: a launched program changes the file and the change comes back", live.ReadNow().Contains("edited by program") && live.ReadNow().StartsWith("start"));
            var p = live.Path; live.Dispose();
            check("editor: disposing removes the temporary file", !File.Exists(p));
        }
        else check("editor: powershell not present, live program check skipped", true);
        check("editor: opening with an unusable editor is refused", Throws(() => ExternalEditor.Open(new EditorChoice("x", "x", "C:\\nope.exe", "{file}"), "t")));
        try { Directory.Delete(dir, true); } catch { }
    }

    private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
}
