using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Features.A;

internal static class AppearanceChecks
{
    private static Rgba Theme(string name) => name switch
    {
        "Bg" => new Rgba(255, 255, 255), "S1" => new Rgba(255, 255, 255), "Tx" => new Rgba(0x14, 0x17, 0x1F), "Dim" => new Rgba(0x3D, 0x45, 0x56), "Mut" => new Rgba(0x52, 0x5B, 0x6E),
        "Accent" => new Rgba(0xD4, 0x24, 0x6F), "OnAccent" => new Rgba(255, 255, 255), "Link" => new Rgba(0x0B, 0x5F, 0xCC), "AccentContainer" => new Rgba(0xE4, 0xEF, 0xFE), "OnAccentContainer" => new Rgba(0x0A, 0x2A, 0x5C),
        "Good" => new Rgba(0x0B, 0x61, 0x40), "Warn" => new Rgba(0x6E, 0x4B, 0), "Bad" => new Rgba(0xB0, 0x1B, 0x1B), "Info" => new Rgba(0x0B, 0x55, 0xB7), "Ln2" => new Rgba(0x81, 0x8A, 0x9F), _ => new Rgba(128, 128, 128),
    };

    public static Task Run(Action<string, bool> check)
    {
        var m = new AppearanceModel();
        check("appearance: the shipped light theme passes every contrast pair", m.Report(Theme).All(p => p.Passes));
        check("appearance: a valid override is accepted and normalised", m.TrySet("Tx", "#fff") && m.Overrides["Tx"] == "#FFFFFF");
        check("appearance: the report notices the override breaking contrast", m.Report(Theme).Any(p => p.Foreground == "Tx" && p.Background == "Bg" && !p.Passes));
        check("appearance: invalid colour or unknown element refused, nothing changes", !m.TrySet("Tx", "nope") && !m.TrySet("Nothing", "#000000") && m.Overrides.Count == 1 && m.Overrides["Tx"] == "#FFFFFF");
        m.Reset("Tx"); check("appearance: reset one element restores the theme colour", m.Effective("Tx", Theme) == Theme("Tx"));
        m.TrySet("Accent", "#3E4BD080"); check("appearance: alpha colours keep their alpha", m.Overrides["Accent"].Length == 9);
        m.Density = "compact"; m.SansFont = "Segoe UI"; m.MonoFont = "Cascadia Mono";
        var json = m.ToJson(); var n = new AppearanceModel();
        check("appearance: export and import round trip", n.Import(json) is null && n.Density == "compact" && n.SansFont == "Segoe UI" && n.Overrides["Accent"] == m.Overrides["Accent"]);
        var keep = new AppearanceModel(); keep.TrySet("Bg", "#101010");
        check("appearance: refused files change nothing", keep.Import("nope") == "not-json" && keep.Import("{\"schema\":\"x\"}") == "schema" && keep.Import(json.Replace("\"compact\"", "\"huge\"")) == "density" && keep.Import(json.Replace("\"Accent\"", "\"Wrong\"")) is { } u && u.StartsWith("unknown-element") && keep.Import(json.Replace("#3E4BD080", "red-ish")) is { } c && c.StartsWith("colour") && keep.Import(json.Replace("Segoe UI", "<script>")) == "font" && keep.Overrides["Bg"] == "#101010");
        check("appearance: oversized file refused", keep.Import(new string(' ', AppearanceModel.MaxBytes + 1)) == "too-large");
        check("appearance: font name validation", AppearanceModel.ValidFontName("Segoe UI Variable") && !AppearanceModel.ValidFontName("a;b") && !AppearanceModel.ValidFontName(new string('a', 81)));
        var dir = Path.Combine(Path.GetTempPath(), "mlc-ap-" + Guid.NewGuid().ToString("N")); var s = new Settings(dir);
        m.SaveTo(s); var back = AppearanceModel.FromSettings(new Settings(dir));
        check("appearance: settings survive a restart", back.Density == "compact" && back.Overrides["Accent"] == m.Overrides["Accent"] && back.SansFont == "Segoe UI");
        s.Set("appearance.density", "huge"); s.Set("appearance.colours", new[] { "Bg=#111111", "Evil=#000000", "Tx=bad" });
        var tough = AppearanceModel.FromSettings(new Settings(dir));
        check("appearance: bad saved values fall back instead of breaking the window", tough.Density == "comfortable" && tough.Overrides.Count == 1 && tough.Overrides["Bg"] == "#111111");
        m.ResetAll(); check("appearance: reset all", m.Overrides.Count == 0 && m.Density == "comfortable" && m.SansFont == "");
        check("appearance: every element has a string and no duplicates", AppearanceModel.Elements.Distinct().Count() == AppearanceModel.Elements.Count);
        try { Directory.Delete(dir, true); } catch { }
        return Task.CompletedTask;
    }
}
