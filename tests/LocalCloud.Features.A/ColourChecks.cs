using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class ColourChecks
{
    private static bool Near(Rgba a, Rgba b, double tol = 1.01) => Math.Abs(a.R - b.R) <= tol && Math.Abs(a.G - b.G) <= tol && Math.Abs(a.B - b.B) <= tol;

    public static Task Run(Action<string, bool> check)
    {
        check("colour: parses #RGB, #RRGGBB, #RRGGBBAA and names", ColourModel.TryParse("#f00", out var a) && a == new Rgba(255, 0, 0) && ColourModel.TryParse("3E4BD0", out var b) && b.B == 208 && ColourModel.TryParse("#00000080", out var c) && Math.Abs(c.A - 128 / 255.0) < 1e-9 && ColourModel.TryParse("Teal", out var d) && d.G == 128);
        check("colour: parses functional notations", ColourModel.TryParse("rgb(10 20 30)", out var e) && e.G == 20 && ColourModel.TryParse("rgba(255, 0, 0, 50%)", out var f) && Math.Abs(f.A - 0.5) < 1e-9 && ColourModel.TryParse("hsl(120 100% 50%)", out var g) && g == new Rgba(0, 255, 0) && ColourModel.TryParse("cmyk(0% 100% 100% 0%)", out var h) && h == new Rgba(255, 0, 0));
        check("colour: refuses nonsense", !ColourModel.TryParse("bad", out _) && !ColourModel.TryParse("", out _) && !ColourModel.TryParse("#12", out _) && !ColourModel.TryParse("rgb(1 2)", out _) && !ColourModel.TryParse("hsl(a b c)", out _) && !ColourModel.TryParse("notacolour", out _) && !ColourModel.TryParse("rgb(NaN 0 0)", out _));
        var rnd = new Random(7); var roundTrip = true;
        for (var i = 0; i < 300; i++)
        {
            var x = new Rgba(rnd.Next(256), rnd.Next(256), rnd.Next(256));
            var (hh, ss, ll) = ColourModel.ToHsl(x); roundTrip &= Near(ColourModel.FromHsl(hh, ss, ll), x);
            var (h2, s2, v2) = ColourModel.ToHsv(x); roundTrip &= Near(ColourModel.FromHsv(h2, s2, v2), x);
            var (c1, m1, y1, k1) = ColourModel.ToCmyk(x); roundTrip &= Near(ColourModel.FromCmyk(c1, m1, y1, k1), x);
            var (l3, a3, b3) = ColourModel.ToOklab(x); roundTrip &= Near(ColourModel.FromOklab(l3, a3, b3), x);
            var (l4, c4, h4) = ColourModel.ToOklch(x); roundTrip &= Near(ColourModel.FromOklch(l4, c4, h4), x);
        }
        check("colour: HSL, HSV, CMYK, OKLab and OKLCH round trip over 300 random colours", roundTrip);
        check("colour: contrast black on white is 21", Math.Abs(ColourModel.Contrast(new Rgba(0, 0, 0), new Rgba(255, 255, 255)) - 21) < 1e-6);
        check("colour: contrast of equal colours is 1", Math.Abs(ColourModel.Contrast(new Rgba(10, 20, 30), new Rgba(10, 20, 30)) - 1) < 1e-9);
        check("colour: known WCAG ratio #767676 on white is 4.54", Math.Abs(ColourModel.Contrast(new Rgba(0x76, 0x76, 0x76), new Rgba(255, 255, 255)) - 4.54) < 0.01);
        var v = ColourModel.Verdict(new Rgba(0x77, 0x77, 0x77), new Rgba(255, 255, 255));
        check("colour: verdict thresholds", !v.AaNormal && v.AaLarge && !v.AaaNormal);
        check("colour: translucent foreground judged over its background", ColourModel.Contrast(new Rgba(0, 0, 0, 0.5), new Rgba(255, 255, 255)) < 21 && ColourModel.Contrast(new Rgba(0, 0, 0, 0.5), new Rgba(255, 255, 255)) > 3);
        var back = new Rgba(255, 255, 255); var fixedColour = ColourModel.AdjustForContrast(new Rgba(200, 200, 255), back);
        check("colour: adjust reaches the target ratio and stays bluish", ColourModel.Contrast(fixedColour, back) >= 4.5 && fixedColour.B > fixedColour.R);
        check("colour: adjust leaves a passing colour alone", ColourModel.AdjustForContrast(new Rgba(0, 0, 0), back) == new Rgba(0, 0, 0));
        check("colour: translate lists the formats", ColourModel.Translate(new Rgba(255, 0, 0)).Any(t => t.Format == "OKLCH") && ColourModel.Translate(new Rgba(255, 0, 0)).First(t => t.Format == "Hex").Text == "#FF0000");
        check("colour: translate output parses back", ColourModel.Translate(new Rgba(62, 75, 208, 0.5)).Where(t => t.Format is "RGB" or "HSL" or "HSV" or "CMYK" or "OKLab" or "OKLCH" or "Hex with alpha").All(t => ColourModel.TryParse(t.Text, out _)));
        check("colour: complementary is 180 degrees away", ColourModel.Palette(new Rgba(255, 0, 0), "complementary")[1].Hex() == "#00FFFF");
        check("colour: every palette kind builds", ColourModel.PaletteKinds.All(k => ColourModel.Palette(new Rgba(62, 75, 208), k).Count >= 2));
        check("colour: hex round trip with alpha", ColourModel.TryParse(new Rgba(1, 2, 3, 0.5).Hex(), out var r) && r.R == 1 && Math.Abs(r.A - 128 / 255.0) < 1e-9);
        return Task.CompletedTask;
    }
}
