using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

public enum ExtensionState { Stopped, Starting, Running, Exited, Failed }

/// <summary>One extension process. It talks JSON-RPC over its own standard input and output and can do only what its granted permissions say.</summary>
public sealed class RunningExtension : IDisposable
{
    public const int MaxMessagesPerSecond = 60, MaxLogLines = 200;
    private readonly object _write = new();
    private readonly List<string> _log = [];
    private Process? _process;
    private int _seconds, _count;
    private long _window;
    public ExtensionManifest Manifest { get; }
    public string Folder { get; }
    public IReadOnlyCollection<string> Granted { get; }
    public ExtensionState State { get; private set; } = ExtensionState.Stopped;
    public string? LastError { get; private set; }
    public int? ExitCode { get; private set; }
    public IReadOnlyList<string> Log { get { lock (_log) return _log.ToList(); } }
    public event Action? Changed;
    private readonly IExtensionHostApi _host;

    public RunningExtension(ExtensionManifest m, string folder, IReadOnlyCollection<string> granted, IExtensionHostApi host) { Manifest = m; Folder = folder; Granted = granted; _host = host; }

    public void AddLog(string line) { lock (_log) { _log.Add(line); if (_log.Count > MaxLogLines) _log.RemoveAt(0); } Changed?.Invoke(); }

