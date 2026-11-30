using System.Diagnostics;
using System.Net.Http;
using System.Text;
using LocalCloud.Desktop.Pages;

namespace LocalCloud.Desktop.Features;

public enum GameServerState { Stopped, Starting, Running, Stopping, Crashed }

/// <summary>One locally running server process with a bounded console. Stopping sends the game's own stop command first and only kills after a grace period.</summary>
public sealed class GameServerProcess : IDisposable
{
    public const int MaxLines = 2000;
    private readonly object _lock = new();
    private readonly List<string> _console = [];
    private Process? _p;
    private DateTime _started;
    public string Name { get; }
    public GameServerState State { get; private set; } = GameServerState.Stopped;
    public int? ExitCode { get; private set; }
    public event Action? Changed;
    public TimeSpan Uptime => State is GameServerState.Running or GameServerState.Starting or GameServerState.Stopping ? DateTime.Now - _started : TimeSpan.Zero;
    public IReadOnlyList<string> Console { get { lock (_lock) return _console.ToList(); } }

    public GameServerProcess(string name) { Name = name; }

    private void Add(string line) { lock (_lock) { _console.Add(line); if (_console.Count > MaxLines) _console.RemoveAt(0); } Changed?.Invoke(); }

    public bool Start(string program, IReadOnlyList<string> args, string workingDirectory)
    {
        if (State is GameServerState.Running or GameServerState.Starting or GameServerState.Stopping) return false;
        try
        {
            var psi = new ProcessStartInfo(program) { WorkingDirectory = workingDirectory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false) };
            foreach (var a in args) psi.ArgumentList.Add(a);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => { if (e.Data is not null) { Add(e.Data); if (State == GameServerState.Starting && e.Data.Contains("Done (", StringComparison.Ordinal)) { State = GameServerState.Running; Changed?.Invoke(); } } };
            p.ErrorDataReceived += (_, e) => { if (e.Data is not null) Add(e.Data); };
            p.Exited += (_, _) =>
            {
                try { ExitCode = p.ExitCode; } catch (InvalidOperationException) { }
                State = State == GameServerState.Stopping || ExitCode == 0 ? GameServerState.Stopped : GameServerState.Crashed;
                Add($"[manager] the server process ended with exit code {ExitCode}");
            };
            State = GameServerState.Starting; ExitCode = null; _started = DateTime.Now;
            lock (_lock) _console.Clear();
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            _p = p;
            Add("[manager] started: " + program + " " + string.Join(' ', args));
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { State = GameServerState.Crashed; Add("[manager] could not start: " + e.Message); return false; }
    }

    /// <summary>Sends one console line to the server. Blank lines and anything with a line break are refused.</summary>
    public bool Send(string line)
    {
        if (_p is null || State is GameServerState.Stopped or GameServerState.Crashed || string.IsNullOrWhiteSpace(line) || line.Any(c => c is '\r' or '\n')) return false;
        try { _p.StandardInput.WriteLine(line); _p.StandardInput.Flush(); Add("> " + line); return true; }
        catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException) { return false; }
    }

    /// <summary>The game's own stop command, then up to the grace period, then a kill.</summary>
    public async Task StopAsync(TimeSpan? grace = null)
    {
        var p = _p; if (p is null || State is GameServerState.Stopped or GameServerState.Crashed) return;
        State = GameServerState.Stopping; Changed?.Invoke();
        Send("stop");
        var end = DateTime.Now + (grace ?? TimeSpan.FromSeconds(30));
        while (DateTime.Now < end && !p.HasExited) await Task.Delay(100);
        if (!p.HasExited) { Add("[manager] it did not stop in time, so the process was ended"); try { p.Kill(true); } catch (InvalidOperationException) { } }
        State = GameServerState.Stopped; Changed?.Invoke();
    }

    public void Dispose() { try { if (_p is { HasExited: false }) _p.Kill(true); } catch (InvalidOperationException) { } _p?.Dispose(); }
}

/// <summary>The servers the person manages: folders under the profile, each with its own jar, properties and backups.</summary>
[FeatureAttach(140)]
public static class MinecraftFeature
{
    private static readonly Dictionary<string, GameServerProcess> Procs = [];
    public static string Root => Path.Combine(FeaturePaths.DataDirectory, "minecraft");
    public static event Action? Changed;

