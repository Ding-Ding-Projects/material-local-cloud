using System.Text.Json;

namespace LocalCloud.Client.Guard;

/// <summary>Every file the app and the guard share lives in one state folder for the current person.</summary>
public sealed class GuardFiles(string folder)
{
    public string Folder { get; } = Directory.CreateDirectory(folder).FullName;
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaterialLocalCloud", "guard");

    public string Config => Path.Combine(Folder, "guard-config.json");
    public string GuardRecord => Path.Combine(Folder, "guard.json");
    public string AppRecord => Path.Combine(Folder, "app.json");
    public string Heartbeat => Path.Combine(Folder, "heartbeat.json");
    public string CleanExit => Path.Combine(Folder, "clean-exit.json");
    public string EngineStop => Path.Combine(Folder, "engine-stop.json");
    public string Recovery => Path.Combine(Folder, "recovery.json");
    public string Offer => Path.Combine(Folder, "pending-offer.json");
    public string Off => Path.Combine(Folder, "guard.off");
    public string Ledger => Path.Combine(Folder, "restarts.json");
    public string Incidents => Path.Combine(Folder, "incidents.jsonl");
    public string CrashFolder => Path.Combine(Folder, "crashes");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Write to a temporary file and swap it in, so a reader never sees half a file.</summary>
    public static void Write(string path, string text)
    {
        var temp = path + "." + Environment.ProcessId + "." + Environment.CurrentManagedThreadId + ".tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, true);
    }

    public static void WriteJson<T>(string path, T value) => Write(path, JsonSerializer.Serialize(value, Json));

    public static T? ReadJson<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    public static void Delete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // ---- the app side ----------------------------------------------------------------------------------------

    /// <summary>Announce this process as the current app and clear the previous session's clean-exit mark.</summary>
    public void AnnounceApp(ProcessIdentity self)
    {
        Delete(CleanExit);
        Delete(Heartbeat);
        WriteJson(AppRecord, self);
        BeatNow(self);
    }

    public enum Ending { None, Clean, Unclean }

    /// <summary>How the previous app session ended. Read it before <see cref="AnnounceApp"/>, which clears the evidence.</summary>
    public Ending PreviousSessionEnded()
    {
        if (ReadJson<ProcessIdentity>(AppRecord) is not { } previous) return Ending.None;
        if (previous.Matches()) return Ending.None; // still running: this is not a new session
        return WasClean(previous) ? Ending.Clean : Ending.Unclean;
    }

    public void BeatNow(ProcessIdentity self) => WriteJson(Heartbeat, new Beat(self.Pid, DateTime.UtcNow.Ticks));
    public Beat? ReadBeat() => ReadJson<Beat>(Heartbeat);

    /// <summary>A deliberate close, written last. Only this exact process's mark counts as clean.</summary>
    public void MarkCleanExit(ProcessIdentity self, string reason) => WriteJson(CleanExit, new CleanMark(self, reason, DateTime.UtcNow.Ticks));

    public bool WasClean(ProcessIdentity app) => ReadJson<CleanMark>(CleanExit) is { } m && m.Who.Pid == app.Pid && Math.Abs(m.Who.StartUtcTicks - app.StartUtcTicks) <= TimeSpan.TicksPerSecond;

    /// <summary>Written before the app stops the engine on purpose, so the guard does not bring it back.</summary>
    public void MarkEngineStopping(int pid) => WriteJson(EngineStop, new EngineStopMark(pid, DateTime.UtcNow.Ticks));
    public void ClearEngineStopping() => Delete(EngineStop);
    public bool EngineStopWasDeliberate(int pid) => ReadJson<EngineStopMark>(EngineStop) is { } m && m.Pid == pid;

    public Recovery? TakeRecovery()
    {
        var r = ReadJson<Recovery>(Recovery);
        if (r is not null) Delete(Recovery);
        return r;
    }

    public bool GuardEnabled { get => !File.Exists(Off); set { if (value) Delete(Off); else Write(Off, "off"); } }

    // ---- incidents -------------------------------------------------------------------------------------------

    public const int MaxIncidents = 200;

    public void AddIncident(string kind, string detail)
    {
        try
        {
            var line = JsonSerializer.Serialize(new Incident(DateTime.UtcNow.Ticks, kind, detail), Json);
            var existing = File.Exists(Incidents) ? File.ReadAllLines(Incidents).ToList() : [];
            existing.Add(line);
            if (existing.Count > MaxIncidents) existing = existing[^MaxIncidents..];
            Write(Incidents, string.Join('\n', existing) + "\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public IReadOnlyList<Incident> ReadIncidents()
    {
        try
        {
            if (!File.Exists(Incidents)) return [];
            return File.ReadAllLines(Incidents).Select(l => { try { return JsonSerializer.Deserialize<Incident>(l, Json); } catch (JsonException) { return null; } }).OfType<Incident>().ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    // ---- restart ledger --------------------------------------------------------------------------------------

    public Ledger ReadLedger() => ReadJson<Ledger>(Ledger) ?? new Ledger([], []);
    public void WriteLedger(Ledger ledger) => WriteJson(Ledger, ledger);
}

public sealed record Beat(int Pid, long UtcTicks);
public sealed record CleanMark(ProcessIdentity Who, string Reason, long UtcTicks);
public sealed record EngineStopMark(int Pid, long UtcTicks);
public sealed record Recovery(long UtcTicks, string Kind, string Message, string? CrashReport);
public sealed record Incident(long UtcTicks, string Kind, string Detail);
public sealed record Ledger(List<long> App, List<long> Engine)
{
    public static int Within(List<long> stamps, TimeSpan window) => stamps.Count(t => DateTime.UtcNow.Ticks - t < window.Ticks);
}
