using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>One motion kind as stored: every value a person can tune.</summary>
public sealed record MotionValues(bool On, int DurationMs, int DelayMs, int StaggerMs, string Easing, double Distance, double Scale);

/// <summary>Saves, loads, validates, exports and imports the motion settings, and defines the ready-made profiles.</summary>
public static class MotionStore
{
    public const int SchemaVersion = 1;
    public const int MaxBytes = 64 * 1024;
    public static readonly IReadOnlyList<string> Easings = ["standard", "emphasized", "spring", "linear"];
    public static readonly IReadOnlyList<string> Profiles = ["Calm", "Standard", "Expressive", "Playful"];

    public static MotionValues Read(MotionKind k) => new(k.On, k.DurationMs, k.DelayMs, k.StaggerMs, k.Easing, k.Distance, k.Scale);

    public static void Write(MotionKind k, MotionValues v)
    {
        k.On = v.On; k.DurationMs = v.DurationMs; k.DelayMs = v.DelayMs; k.StaggerMs = v.StaggerMs; k.Easing = v.Easing; k.Distance = v.Distance; k.Scale = v.Scale;
    }

    /// <summary>Returns the first reason a value is out of range, or null.</summary>
    public static string? Validate(MotionValues v)
    {
        if (v.DurationMs is < 0 or > 5000) return "duration";
        if (v.DelayMs is < 0 or > 2000) return "delay";
        if (v.StaggerMs is < 0 or > 500) return "stagger";
        if (!Easings.Contains(v.Easing)) return "easing";
        if (double.IsNaN(v.Distance) || v.Distance is < 0 or > 200) return "distance";
        if (double.IsNaN(v.Scale) || v.Scale is < 0.5 or > 1.5) return "scale";
        return null;
    }

    /// <summary>The values a profile gives one kind, starting from the shipped defaults of that kind.</summary>
    public static MotionValues ForProfile(string profile, string kindId, MotionValues baseline)
    {
        var live = kindId == "live-pulse";
        return profile switch
        {
            "Calm" => baseline with { On = true, DurationMs = (int)(baseline.DurationMs * 1.4), StaggerMs = baseline.StaggerMs, Easing = "standard", Distance = Math.Round(baseline.Distance * 0.5), Scale = 1 },
            "Expressive" => baseline with { On = true, DurationMs = (int)(baseline.DurationMs * 1.2), StaggerMs = baseline.StaggerMs == 0 ? 0 : baseline.StaggerMs + 16, Easing = "emphasized", Distance = baseline.Distance * 1.5, Scale = 1 },
            "Playful" => baseline with { On = true, DurationMs = live ? baseline.DurationMs : (int)(baseline.DurationMs * 1.3), StaggerMs = baseline.StaggerMs == 0 ? 0 : baseline.StaggerMs + 30, Easing = "spring", Distance = baseline.Distance * 2, Scale = 1.05 },
            "Standard" => baseline,
            _ => throw new ArgumentException("Unknown profile: " + profile, nameof(profile)),
        };
    }

    private static readonly Dictionary<string, MotionValues> Defaults = Motion.KindIds.ToDictionary(id => id, id => Read(Motion.Get(id)));

    public static void ApplyProfile(string profile)
    {
        foreach (var id in Motion.KindIds) Write(Motion.Get(id), ForProfile(profile, id, Defaults[id]));
    }

    public static void ResetKind(string id) => Write(Motion.Get(id), Defaults[id]);
    public static void ResetAll() { foreach (var id in Motion.KindIds) ResetKind(id); Motion.Master = true; Motion.Speed = 1; }

    private static string Key(string id, string field) => "motion.kind." + id + "." + field;

    public static void Save(Settings s)
    {
        foreach (var id in Motion.KindIds)
        {
            var v = Read(Motion.Get(id));
            s.Set(Key(id, "on"), v.On); s.Set(Key(id, "ms"), v.DurationMs); s.Set(Key(id, "delay"), v.DelayMs); s.Set(Key(id, "stagger"), v.StaggerMs);
            s.Set(Key(id, "ease"), v.Easing); s.Set(Key(id, "dist"), v.Distance); s.Set(Key(id, "scale"), v.Scale);
        }
        s.Set("motion.master", Motion.Master); s.Set("motion.speed", Motion.Speed);
    }

    /// <summary>Loads saved values over the defaults. A saved value that is out of range is ignored for that kind.</summary>
    public static void Load(Settings s)
    {
        foreach (var id in Motion.KindIds)
        {
            var d = Defaults[id];
            var v = new MotionValues(s.GetBool(Key(id, "on"), d.On), s.GetInt(Key(id, "ms"), d.DurationMs), s.GetInt(Key(id, "delay"), d.DelayMs), s.GetInt(Key(id, "stagger"), d.StaggerMs), s.GetString(Key(id, "ease"), d.Easing), s.GetDouble(Key(id, "dist"), d.Distance), s.GetDouble(Key(id, "scale"), d.Scale));
            Write(Motion.Get(id), Validate(v) is null ? v : d);
        }
        Motion.Master = s.GetBool("motion.master", true); Motion.Speed = Math.Clamp(s.GetDouble("motion.speed", 1), 0.25, 4);
    }

    public static string Export()
    {
        var kinds = new JsonObject();
        foreach (var id in Motion.KindIds) { var v = Read(Motion.Get(id)); kinds[id] = new JsonObject { ["on"] = v.On, ["durationMs"] = v.DurationMs, ["delayMs"] = v.DelayMs, ["staggerMs"] = v.StaggerMs, ["easing"] = v.Easing, ["distance"] = v.Distance, ["scale"] = v.Scale }; }
        return new JsonObject { ["schema"] = "material-local-cloud/motion", ["version"] = SchemaVersion, ["master"] = Motion.Master, ["speed"] = Motion.Speed, ["kinds"] = kinds }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Validates a whole file first and applies it only when every kind in it is valid; returns the reason otherwise.</summary>
    public static string? Import(string json)
    {
        if (json.Length > MaxBytes) return "too-large";
        JsonNode? root; try { root = JsonNode.Parse(json); } catch (JsonException) { return "not-json"; }
        if (root is not JsonObject o || o["schema"]?.GetValue<string>() != "material-local-cloud/motion") return "schema";
        if (o["version"]?.GetValue<int>() != SchemaVersion) return "version";
        if (o["kinds"] is not JsonObject kinds) return "kinds";
        var staged = new Dictionary<string, MotionValues>();
        try
        {
            foreach (var (id, node) in kinds)
            {
                if (!Defaults.ContainsKey(id)) return "unknown-kind:" + id;
                var n = node as JsonObject ?? throw new FormatException();
                var v = new MotionValues(n["on"]!.GetValue<bool>(), n["durationMs"]!.GetValue<int>(), n["delayMs"]!.GetValue<int>(), n["staggerMs"]!.GetValue<int>(), n["easing"]!.GetValue<string>(), n["distance"]!.GetValue<double>(), n["scale"]!.GetValue<double>());
                if (Validate(v) is { } bad) return bad + ":" + id;
                staged[id] = v;
            }
            var speed = o["speed"]?.GetValue<double>() ?? 1; if (double.IsNaN(speed) || speed is < 0.25 or > 4) return "speed";
            var master = o["master"]?.GetValue<bool>() ?? true;
            foreach (var (id, v) in staged) Write(Motion.Get(id), v);
            Motion.Master = master; Motion.Speed = speed;
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or NullReferenceException) { return "shape"; }
        return null;
    }
}
