using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Theme;

/// <summary>
/// Colour, shape and type tokens, taken from the checked-in design boards. Every colour is a dynamic resource,
/// so a theme or accent change repaints the whole window without rebuilding it.
/// </summary>
public static class Tokens
{
    // The palette of the checked-in boards: a neutral surface ladder, a dark global bar and one accent.
    private static readonly Dictionary<string, string> Dark = new()
    {
        ["Bg"] = "#101117", ["S0"] = "#15171E", ["S1"] = "#1A1C25", ["S2"] = "#21242F", ["S3"] = "#2B2F3C", ["S4"] = "#3A4051",
        ["Tx"] = "#E8EAF1", ["Dim"] = "#BAC0CF", ["Mut"] = "#A1A9BB", ["Ln"] = "#343A4A", ["Ln2"] = "#667087",
        ["Good"] = "#5FD79B", ["GoodC"] = "#14352A", ["Warn"] = "#F2C94C", ["WarnC"] = "#3A3217",
        ["Bad"] = "#FF8F86", ["BadC"] = "#451F22", ["Info"] = "#7DB8FF", ["InfoC"] = "#15304F",
        ["C1"] = "#6675E8", ["C2"] = "#1FA88A", ["C3"] = "#B8478E", ["Scrim"] = "#B0050610",
        ["Gb"] = "#0A0B0F", ["Link"] = "#7DB8FF", ["Sel"] = "#172D4C", ["SelLn"] = "#2F62A8", ["OnSel"] = "#D3E5FF",
    };

    private static readonly Dictionary<string, string> Light = new()
    {
        ["Bg"] = "#EEF0F4", ["S0"] = "#F8F9FB", ["S1"] = "#FFFFFF", ["S2"] = "#F3F5F8", ["S3"] = "#E7EAF0", ["S4"] = "#D5DAE4",
        ["Tx"] = "#14171F", ["Dim"] = "#3D4556", ["Mut"] = "#525B6E", ["Ln"] = "#D4D9E3", ["Ln2"] = "#818A9F",
        ["Good"] = "#0B6140", ["GoodC"] = "#DDF4E8", ["Warn"] = "#6E4B00", ["WarnC"] = "#FCEFC9",
        ["Bad"] = "#B01B1B", ["BadC"] = "#FDE3E1", ["Info"] = "#0B55B7", ["InfoC"] = "#E1EDFD",
        ["C1"] = "#3E4BD0", ["C2"] = "#14937F", ["C3"] = "#9C2F66", ["Scrim"] = "#80101428",
        ["Gb"] = "#16181F", ["Link"] = "#0B5FCC", ["Sel"] = "#E4EFFE", ["SelLn"] = "#8FBAF2", ["OnSel"] = "#0A2A5C",
    };

    public const string DefaultAccent = "#D4246F";
    public static readonly string[] AccentPresets = ["#D4246F", "#3E4BD0", "#14937F", "#B8478E", "#F2C94C", "#FF8F86"];
    public static bool IsDark { get; private set; }
    public static string Accent { get; private set; } = DefaultAccent;

    // Both typefaces ship inside the app (Assets/Fonts, see scripts/vendor-fonts.mjs); the system faces are only a fallback.
    public static FontFamily Sans { get; private set; } = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Roboto Flex, Segoe UI Variable Text, Segoe UI");
    public static FontFamily Mono { get; private set; } = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#JetBrains Mono, Cascadia Mono, Consolas");
    public static FontFamily Symbols { get; } = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Material Symbols Rounded Outline");

    /// <summary>Spacing multiplier from the density setting: compact, comfortable or spacious.</summary>
    public static double Density { get; private set; } = 1;

    /// <summary>Applies the typefaces and the density chosen in Appearance. An empty name keeps the bundled face; the bundled face is always the fallback.</summary>
    public static void SetLook(string sansName, string monoName, string density)
    {
        const string bundledSans = "./Assets/Fonts/#Roboto Flex, Segoe UI Variable Text, Segoe UI", bundledMono = "./Assets/Fonts/#JetBrains Mono, Cascadia Mono, Consolas";
        Sans = new FontFamily(new Uri("pack://application:,,,/"), (sansName.Length > 0 ? sansName + ", " : "") + bundledSans);
        Mono = new FontFamily(new Uri("pack://application:,,,/"), (monoName.Length > 0 ? monoName + ", " : "") + bundledMono);
        Density = density switch { "compact" => 0.8, "spacious" => 1.25, _ => 1 };
    }

