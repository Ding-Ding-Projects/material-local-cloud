using System.Diagnostics;
using System.IO;
using System.Text;

namespace LocalCloud.Desktop.Features;

/// <summary>A program the person can send text to for editing.</summary>
public sealed record EditorChoice(string Id, string Name, string Executable, string Arguments);

/// <summary>A text hand-off: the text lives in a temporary file the editor opens; every saved change is read back.</summary>
public sealed class EditSession : IDisposable
{
    private readonly FileSystemWatcher? _watcher;
    private DateTime _lastWrite;
    private readonly object _gate = new();
    private bool _disposed;

    public string Path { get; }
    public Process? Process { get; private set; }
    public event Action<string>? Saved;

    internal EditSession(string path, string initial, bool watch)
    {
        Path = path;
        File.WriteAllText(path, initial, new UTF8Encoding(false));
        _lastWrite = File.GetLastWriteTimeUtc(path);
        if (!watch) return;
        _watcher = new FileSystemWatcher(System.IO.Path.GetDirectoryName(path)!, System.IO.Path.GetFileName(path)) { NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName, EnableRaisingEvents = true };
        _watcher.Changed += (_, _) => Poll(); _watcher.Renamed += (_, _) => Poll(); _watcher.Created += (_, _) => Poll();
    }

    internal void Attach(Process? p) => Process = p;

    /// <summary>Reads the file if it changed since the last read. Editors often write in two steps, so a locked file is retried briefly.</summary>
    public string? Poll()
    {
        lock (_gate)
        {
            if (_disposed || !File.Exists(Path)) return null;
            var t = File.GetLastWriteTimeUtc(Path); if (t == _lastWrite) return null;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try { var text = File.ReadAllText(Path); _lastWrite = t; Saved?.Invoke(text); return text; }
                catch (IOException) { Thread.Sleep(40); }
            }
            return null;
        }
    }

    public string ReadNow() => File.ReadAllText(Path);

    public void Dispose()
    {
        lock (_gate) { _disposed = true; }
        _watcher?.Dispose();
        try { File.Delete(Path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}

/// <summary>Finds installed editors and hands text to the chosen one without a shell.</summary>
public static class ExternalEditor
{
    public const string FilePlaceholder = "{file}";

    public static IReadOnlyList<EditorChoice> Known()
    {
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86); var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var all = new List<EditorChoice>
        {
            new("vscode", "Visual Studio Code", System.IO.Path.Combine(local, "Programs", "Microsoft VS Code", "Code.exe"), "--wait \"" + FilePlaceholder + "\""),
            new("vscode-sys", "Visual Studio Code (all users)", System.IO.Path.Combine(pf, "Microsoft VS Code", "Code.exe"), "--wait \"" + FilePlaceholder + "\""),
            new("notepadpp", "Notepad++", System.IO.Path.Combine(pf, "Notepad++", "notepad++.exe"), "-multiInst -nosession \"" + FilePlaceholder + "\""),
            new("notepadpp86", "Notepad++ (32-bit)", System.IO.Path.Combine(pf86, "Notepad++", "notepad++.exe"), "-multiInst -nosession \"" + FilePlaceholder + "\""),
            new("sublime", "Sublime Text", System.IO.Path.Combine(pf, "Sublime Text", "sublime_text.exe"), "\"" + FilePlaceholder + "\""),
            new("notepad", "Notepad", System.IO.Path.Combine(windows, "notepad.exe"), "\"" + FilePlaceholder + "\""),
        };
        return all.Where(e => File.Exists(e.Executable)).ToList();
    }

    /// <summary>Splits an argument template into arguments and substitutes the file path; the path is never reinterpreted by a shell.</summary>
    public static IReadOnlyList<string> BuildArguments(string template, string file)
    {
        var args = new List<string>(); var cur = new StringBuilder(); var quoted = false; var any = false;
        foreach (var c in template)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted) { if (any || cur.Length > 0) { args.Add(cur.ToString()); cur.Clear(); any = false; } }
            else cur.Append(c);
        }
        if (quoted) throw new FormatException("The argument template has an unclosed quote.");
        if (any || cur.Length > 0) args.Add(cur.ToString());
        return args.Select(a => a.Replace(FilePlaceholder, file)).ToList();
    }

    public static string? ValidateTemplate(string executable, string template)
    {
        if (string.IsNullOrWhiteSpace(executable)) return "executable";
        if (!File.Exists(executable)) return "missing";
        if (!template.Contains(FilePlaceholder, StringComparison.Ordinal)) return "placeholder";
        try { BuildArguments(template, "x"); } catch (FormatException) { return "quote"; }
        return null;
    }

    public static string SafeExtension(string? ext)
    {
        ext = (ext ?? "txt").TrimStart('.').ToLowerInvariant();
        return ext.Length is > 0 and <= 10 && ext.All(char.IsLetterOrDigit) ? ext : "txt";
    }

    /// <summary>Writes the text to a private temporary file and opens it in the editor.</summary>
    public static EditSession Open(EditorChoice editor, string text, string extension = "txt", string? folder = null)
    {
        var error = ValidateTemplate(editor.Executable, editor.Arguments); if (error is not null) throw new InvalidOperationException("The editor is not usable: " + error);
        var dir = folder ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MaterialLocalCloud", "edit"); Directory.CreateDirectory(dir);
        var path = System.IO.Path.Combine(dir, "edit-" + Guid.NewGuid().ToString("N")[..12] + "." + SafeExtension(extension));
        var session = new EditSession(path, text, true);
        var psi = new ProcessStartInfo(editor.Executable) { UseShellExecute = false, CreateNoWindow = false };
        foreach (var a in BuildArguments(editor.Arguments, path)) psi.ArgumentList.Add(a);
        session.Attach(Process.Start(psi));
        return session;
    }

    /// <summary>For tests and for editors that need no launch: a session over a file the caller manages.</summary>
    public static EditSession Create(string text, string extension = "txt", string? folder = null)
    {
        var dir = folder ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MaterialLocalCloud", "edit"); Directory.CreateDirectory(dir);
        return new EditSession(System.IO.Path.Combine(dir, "edit-" + Guid.NewGuid().ToString("N")[..12] + "." + SafeExtension(extension)), text, false);
    }
}
