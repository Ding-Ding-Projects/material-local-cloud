using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Desktop.Services;

/// <summary>Per-person settings kept in one JSON file. Unknown keys survive a save.</summary>
public sealed class Settings
{
    private readonly string _file;
    private JsonObject _data = new();
    public event Action<string>? Changed;

    public Settings(string folder)
    {
        Folder = folder;
        Directory.CreateDirectory(folder);
        _file = Path.Combine(folder, "settings.json");
        try { if (File.Exists(_file)) _data = JsonNode.Parse(File.ReadAllText(_file)) as JsonObject ?? new(); }
        catch (Exception e) when (e is IOException or JsonException) { _data = new(); }
    }

    public string Folder { get; }
    public bool IsFirstRun => !_data.ContainsKey("onboarded");

    public string GetString(string key, string fallback) => _data[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : fallback;
    public bool GetBool(string key, bool fallback) => _data[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
    public double GetDouble(string key, double fallback) => _data[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d : fallback;
    public int GetInt(string key, int fallback) => _data[key] is JsonValue v && v.TryGetValue<int>(out var d) ? d : fallback;
    public IReadOnlyList<string> GetList(string key) => _data[key] is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").ToList() : [];

    public void Set(string key, string value) => Put(key, JsonValue.Create(value));
    public void Set(string key, bool value) => Put(key, JsonValue.Create(value));
    public void Set(string key, double value) => Put(key, JsonValue.Create(value));
    public void Set(string key, int value) => Put(key, JsonValue.Create(value));
    public void Set(string key, IEnumerable<string> value) => Put(key, new JsonArray(value.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()));
    public void Remove(string key) { _data.Remove(key); Save(); Changed?.Invoke(key); }

    private void Put(string key, JsonNode? value)
    {
        _data[key] = value;
        Save();
        Changed?.Invoke(key);
    }

    /// <summary>Restores every preference to its default. The first-run marker stays.</summary>
    public void Reset()
    {
        var keep = _data["onboarded"];
        _data = new JsonObject();
        if (keep is not null) _data["onboarded"] = keep.DeepClone();
        Save();
        Changed?.Invoke("*");
    }

    public string Export() => _data.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    private void Save()
    {
        try { File.WriteAllText(_file, _data.ToJsonString()); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