    public static bool SystemPrefersDark()
    {
        try { return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0; }
        catch (Exception e) when (e is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return true; }
    }

    public static bool Resolve(string mode) => mode switch { "light" => false, "system" => SystemPrefersDark(), _ => true };

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static bool TryParse(string hex, out Color color)
    {
        try { color = Parse(hex); return true; }
        catch (FormatException) { color = default; return false; }
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static double Luminance(Color c)
    {
        static double L(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    public static double Contrast(Color a, Color b)
    {
        var x = Luminance(a); var y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary>Writes every token into the application resources.</summary>
    public static void Apply(ResourceDictionary resources, string mode, string accent, bool highContrast)
    {
        IsDark = Resolve(mode);
        if (!TryParse(accent, out var a)) { a = Parse(DefaultAccent); accent = DefaultAccent; }
        Accent = accent;
        var palette = new Dictionary<string, string>(IsDark ? Dark : Light);
        var bg = Parse(palette["Bg"]);
        var tx = Parse(palette["Tx"]);
        // The accent is the primary colour; in dark mode it is lifted toward white so it stays readable.
        var primary = IsDark ? Mix(a, Colors.White, 0.38) : a;
        var onPrimary = Contrast(primary, Colors.White) >= Contrast(primary, Parse("#17060E")) ? Colors.White : Parse("#17060E");
        // Selection and tonal controls use the board's calm blue container, so the accent stays for primary actions.
        var container = Parse(palette["Sel"]);
        var onContainer = Parse(palette["OnSel"]);
        if (highContrast)
        {
            palette["Tx"] = IsDark ? "#FFFFFF" : "#000000";
            palette["Dim"] = palette["Tx"]; palette["Mut"] = palette["Tx"];
            palette["Ln"] = IsDark ? "#FFFFFF" : "#000000"; palette["Ln2"] = palette["Ln"];
            palette["Bg"] = IsDark ? "#000000" : "#FFFFFF";
            primary = IsDark ? Colors.Yellow : Colors.Navy;
            onPrimary = IsDark ? Colors.Black : Colors.White;
        }
        foreach (var (name, hex) in palette) Put(resources, name, Parse(hex));
        Put(resources, "Accent", primary);
        Put(resources, "OnAccent", onPrimary);
        Put(resources, "AccentContainer", container);
        Put(resources, "OnAccentContainer", onContainer);
        // The vault stage is always dark, so its key colours are bright in both themes.
        Put(resources, "StageGood", Parse("#5FD79B")); Put(resources, "StageBad", Parse("#FF8F86")); Put(resources, "StageWarn", Parse("#F2C94C")); Put(resources, "StageDim", Parse("#8791A8"));
        Put(resources, "KeyA", Parse("#F2C94C"));
        Put(resources, "KeyB", Parse("#7DB8FF"));
        Put(resources, "GbTx", Parse("#E8EAF1"));
        Put(resources, "GbDim", Parse("#BAC0CF"));
        Put(resources, "GbHover", Color.FromArgb(0x26, 255, 255, 255));
        Put(resources, "Hover", Color.FromArgb(IsDark ? (byte)0x18 : (byte)0x14, tx.R, tx.G, tx.B));
        Put(resources, "Press", Color.FromArgb(IsDark ? (byte)0x28 : (byte)0x22, tx.R, tx.G, tx.B));
        _ = bg;
    }

    private static void Put(ResourceDictionary resources, string name, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        resources[name] = brush;
        resources[name + "Color"] = color;
    }

    // Shape tokens (corner radius, dp) from the boards.
    public static readonly CornerRadius Xs = new(6), Sm = new(10), Md = new(14), Lg = new(20), Pill = new(12);
    // Type scale (size, weight).
    public static class Type
    {
        public const double Display = 28, Headline = 22, Title = 16, Body = 13, Label = 12, Caption = 11;
    }
}