    public static void Attach(PageContext context)
    {
        PaletteRegistry.AddSetting(context, "minecraft", "mc.page", "minecraft");
        if (FeatureRuntime.Window is { } w) w.Closed += (_, _) => { foreach (var p in Procs.Values) p.Dispose(); };
    }

    public static IReadOnlyList<string> Servers() => Directory.Exists(Root) ? Directory.EnumerateDirectories(Root).Select(Path.GetFileName).Where(n => n is not null).Select(n => n!).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList() : [];
    public static string Folder(string name) => Path.Combine(Root, name);
    public static GameServerProcess Process(string name) { if (!Procs.TryGetValue(name, out var p)) { p = new GameServerProcess(name); p.Changed += () => Changed?.Invoke(); Procs[name] = p; } return p; }

    /// <summary>Creates the folder for a server. The name is checked first.</summary>
    public static string? Create(string name)
    {
        if (!LaunchRules.ValidName(name)) return "name";
        var folder = Folder(name);
        if (Directory.Exists(folder)) return "exists";
        Directory.CreateDirectory(folder); Changed?.Invoke();
        return null;
    }

    /// <summary>Adds a jar from a file. Its hash is computed and recorded so the person can compare it with the one they trust.</summary>
    public static (string? Error, string Sha1) AddJar(string name, string source)
    {
        if (!File.Exists(source) || !source.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) return ("jar", "");
        var folder = Folder(name); Directory.CreateDirectory(folder);
        var target = Path.Combine(folder, "server.jar");
        File.Copy(source, target, true);
        var sha = FileHash.Sha1(target);
        File.WriteAllText(Path.Combine(folder, "server.jar.sha1"), sha);
        return (null, sha);
    }

    public static string? JarHash(string name) { var f = Path.Combine(Folder(name), "server.jar.sha1"); return File.Exists(f) ? File.ReadAllText(f).Trim() : null; }

    /// <summary>The Minecraft EULA is written as accepted only after the person says so. Returns false when it was not accepted.</summary>
    public static bool AcceptEula(string name, bool accepted)
    {
        var f = Path.Combine(Folder(name), "eula.txt");
        if (!accepted) { if (File.Exists(f)) File.Delete(f); return false; }
        File.WriteAllText(f, "# Accepted by the person using this manager.\neula=true\n");
        return true;
    }

    public static bool EulaAccepted(string name) => File.Exists(Path.Combine(Folder(name), "eula.txt")) && File.ReadAllText(Path.Combine(Folder(name), "eula.txt")).Contains("eula=true");

    public static async Task<string> FetchAsync(string url, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        return await http.GetStringAsync(url, ct);
    }

    /// <summary>Downloads the official server jar for a version, with the hash the official list gives, and keeps it only when the hash matches.</summary>
    public static async Task<string?> DownloadAsync(string name, ServerDownload d, IProgress<double>? progress, CancellationToken ct)
    {
        var folder = Folder(name); Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, "server.jar.part");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            using var resp = await http.GetAsync(d.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? d.Size;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(temp))
            {
                var buffer = new byte[81920]; long done = 0; int n;
                while ((n = await src.ReadAsync(buffer, ct)) > 0) { await dst.WriteAsync(buffer.AsMemory(0, n), ct); done += n; if (total > 0) progress?.Report((double)done / total); if (done > 600L * 1024 * 1024) throw new IOException("too large"); }
            }
            if (!FileHash.Matches(temp, d.Sha1)) { File.Delete(temp); return "hash"; }
            var target = Path.Combine(folder, "server.jar");
            File.Move(temp, target, true); File.WriteAllText(Path.Combine(folder, "server.jar.sha1"), d.Sha1);
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            try { File.Delete(temp); } catch (IOException) { }
            return e is TaskCanceledException ? "cancelled" : "network";
        }
    }

    public static bool Remove(string name) { Procs.Remove(name, out var p); p?.Dispose(); var ok = FolderMover.RemoveOld(Folder(name)); Changed?.Invoke(); return ok; }
}

public static class JavaProbe
{
    /// <summary>The Java version text, or null when the program cannot be run. <c>java -version</c> writes to standard error.</summary>
    public static string? Version(string program)
    {
        try
        {
            var psi = new ProcessStartInfo(program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            psi.ArgumentList.Add("-version");
            using var p = Process.Start(psi)!;
            var text = p.StandardError.ReadToEnd() + p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(8000)) { try { p.Kill(true); } catch (InvalidOperationException) { } return null; }
            return LaunchRules.ParseJavaVersion(text).Version;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }
}
