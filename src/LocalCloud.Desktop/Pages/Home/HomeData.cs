using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Home;

public sealed record RequestRow(string Id, DateTimeOffset Time, string Service, string Operation, int Status, double Milliseconds);

/// <summary>What the Home page shows, read from the running engine and from the data folder. Nothing here is invented.</summary>
public sealed class HomeData
{
    public bool Running { get; init; }
    public EngineState State { get; init; }
    public string? Endpoint { get; init; }
    public IReadOnlyList<string> Services { get; init; } = [];
    public IReadOnlyList<RequestRow> Requests { get; init; } = [];
    public TimeSpan? Uptime { get; init; }
    public int CallsToday { get; init; }
    public int ErrorsToday { get; init; }
    public double MedianMs { get; init; }
    public long DataBytes { get; init; }
    public long DiskBytes { get; init; }
    /// <summary>Calls per second over the last 60 seconds, oldest first.</summary>
    public double[] PerSecond { get; init; } = new double[60];
    public int CallsLastSecond { get; init; }

    private static long _cachedBytes, _cachedDisk; private static DateTime _cachedAt; private static string? _cachedFolder;

    public static async Task<HomeData> LoadAsync(EngineHost engine)
    {
        var (bytes, disk) = await FolderSizeAsync(engine.DataFolder);
        if (engine.Client is null || engine.State != EngineState.Running)
            return new HomeData { State = engine.State, DataBytes = bytes, DiskBytes = disk };
        var health = await engine.Client.ControlAsync<JsonObject>("/health");
        var raw = await engine.Client.ControlAsync<JsonArray>("/requests?count=2000");
        var rows = new List<RequestRow>();
        foreach (var r in raw ?? [])
        {
            if (r is not JsonObject o || o["time"]?.GetValue<DateTimeOffset>() is not { } t) continue;
            rows.Add(new RequestRow(o["id"]?.ToString() ?? "", t, o["service"]?.ToString() ?? "", o["operation"]?.ToString() ?? "", o["status"]?.GetValue<int>() ?? 0, o["milliseconds"]?.GetValue<double>() ?? 0));
        }
        var now = DateTimeOffset.Now;
        var buckets = new double[60];
        foreach (var r in rows) { var age = (int)(now - r.Time).TotalSeconds; if (age is >= 0 and < 60) buckets[59 - age]++; }
        var today = rows.Where(r => r.Time.ToLocalTime().Date == now.Date).ToList();
        var times = today.Select(r => r.Milliseconds).Order().ToList();
        TimeSpan? uptime = null;
        try { if (engine.Connection is { } c) uptime = DateTime.Now - Process.GetProcessById(c.Pid).StartTime; } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        return new HomeData
        {
            Running = true, State = engine.State, Endpoint = engine.Connection is { } k ? new Uri(k.Endpoint).Authority : null,
            Services = (health?["services"]?.AsArray() ?? []).Select(s => s?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList(),
            Requests = rows.OrderByDescending(r => r.Time).ToList(), Uptime = uptime, CallsToday = today.Count, ErrorsToday = today.Count(r => r.Status >= 400),
            MedianMs = times.Count == 0 ? 0 : times[times.Count / 2], DataBytes = bytes, DiskBytes = disk, PerSecond = buckets, CallsLastSecond = (int)buckets[59],
        };
    }

    /// <summary>The size of the data folder and the size of its drive, measured off the UI thread and cached for fifteen seconds.</summary>
    private static async Task<(long, long)> FolderSizeAsync(string folder)
    {
        if (_cachedFolder == folder && DateTime.Now - _cachedAt < TimeSpan.FromSeconds(15)) return (_cachedBytes, _cachedDisk);
        var result = await Task.Run(() =>
        {
            long total = 0, disk = 0;
            try
            {
                if (Directory.Exists(folder)) foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)) total += f.Length;
                disk = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)) ?? "C:\\").TotalSize;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
            return (total, disk);
        });
        _cachedFolder = folder; _cachedAt = DateTime.Now; _cachedBytes = result.total; _cachedDisk = result.disk;
        return result;
    }

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1073741824.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GB",
    };

    public static string Duration(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : t.TotalMinutes >= 1 ? $"{t.Minutes} min {t.Seconds:00} s" : $"{t.Seconds} s";

    internal static JsonSerializerOptions Options { get; } = new() { PropertyNameCaseInsensitive = true };
}
