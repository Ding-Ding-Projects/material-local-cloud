using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>One preset: what it creates and sets, stated as lines the person reads before applying it.</summary>
public sealed record EditorPreset(string Id, string NameKey, string DescriptionKey, IReadOnlyDictionary<string, object> Values, IReadOnlyList<string> Lines);

/// <summary>An editor that can open to nothing, its real defaults and its presets. Defaults are the single source: the first preset and reset use the same values.</summary>
public sealed record EditorDefinition(string Id, string NameKey, IReadOnlyDictionary<string, object> Defaults, Func<IReadOnlyList<EditorPreset>> Presets)
{
    /// <summary>The preset that starts from the real defaults. Built from <see cref="Defaults"/> only, so it cannot disagree with reset.</summary>
    public EditorPreset DefaultsPreset => new(Id + ".defaults", "preset.defaults", "preset.defaults.desc", Defaults, Defaults.Select(d => d.Key + " = " + Show(d.Value)).ToList());
    public static string Show(object v) => v is string s ? (s.Length > 60 ? s[..60] + "…" : s) : v?.ToString() ?? "";
}

/// <summary>Applies presets as one recorded, undoable action. The undo token keeps the previous value of every key the preset touched.</summary>
public static class PresetEngine
{
    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> Undo = [];
    public static readonly List<EditorDefinition> Editors = [];
    public static void Register(EditorDefinition e) { Editors.RemoveAll(x => x.Id == e.Id); Editors.Add(e); }

    private static string Snapshot(Settings s, string key) => JsonNode.Parse(s.Export()) is JsonObject o && o.TryGetPropertyValue(key, out var n) && n is not null ? n.ToJsonString() : "\u0000";

    private static void Put(Settings s, string key, object v)
    {
        switch (v)
        {
            case bool b: s.Set(key, b); break;
            case int i: s.Set(key, i); break;
            case double d: s.Set(key, d); break;
            case string t: s.Set(key, t); break;
        }
    }

    private static void PutJson(Settings s, string key, string json)
    {
        if (json == "\u0000") { s.Remove(key); return; }
        try
        {
            switch (JsonNode.Parse(json))
            {
                case JsonValue v when v.TryGetValue<bool>(out var b): s.Set(key, b); break;
                case JsonValue v when v.TryGetValue<int>(out var i): s.Set(key, i); break;
                case JsonValue v when v.TryGetValue<double>(out var d): s.Set(key, d); break;
                case JsonValue v when v.TryGetValue<string>(out var t): s.Set(key, t); break;
            }
        }
        catch (JsonException) { s.Remove(key); }
    }

    /// <summary>Applies the preset, remembers how to undo it and records one revision in the local history.</summary>
    public static void Apply(Settings s, EditorDefinition editor, EditorPreset preset)
    {
        var before = preset.Values.Keys.ToDictionary(k => k, k => Snapshot(s, k));
        Undo[editor.Id] = before;
        foreach (var (k, v) in preset.Values) Put(s, k, v);
        HistoryFeature.Store?.RecordSettled("preset", editor.Id + ": " + preset.Id);
    }

    public static bool CanUndo(EditorDefinition editor) => Undo.ContainsKey(editor.Id);

    public static bool UndoLast(Settings s, EditorDefinition editor)
    {
        if (!Undo.Remove(editor.Id, out var before)) return false;
        foreach (var (k, json) in before) PutJson(s, k, json);
        HistoryFeature.Store?.RecordSettled("undo", editor.Id + ": preset undone");
        return true;
    }

    /// <summary>Reset to defaults applies the defaults preset, so reset and the preset are the same action.</summary>
    public static void Reset(Settings s, EditorDefinition editor) => Apply(s, editor, editor.DefaultsPreset);
}

/// <summary>The editors that open to nothing in this app, with presets derived from their real defaults.</summary>
[FeatureAttach(45)]
public static class BlankEditorsFeature
{
    public static string RulesJson(params ScheduleRule[] rules) => JsonSerializer.Serialize(ScheduleEvaluator.Normalize(rules));

    public static readonly EditorDefinition Schedules = new("schedules", "be.schedules",
        new Dictionary<string, object> { [ScheduleFeature.RulesKey] = "[]" },
        () =>
        [
            new("schedules.night", "be.sched.night", "be.sched.night.desc", new Dictionary<string, object> { [ScheduleFeature.RulesKey] = RulesJson(new ScheduleRule { Label = "Night theme", Setting = ScheduleSettings.Theme, Value = "Dark", Start = "20:00", End = "07:00" }) }, ["Theme = Dark", "20:00 to 07:00, every day"]),
            new("schedules.evening", "be.sched.evening", "be.sched.evening.desc", new Dictionary<string, object> { [ScheduleFeature.RulesKey] = RulesJson(new ScheduleRule { Label = "Evening text", Setting = ScheduleSettings.FontSize, Value = "16", Start = "18:00", End = "22:00" }) }, ["Font size = 16", "18:00 to 22:00, every day"]),
            new("schedules.calm", "be.sched.calm", "be.sched.calm.desc", new Dictionary<string, object> { [ScheduleFeature.RulesKey] = RulesJson(new ScheduleRule { Label = "Calm night", Setting = ScheduleSettings.Motion, Value = "Reduced", Start = "21:00", End = "07:00" }) }, ["Motion = Reduced", "21:00 to 07:00, every day"]),
        ]);

    public static readonly EditorDefinition Quiet = new("quiet", "be.quiet",
        new Dictionary<string, object> { ["notif.quiet.on"] = false, ["notif.quiet.start"] = "22:00", ["notif.quiet.end"] = "07:00", ["notif.quiet.errors"] = true },
        () =>
        [
            new("quiet.night", "be.quiet.night", "be.quiet.night.desc", new Dictionary<string, object> { ["notif.quiet.on"] = true, ["notif.quiet.start"] = "22:00", ["notif.quiet.end"] = "07:00", ["notif.quiet.errors"] = true }, ["Quiet hours on", "22:00 to 07:00", "Errors break through"]),
            new("quiet.workday", "be.quiet.work", "be.quiet.work.desc", new Dictionary<string, object> { ["notif.quiet.on"] = true, ["notif.quiet.start"] = "18:00", ["notif.quiet.end"] = "09:00", ["notif.quiet.errors"] = true }, ["Quiet hours on", "18:00 to 09:00", "Errors break through"]),
            new("quiet.total", "be.quiet.total", "be.quiet.total.desc", new Dictionary<string, object> { ["notif.quiet.on"] = true, ["notif.quiet.start"] = "00:00", ["notif.quiet.end"] = "23:59", ["notif.quiet.errors"] = false }, ["Quiet hours on", "00:00 to 23:59", "Errors do not break through"]),
        ]);

    public static void Attach(PageContext context)
    {
        PresetEngine.Register(Schedules); PresetEngine.Register(Quiet);
        PaletteRegistry.AddSetting(context, "presets", "be.page", "blank-editors");
    }
}
