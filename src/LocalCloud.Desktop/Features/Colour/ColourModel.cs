using System.Globalization;
using System.Text.RegularExpressions;

namespace LocalCloud.Desktop.Features;

/// <summary>An sRGB colour with alpha. Channels are 0 to 255 and alpha 0 to 1.</summary>
public readonly record struct Rgba(double R, double G, double B, double A = 1)
{
    public Rgba Clamp() => new(Math.Clamp(R, 0, 255), Math.Clamp(G, 0, 255), Math.Clamp(B, 0, 255), Math.Clamp(A, 0, 1));
    public string Hex(bool alpha = false)
    {
        var c = Clamp();
        var s = "#" + ((int)Math.Round(c.R)).ToString("X2") + ((int)Math.Round(c.G)).ToString("X2") + ((int)Math.Round(c.B)).ToString("X2");
        return alpha || c.A < 1 ? s + ((int)Math.Round(c.A * 255)).ToString("X2") : s;
    }
}

/// <summary>Colour parsing, conversion between models, contrast and palette maths. Pure logic with no drawing.</summary>
public static class ColourModel
{
    public static readonly IReadOnlyDictionary<string, string> Named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["black"] = "#000000", ["white"] = "#FFFFFF", ["red"] = "#FF0000", ["lime"] = "#00FF00", ["blue"] = "#0000FF", ["yellow"] = "#FFFF00", ["cyan"] = "#00FFFF", ["aqua"] = "#00FFFF", ["magenta"] = "#FF00FF", ["fuchsia"] = "#FF00FF",
        ["silver"] = "#C0C0C0", ["gray"] = "#808080", ["grey"] = "#808080", ["maroon"] = "#800000", ["olive"] = "#808000", ["green"] = "#008000", ["purple"] = "#800080", ["teal"] = "#008080", ["navy"] = "#000080",
        ["orange"] = "#FFA500", ["pink"] = "#FFC0CB", ["brown"] = "#A52A2A", ["gold"] = "#FFD700", ["indigo"] = "#4B0082", ["violet"] = "#EE82EE", ["coral"] = "#FF7F50", ["salmon"] = "#FA8072", ["khaki"] = "#F0E68C", ["transparent"] = "#00000000",
    };

    private static readonly Regex Func = new(@"^(?<fn>rgba?|hsla?|hsva?|cmyk|oklch|oklab)\(\s*(?<args>[^)]*)\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>Parses #RGB, #RGBA, #RRGGBB, #RRGGBBAA, a CSS colour name, or rgb(), hsl(), hsv(), cmyk(), oklab() and oklch() notation.</summary>
    public static bool TryParse(string? text, out Rgba colour)
    {
        colour = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (Named.TryGetValue(text, out var named)) text = named;
        if (text.StartsWith('#')) return TryHex(text[1..], out colour);
        if (text.Length is 3 or 4 or 6 or 8 && text.All(Uri.IsHexDigit)) return TryHex(text, out colour);
        Match m;
        try { m = Func.Match(text); } catch (RegexMatchTimeoutException) { return false; }
        if (!m.Success) return false;
        var parts = m.Groups["args"].Value.Replace("/", " ").Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var nums = new List<double>();
        foreach (var p in parts)
        {
            var pct = p.EndsWith('%'); var raw = p.TrimEnd('%').Replace("deg", "");
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v) || double.IsInfinity(v)) return false;
            nums.Add(pct ? -1 - v : v); // negative encodes "was a percentage": -1 - pct
        }
        double P(int i, double scale) => nums[i] < 0 ? (-1 - nums[i]) / 100 * scale : nums[i];
        double Alpha(int i) => nums.Count > i ? (nums[i] < 0 ? (-1 - nums[i]) / 100 : nums[i]) : 1;
        var fn = m.Groups["fn"].Value.ToLowerInvariant();
        switch (fn)
        {
            case "rgb" or "rgba" when nums.Count is 3 or 4: colour = new Rgba(P(0, 255), P(1, 255), P(2, 255), Alpha(3)).Clamp(); return true;
            case "hsl" or "hsla" when nums.Count is 3 or 4: colour = FromHsl(Hue(nums[0]), P(1, 1), P(2, 1), Alpha(3)); return true;
            case "hsv" or "hsva" when nums.Count is 3 or 4: colour = FromHsv(Hue(nums[0]), P(1, 1), P(2, 1), Alpha(3)); return true;
            case "cmyk" when nums.Count is 4 or 5: colour = FromCmyk(P(0, 1), P(1, 1), P(2, 1), P(3, 1), Alpha(4)); return true;
            case "oklab" when nums.Count is 3 or 4: colour = FromOklab(P(0, 1), P(1, 0.4), P(2, 0.4), Alpha(3)); return true;
            case "oklch" when nums.Count is 3 or 4: colour = FromOklch(P(0, 1), P(1, 0.4), Hue(nums[2]), Alpha(3)); return true;
            default: return false;
        }
    }

    private static double Hue(double v) => v < 0 ? (-1 - v) / 100 * 360 : v;

    private static bool TryHex(string h, out Rgba colour)
    {
        colour = default;
        if (!h.All(Uri.IsHexDigit)) return false;
        if (h.Length is 3 or 4) h = string.Concat(h.Select(c => new string(c, 2)));
        if (h.Length is not (6 or 8)) return false;
        double B(int i) => int.Parse(h.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        colour = new Rgba(B(0), B(1), B(2), h.Length == 8 ? B(3) / 255 : 1);
        return true;
    }

    public static (double H, double S, double L) ToHsl(Rgba c)
    {
        double r = c.R / 255, g = c.G / 255, b = c.B / 255; var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b)); var l = (max + min) / 2; var d = max - min;
        if (d == 0) return (0, 0, l);
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        var h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
        return (h * 60, s, l);
    }

    public static Rgba FromHsl(double h, double s, double l, double a = 1)
    {
        h = ((h % 360) + 360) % 360; s = Math.Clamp(s, 0, 1); l = Math.Clamp(l, 0, 1);
        var c = (1 - Math.Abs(2 * l - 1)) * s; var x = c * (1 - Math.Abs(h / 60 % 2 - 1)); var m = l - c / 2;
        var (r, g, b) = h switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
        return new Rgba((r + m) * 255, (g + m) * 255, (b + m) * 255, a).Clamp();
    }

    public static (double H, double S, double V) ToHsv(Rgba c)
    {
        double r = c.R / 255, g = c.G / 255, b = c.B / 255; var max = Math.Max(r, Math.Max(g, b)); var min = Math.Min(r, Math.Min(g, b)); var d = max - min;
        var (h, _, _) = ToHsl(c);
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static Rgba FromHsv(double h, double s, double v, double a = 1)
    {
        s = Math.Clamp(s, 0, 1); v = Math.Clamp(v, 0, 1);
        var l = v * (1 - s / 2); var sl = l is 0 or 1 ? 0 : (v - l) / Math.Min(l, 1 - l);
        return FromHsl(h, sl, l, a);
    }

    public static (double C, double M, double Y, double K) ToCmyk(Rgba c)
    {
        double r = c.R / 255, g = c.G / 255, b = c.B / 255; var k = 1 - Math.Max(r, Math.Max(g, b));
        if (k >= 1) return (0, 0, 0, 1);
        return ((1 - r - k) / (1 - k), (1 - g - k) / (1 - k), (1 - b - k) / (1 - k), k);
    }

    public static Rgba FromCmyk(double c, double m, double y, double k, double a = 1)
    {
        c = Math.Clamp(c, 0, 1); m = Math.Clamp(m, 0, 1); y = Math.Clamp(y, 0, 1); k = Math.Clamp(k, 0, 1);
        return new Rgba(255 * (1 - c) * (1 - k), 255 * (1 - m) * (1 - k), 255 * (1 - y) * (1 - k), a);
    }

    private static double ToLinear(double v) { v /= 255; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
    private static double FromLinear(double v) { v = Math.Clamp(v, 0, 1); return 255 * (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055); }

    public static (double L, double A, double B) ToOklab(Rgba c)
    {
        double r = ToLinear(c.R), g = ToLinear(c.G), b = ToLinear(c.B);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return (0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s, 1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s, 0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }

    public static Rgba FromOklab(double L, double a, double b, double alpha = 1)
    {
        var l = Math.Pow(L + 0.3963377774 * a + 0.2158037573 * b, 3); var m = Math.Pow(L - 0.1055613458 * a - 0.0638541728 * b, 3); var s = Math.Pow(L - 0.0894841775 * a - 1.2914855480 * b, 3);
        return new Rgba(FromLinear(4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s), FromLinear(-1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s), FromLinear(-0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s), alpha).Clamp();
    }

    public static (double L, double C, double H) ToOklch(Rgba c) { var (l, a, b) = ToOklab(c); var h = Math.Atan2(b, a) * 180 / Math.PI; return (l, Math.Sqrt(a * a + b * b), h < 0 ? h + 360 : h); }
    public static Rgba FromOklch(double l, double c, double h, double alpha = 1) => FromOklab(l, c * Math.Cos(h * Math.PI / 180), c * Math.Sin(h * Math.PI / 180), alpha);

    /// <summary>WCAG relative luminance of an opaque colour.</summary>
    public static double Luminance(Rgba c) => 0.2126 * ToLinear(c.R) + 0.7152 * ToLinear(c.G) + 0.0722 * ToLinear(c.B);

    /// <summary>The colour as it looks over a background, so a translucent foreground is judged by what is actually seen.</summary>
    public static Rgba Over(Rgba fore, Rgba back) => new(fore.R * fore.A + back.R * (1 - fore.A), fore.G * fore.A + back.G * (1 - fore.A), fore.B * fore.A + back.B * (1 - fore.A), 1);

    public static double Contrast(Rgba fore, Rgba back)
    {
        var f = Over(fore, Over(back, new Rgba(255, 255, 255)));
        var b = Over(back, new Rgba(255, 255, 255));
        var l1 = Luminance(f); var l2 = Luminance(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    public sealed record ContrastVerdict(double Ratio, bool AaNormal, bool AaLarge, bool AaaNormal, bool AaaLarge, bool Ui);
    public static ContrastVerdict Verdict(Rgba fore, Rgba back) { var r = Contrast(fore, back); return new(r, r >= 4.5, r >= 3, r >= 7, r >= 4.5, r >= 3); }

    /// <summary>Moves the foreground lightness (in OKLCH) just far enough to reach the target ratio, keeping hue and chroma.</summary>
    public static Rgba AdjustForContrast(Rgba fore, Rgba back, double target = 4.5)
    {
        if (Contrast(fore, back) >= target) return fore;
        var (l, c, h) = ToOklch(fore); var lighter = Luminance(back) < 0.18;
        for (var step = 1; step <= 100; step++)
        {
            var nl = Math.Clamp(l + (lighter ? 1 : -1) * step * 0.01, 0, 1); var candidate = FromOklch(nl, c, h, 1);
            if (Contrast(candidate, back) >= target) return candidate;
        }
        return lighter ? new Rgba(255, 255, 255) : new Rgba(0, 0, 0);
    }

    public static IReadOnlyList<(string Format, string Text)> Translate(Rgba c)
    {
        var inv = CultureInfo.InvariantCulture; var (h, s, l) = ToHsl(c); var (hv, sv, v) = ToHsv(c); var (cy, m, y, k) = ToCmyk(c); var (ol, oa, ob) = ToOklab(c); var (ll, lc, lh) = ToOklch(c);
        string N(double d, int p = 0) => Math.Round(d, p).ToString("0." + new string('#', p), inv);
        var alpha = c.A < 1 ? " / " + N(c.A, 3) : "";
        return
        [
            ("Hex", c.Hex()), ("Hex with alpha", c.Hex(true)),
            ("RGB", $"rgb({N(c.R)} {N(c.G)} {N(c.B)}{alpha})"),
            ("HSL", $"hsl({N(h)} {N(s * 100)}% {N(l * 100)}%{alpha})"), ("HSV", $"hsv({N(hv)} {N(sv * 100)}% {N(v * 100)}%{alpha})"),
            ("CMYK", $"cmyk({N(cy * 100)}% {N(m * 100)}% {N(y * 100)}% {N(k * 100)}%)"),
            ("OKLab", $"oklab({N(ol, 4)} {N(oa, 4)} {N(ob, 4)}{alpha})"), ("OKLCH", $"oklch({N(ll, 4)} {N(lc, 4)} {N(lh, 2)}{alpha})"),
            ("Luminance", N(Luminance(c), 4)),
        ];
    }

    public static IReadOnlyList<Rgba> Palette(Rgba c, string kind)
    {
        var (h, s, l) = ToHsl(c);
        Rgba Rot(double d) => FromHsl(h + d, s, l, c.A);
        return kind switch
        {
            "complementary" => [c, Rot(180)],
            "analogous" => [Rot(-30), c, Rot(30)],
            "triad" => [c, Rot(120), Rot(240)],
            "tetrad" => [c, Rot(90), Rot(180), Rot(270)],
            "split" => [c, Rot(150), Rot(210)],
            "tints" => Enumerable.Range(0, 9).Select(i => FromHsl(h, s, 0.95 - i * 0.1, c.A)).ToList(),
            "shades" => Enumerable.Range(0, 9).Select(i => FromHsl(h, s, l * (1 - i / 8.0), c.A)).ToList(),
            _ => throw new ArgumentException("Unknown palette: " + kind, nameof(kind)),
        };
    }

    public static readonly IReadOnlyList<string> PaletteKinds = ["complementary", "analogous", "triad", "tetrad", "split", "tints", "shades"];
}
