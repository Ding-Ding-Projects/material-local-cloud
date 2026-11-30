using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Desktop.Features;

/// <summary>A colour pair that must stay readable, and what the pair currently measures.</summary>
public sealed record ContrastPair(string Foreground, string Background, double Required, double Ratio, bool Passes);

/// <summary>
/// Per-element colour overrides, fonts and density. This is the data and the rules; applying colours to the running window is done by
/// the page through the application resources.
/// </summary>
public sealed class AppearanceModel
{
    public const int SchemaVersion = 1;
    public const int MaxBytes = 32 * 1024;

    /// <summary>The theme elements a person can recolour, in the order the editor lists them.</summary>
    public static readonly IReadOnlyList<string> Elements =
    [
        "Bg", "S0", "S1", "S2", "S3", "S4", "Tx", "Dim", "Mut", "Ln", "Ln2", "Accent", "OnAccent", "AccentContainer", "OnAccentContainer",
        "Good", "Warn", "Bad", "Info", "Link", "Sel", "SelLn", "OnSel", "Gb",
    ];

    /// <summary>The pairs whose contrast is checked, with the ratio each needs (WCAG: 4.5 for text, 3 for lines and large parts).</summary>
    public static readonly IReadOnlyList<(string Fore, string Back, double Need)> Pairs =
    [
        ("Tx", "Bg", 4.5), ("Tx", "S1", 4.5), ("Dim", "S1", 4.5), ("Mut", "S1", 4.5), ("OnAccent", "Accent", 4.5), ("Link", "S1", 4.5), ("OnAccentContainer", "AccentContainer", 4.5),
        ("Good", "S1", 3), ("Warn", "S1", 3), ("Bad", "S1", 3), ("Info", "S1", 3), ("Ln2", "S1", 3),
    ];

    public static readonly IReadOnlyList<string> Densities = ["compact", "comfortable", "spacious"];

    public Dictionary<string, string> Overrides { get; } = new(StringComparer.Ordinal);
    public string Density { get; set; } = "comfortable";
    public string SansFont { get; set; } = "";
    public string MonoFont { get; set; } = "";

    public static bool IsElement(string name) => Elements.Contains(name);

    /// <summary>Sets one override. The hex must be #RRGGBB or #RRGGBBAA; anything else is refused and nothing changes.</summary>
    public bool TrySet(string element, string hex)
    {
        if (!IsElement(element) || !ColourModel.TryParse(hex, out var c)) return false;
        Overrides[element] = c.Hex(c.A < 1);
        return true;
    }

    public void Reset(string element) => Overrides.Remove(element);
    public void ResetAll() { Overrides.Clear(); Density = "comfortable"; SansFont = ""; MonoFont = ""; }

    /// <summary>The colour of an element: the override when there is one, otherwise what the theme supplies.</summary>
    public Rgba Effective(string element, Func<string, Rgba> theme) => Overrides.TryGetValue(element, out var hex) && ColourModel.TryParse(hex, out var c) ? c : theme(element);

    public IReadOnlyList<ContrastPair> Report(Func<string, Rgba> theme) =>
        Pairs.Select(p => { var r = ColourModel.Contrast(Effective(p.Fore, theme), Effective(p.Back, theme)); return new ContrastPair(p.Fore, p.Back, p.Need, r, r >= p.Need); }).ToList();

    public static bool ValidFontName(string name) => name.Length <= 80 && name.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or ',');

    public string ToJson() => new JsonObject
    {
        ["schema"] = "material-local-cloud/appearance", ["version"] = SchemaVersion, ["density"] = Density, ["sansFont"] = SansFont, ["monoFont"] = MonoFont,
        ["colours"] = new JsonObject(Overrides.OrderBy(o => o.Key).Select(o => KeyValuePair.Create(o.Key, (JsonNode?)o.Value))),
    }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    /// <summary>Reads a file whole before changing anything; returns the reason it was refused, or null after applying it.</summary>
    public string? Import(string json)
    {
        if (json.Length > MaxBytes) return "too-large";
        JsonNode? root; try { root = JsonNode.Parse(json); } catch (JsonException) { return "not-json"; }
        if (root is not JsonObject o || o["schema"]?.GetValue<string>() != "material-local-cloud/appearance") return "schema";
        if (o["version"]?.GetValue<int>() != SchemaVersion) return "version";
        var density = o["density"]?.GetValue<string>() ?? "comfortable"; if (!Densities.Contains(density)) return "density";
        var sans = o["sansFont"]?.GetValue<string>() ?? ""; var mono = o["monoFont"]?.GetValue<string>() ?? ""; if (!ValidFontName(sans) || !ValidFontName(mono)) return "font";
        var staged = new Dictionary<string, string>();
        if (o["colours"] is JsonObject colours)
            foreach (var (k, v) in colours)
            {
                if (!IsElement(k)) return "unknown-element:" + k;
                if (v is not JsonValue jv || !jv.TryGetValue<string>(out var hex) || !ColourModel.TryParse(hex, out var c)) return "colour:" + k;
                staged[k] = c.Hex(c.A < 1);
            }
        Overrides.Clear(); foreach (var (k, v) in staged) Overrides[k] = v;
        Density = density; SansFont = sans; MonoFont = mono;
        return null;
    }

    public static AppearanceModel FromSettings(Services.Settings s)
    {
        var m = new AppearanceModel { Density = s.GetString("appearance.density", "comfortable"), SansFont = s.GetString("appearance.sans", ""), MonoFont = s.GetString("appearance.mono", "") };
        if (!Densities.Contains(m.Density)) m.Density = "comfortable";
        if (!ValidFontName(m.SansFont)) m.SansFont = ""; if (!ValidFontName(m.MonoFont)) m.MonoFont = "";
        foreach (var line in s.GetList("appearance.colours")) { var i = line.IndexOf('='); if (i > 0) m.TrySet(line[..i], line[(i + 1)..]); }
        return m;
    }

    public void SaveTo(Services.Settings s)
    {
        s.Set("appearance.density", Density); s.Set("appearance.sans", SansFont); s.Set("appearance.mono", MonoFont);
        s.Set("appearance.colours", Overrides.OrderBy(o => o.Key).Select(o => o.Key + "=" + o.Value));
    }
}
