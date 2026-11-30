using System.Windows;
using System.Windows.Media;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class AccessibilityChecks
{
    public static void Run(Checker c)
    {
        var gray = ColorFilter.Apply(Color.FromRgb(200, 40, 40), "grayscale");
        c.Check("filter: grayscale makes equal channels", gray.R == gray.G && gray.G == gray.B && gray.R > 40 && gray.R < 200);
        c.Check("filter: none leaves a colour alone", ColorFilter.Apply(Color.FromRgb(1, 2, 3), "none") == Color.FromRgb(1, 2, 3));
        c.Check("filter: invert twice is the original", ColorFilter.Apply(ColorFilter.Apply(Color.FromRgb(10, 120, 250), "invert"), "invert") == Color.FromRgb(10, 120, 250));
        c.Check("filter: red-blind simulation changes a red", ColorFilter.Apply(Color.FromRgb(220, 30, 30), "protanopia") != Color.FromRgb(220, 30, 30));
        c.Check("filter: every simulation keeps white white-ish and alpha", new[] { "protanopia", "deuteranopia", "tritanopia" }.All(f => { var w = ColorFilter.Apply(Color.FromArgb(77, 255, 255, 255), f); return w.A == 77 && w.R > 240 && w.G > 240 && w.B > 240; }));

        var r = new ResourceDictionary();
        void Put(string k, Color col) { r[k] = new SolidColorBrush(col); r[k + "Color"] = col; }
        Put("Tx", Color.FromRgb(20, 23, 31)); Put("Bad", Color.FromRgb(176, 27, 27));
        ColorFilter.Forget();
        var changed = ColorFilter.ApplyToResources(r, "grayscale");
        var bad = (Color)r["BadColor"];
        c.Check("filter: theme tokens are recoloured, brush and colour together", changed == 2 && bad.R == bad.G && ((SolidColorBrush)r["Bad"]).Color == bad);
        ColorFilter.ApplyToResources(r, "grayscale");
        c.Check("filter: applying again does not filter twice", (Color)r["BadColor"] == bad);
        ColorFilter.ApplyToResources(r, "none");
        c.Check("filter: none brings the original colours back", (Color)r["BadColor"] == Color.FromRgb(176, 27, 27));
        ColorFilter.ApplyToResources(r, "invert");
        Put("Bad", Color.FromRgb(255, 0, 0)); // the theme rewrote the token
        ColorFilter.ApplyToResources(r, "invert");
        c.Check("filter: a colour the theme rewrote is treated as a new original", (Color)r["BadColor"] == Color.FromRgb(0, 255, 255));

        var s = new Settings(Path.Combine(c.Scratch, "acc"));
        c.Check("accessibility: defaults are plain", AccessibilitySettings.FontSize(s) == 13 && AccessibilitySettings.Zoom(s) == 1 && AccessibilitySettings.LineHeight(s) == 1.0 && AccessibilitySettings.Filter(s) == "none" && !AccessibilitySettings.FocusRing(s));
        s.Set("acc.fontSize", 99); c.Check("accessibility: text size is clamped", AccessibilitySettings.FontSize(s) == 22 && Math.Abs(AccessibilitySettings.Zoom(s) - 22.0 / 13) < 1e-9);
        s.Set("acc.dyslexia", true); c.Check("accessibility: the friendly font never allows less than 1.5 line spacing", AccessibilitySettings.LineHeight(s) == 1.5);
        s.Set("acc.lineHeight", 2.0); c.Check("accessibility: a wider choice is kept", AccessibilitySettings.LineHeight(s) == 2.0);
        s.Set("acc.filter", "nonsense"); c.Check("accessibility: an unknown filter means none", AccessibilitySettings.Filter(s) == "none");
        s.Set("acc.focusWidth", 99); c.Check("accessibility: focus ring thickness is clamped", AccessibilitySettings.FocusWidth(s) == 6);
        c.Check("accessibility: the reset covers every key the menu writes", new[] { "acc.fontSize", "acc.lineHeight", "acc.dyslexia", "acc.filter", "acc.focus", "contrast" }.All(AccessibilitySettings.Keys.Contains));
    }
}