    public bool Start()
    {
        if (State is ExtensionState.Running or ExtensionState.Starting) return false;
        try
        {
            var (program, args) = ManifestRules.Launch(Path.GetFullPath(Path.Combine(Folder, Manifest.Entry)), Manifest.Arguments);
            var psi = new ProcessStartInfo(program) { WorkingDirectory = Folder, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false), StandardErrorEncoding = Encoding.UTF8 };
            foreach (var a in args) psi.ArgumentList.Add(a);
            // A clean environment: an extension does not inherit tokens or other variables from the app's session.
            psi.Environment.Clear();
            foreach (var k in new[] { "SystemRoot", "PATH", "TEMP", "TMP", "COMSPEC", "PATHEXT" }) if (Environment.GetEnvironmentVariable(k) is { } v) psi.Environment[k] = v;
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) OnLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) AddLog("stderr: " + e.Data); };
            p.Exited += (_, _) => { ExitCode = SafeExit(p); if (State != ExtensionState.Stopped) { State = ExtensionState.Exited; AddLog("exited with code " + ExitCode); } Changed?.Invoke(); };
            State = ExtensionState.Starting; LastError = null; ExitCode = null;
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            _process = p;
            Send(RpcRouter.Request(1, "ext.initialize", new JsonObject { ["host"] = "Material Local Cloud", ["permissions"] = new JsonArray(Granted.Select(x => (JsonNode?)x).ToArray()) }));
            State = ExtensionState.Running; Changed?.Invoke();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { State = ExtensionState.Failed; LastError = e.Message; AddLog("could not start: " + e.Message); return false; }
    }

    private static int? SafeExit(Process p) { try { return p.ExitCode; } catch (InvalidOperationException) { return null; } }

    private void OnLine(string line)
    {
        var now = Environment.TickCount64 / 1000;
        if (now != _window) { _window = now; _count = 0; }
        if (++_count > MaxMessagesPerSecond) { LastError = "flooding"; AddLog("stopped: more than " + MaxMessagesPerSecond + " messages in one second"); Stop(failed: true); return; }
        var reply = RpcRouter.Handle(line, Manifest.Id, Granted, _host);
        if (reply is not null) Send(reply);
    }

    public void Send(string line) { lock (_write) { try { _process?.StandardInput.WriteLine(line); _process?.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { } } }

    public void Command(string commandId) => Send(RpcRouter.Request(Environment.TickCount, "ext.runCommand", new JsonObject { ["id"] = commandId }));

    public void Stop(bool failed = false)
    {
        var p = _process; _process = null;
        State = failed ? ExtensionState.Failed : ExtensionState.Stopped;
        if (p is null) return;
        try
        {
            lock (_write) { try { p.StandardInput.WriteLine(RpcRouter.Request(2, "ext.shutdown")); p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or InvalidOperationException) { } }
            if (!p.WaitForExit(1500)) p.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { p.Dispose(); Changed?.Invoke(); }
    }

    public void Dispose() => Stop();
}

/// <summary>Installed extensions, what the person enabled and which permissions they granted. Everything is off until the person turns it on.</summary>
[FeatureAttach(120)]
public static class ExtensionsFeature
{
    private static readonly Dictionary<string, RunningExtension> Running = [];
    private static readonly HostApi Api = new();
    private static PageContext? _ctx;
    public static event Action? Changed;
    public static string Root => Path.Combine(FeaturePaths.DataDirectory, "extensions");

    public static void Attach(PageContext context)
    {
        _ctx = context;
        PaletteRegistry.AddSetting(context, "extensions", "ext.page", "extensions");
        // Enabled extensions start with the app; a broken one is reported and the rest carry on.
        foreach (var (m, folder) in Installed()) if (Granted(context.Settings, m.Id) is { } granted && IsEnabled(context.Settings, m.Id)) StartOne(m, folder, granted);
        if (FeatureRuntime.Window is { } w) w.Closed += (_, _) => StopAll();
    }

    public static IReadOnlyList<(ExtensionManifest Manifest, string Folder)> Installed()
    {
        var list = new List<(ExtensionManifest, string)>();
        if (!Directory.Exists(Root)) return list;
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var file = Path.Combine(dir, "extension.json");
            if (!File.Exists(file) || new FileInfo(file).Length > ManifestRules.MaxBytes) continue;
            var (m, err) = ManifestRules.Parse(File.ReadAllText(file), dir);
            if (m is not null && err is null) list.Add((m, dir));
        }
        return list.OrderBy(x => x.Item1.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsEnabled(Settings s, string id) => s.GetList("ext.enabled").Any(x => x.StartsWith(id + ":", StringComparison.Ordinal));
    public static IReadOnlyList<string>? Granted(Settings s, string id) => s.GetList("ext.enabled").FirstOrDefault(x => x.StartsWith(id + ":", StringComparison.Ordinal))?.Split(':', 2)[1].Split(',', StringSplitOptions.RemoveEmptyEntries);
    public static RunningExtension? Get(string id) => Running.GetValueOrDefault(id);

    /// <summary>Enables an extension with exactly the permissions the person granted, which can never exceed what its manifest asks for.</summary>
    public static bool Enable(Settings s, ExtensionManifest m, string folder, IEnumerable<string> granted)
    {
        var g = granted.Where(m.Permissions.Contains).Distinct().ToList();
        s.Set("ext.enabled", s.GetList("ext.enabled").Where(x => !x.StartsWith(m.Id + ":", StringComparison.Ordinal)).Append(m.Id + ":" + string.Join(',', g)));
        StopOne(m.Id);
        var ok = StartOne(m, folder, g); Changed?.Invoke(); return ok;
    }

    public static void Disable(Settings s, string id)
    {
        s.Set("ext.enabled", s.GetList("ext.enabled").Where(x => !x.StartsWith(id + ":", StringComparison.Ordinal)));
        StopOne(id); Changed?.Invoke();
    }

    private static bool StartOne(ExtensionManifest m, string folder, IReadOnlyCollection<string> granted)
    {
        var ext = new RunningExtension(m, folder, granted, Api);
        ext.Changed += () => Changed?.Invoke();
        Running[m.Id] = ext;
        return ext.Start();
    }

    private static void StopOne(string id) { if (Running.Remove(id, out var r)) r.Dispose(); PaletteCommands.RemoveAll(c => c.StartsWith("ext." + id + ".")); }
    public static void StopAll() { foreach (var id in Running.Keys.ToList()) StopOne(id); }
    private static readonly List<string> PaletteCommands = [];

    public static string? Install(string sourceFolder)
    {
        var file = Path.Combine(sourceFolder, "extension.json");
        if (!File.Exists(file)) return "missing";
        var (m, err) = ManifestRules.Parse(File.ReadAllText(file), sourceFolder);
        if (m is null) return err;
        if (!File.Exists(Path.GetFullPath(Path.Combine(sourceFolder, m.Entry)))) return "entry-missing";
        if (FolderRules.SizeOf(sourceFolder) > 10 * 1024 * 1024 || Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories).Count() > 200) return "too-big";
        var target = Path.Combine(Root, m.Id);
        if (Directory.Exists(target)) return "exists";
        var r = FolderMover.CopyAndVerify(sourceFolder, target);
        return r.Ok ? null : r.Key;
    }

    public static bool Remove(Settings s, string id)
    {
        Disable(s, id);
        return FolderMover.RemoveOld(Path.Combine(Root, id));
    }

    private sealed class HostApi : IExtensionHostApi
    {
        public void Notify(string extensionId, string text, string kind) => Application.Current?.Dispatcher.BeginInvoke(() => NotificationHub.Post(text, kind, "extension:" + extensionId));
        public string? ReadSetting(string key) => _ctx?.Settings.GetString(key, "") is { Length: > 0 } v ? v : null;
        public void AddCommand(string extensionId, string commandId, string title)
        {
            var key = "ext.cmd." + extensionId + "." + commandId;
            Loc.Register(new Dictionary<string, Str> { [key] = new(title, title) });
            var id = "ext." + extensionId + "." + commandId; PaletteCommands.Add(id);
            PaletteRegistry.Add(id, key, "palette.group.command", 0xe8f4, () => Running.GetValueOrDefault(extensionId)?.Command(commandId));
        }
        public void Log(string extensionId, string line) => Running.GetValueOrDefault(extensionId)?.AddLog(line);
    }
}
