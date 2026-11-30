using System.Windows;
using System.Windows.Media;

namespace LocalCloud.Desktop.Features;

/// <summary>Colour filters over the app's theme colours. Matrices are the standard colour-vision simulations; applied to sRGB values as an approximation.</summary>
public static class ColorFilter
{
    public static readonly string[] Names = ["none", "grayscale", "protanopia", "deuteranopia", "tritanopia", "invert"];

    private static readonly Dictionary<string, double[]> Matrices = new()
    {
        ["grayscale"] = [0.299, 0.587, 0.114, 0.299, 0.587, 0.114, 0.299, 0.587, 0.114],
        ["protanopia"] = [0.152286, 1.052583, -0.204868, 0.114503, 0.786281, 0.099216, -0.003882, -0.048116, 1.051998],
        ["deuteranopia"] = [0.367322, 0.860646, -0.227968, 0.280085, 0.672501, 0.047413, -0.011820, 0.042940, 0.968881],
        ["tritanopia"] = [1.255528, -0.076749, -0.178779, -0.078411, 0.930809, 0.147602, 0.004733, 0.691367, 0.303900],
    };

    public static Color Apply(Color c, string filter)
    {
        if (filter == "invert") return Color.FromArgb(c.A, (byte)(255 - c.R), (byte)(255 - c.G), (byte)(255 - c.B));
        if (!Matrices.TryGetValue(filter, out var m)) return c;
        byte B(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
        return Color.FromArgb(c.A, B(m[0] * c.R + m[1] * c.G + m[2] * c.B), B(m[3] * c.R + m[4] * c.G + m[5] * c.B), B(m[6] * c.R + m[7] * c.G + m[8] * c.B));
    }

    private static readonly Dictionary<string, (Color Original, Color Filtered)> Seen = new();

    /// <summary>Re-colours every theme token in the resources. Safe to call again after the theme rewrote them: a colour this filter did not produce is a new original.</summary>
    public static int ApplyToResources(ResourceDictionary resources, string filter)
    {
        var count = 0;
        foreach (var key in resources.Keys.OfType<string>().Where(k => k.EndsWith("Color", StringComparison.Ordinal)).ToList())
        {
            if (resources[key] is not Color current) continue;
            var original = Seen.TryGetValue(key, out var s) && s.Filtered == current ? s.Original : current;
            var filtered = filter == "none" ? original : Apply(original, filter);
            Seen[key] = (original, filtered);
            if (filtered == current) continue;
            var brushKey = key[..^5];
            var brush = new SolidColorBrush(filtered); brush.Freeze();
            resources[key] = filtered; resources[brushKey] = brush; count++;
        }
        return count;
    }

    public static void Forget() => Seen.Clear();
}
