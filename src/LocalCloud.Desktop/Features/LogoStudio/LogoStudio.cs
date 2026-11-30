using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LocalCloud.Desktop.Features;

public enum LogoFit { Contain, Cover }

public sealed record LogoOptions(LogoFit Fit = LogoFit.Contain, double Zoom = 1, double FocalX = 0.5, double FocalY = 0.5, double SafeArea = 0.08, string Background = "#00000000");

public sealed record LogoValidation(bool Ok, string? Reason, int Width, int Height, string Format);

/// <summary>What a conversion did to the picture, so the person is told before the logo is activated.</summary>
public sealed record LogoReport(IReadOnlyList<string> Losses);

/// <summary>Logo presets, safe reading of a custom picture, framing, and the display variants (PNG sizes and a multi-size icon).</summary>
public static class LogoStudio
{
    public const long MaxBytes = 5 * 1024 * 1024;
    public const int MaxSide = 8192;
    public const long MaxPixels = 24_000_000;
    public static readonly int[] Sizes = [16, 24, 32, 48, 64, 128, 256, 512];
    public static readonly int[] IconSizes = [16, 24, 32, 48, 64, 128, 256];
    public static readonly IReadOnlyList<string> Presets = ["cloud", "stack", "key", "hex"];

    /// <summary>Checks the real bytes, never the file name: signature, header dimensions, pixel budget, and that the picture is not animated.</summary>
    public static LogoValidation Validate(byte[] data, string? claimedExtension = null)
    {
        if (data.Length == 0) return new(false, "empty", 0, 0, "");
        if (data.Length > MaxBytes) return new(false, "too-large", 0, 0, "");
        var (format, w, h) = Sniff(data);
        if (format == "") return new(false, "unsupported", 0, 0, "");
        if (claimedExtension is { Length: > 0 } && !ExtensionMatches(format, claimedExtension)) return new(false, "mismatch", w, h, format);
        if (w <= 0 || h <= 0) return new(false, "corrupt", w, h, format);
        if (w > MaxSide || h > MaxSide || (long)w * h > MaxPixels) return new(false, "too-many-pixels", w, h, format);
        if (format == "png" && (data.Length < 33 || Crc32(data, 12, 17) != (uint)BigEndian32(data, 29))) return new(false, "corrupt", w, h, format);
        try
        {
            var decoder = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count > 1) return new(false, "animated", w, h, format);
            if (decoder.Frames[0].PixelWidth != w || decoder.Frames[0].PixelHeight != h) return new(false, "mismatch-size", w, h, format);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or IOException or FileFormatException or ArgumentException or System.Runtime.InteropServices.COMException) { return new(false, "corrupt", w, h, format); }
        return new(true, null, w, h, format);
    }

    private static bool ExtensionMatches(string format, string ext) { ext = ext.TrimStart('.').ToLowerInvariant(); return format switch { "png" => ext == "png", "jpeg" => ext is "jpg" or "jpeg", "bmp" => ext == "bmp", "gif" => ext == "gif", _ => false }; }

    /// <summary>Format and dimensions from the header alone, so a decompression bomb is refused before any pixel is decoded.</summary>
    public static (string Format, int Width, int Height) Sniff(byte[] d)
    {
        if (d.Length >= 24 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return ("png", BigEndian32(d, 16), BigEndian32(d, 20));
        if (d.Length >= 26 && d[0] == 'B' && d[1] == 'M') return ("bmp", BitConverter.ToInt32(d, 18), Math.Abs(BitConverter.ToInt32(d, 22)));
        if (d.Length >= 10 && d[0] == 'G' && d[1] == 'I' && d[2] == 'F') return ("gif", BitConverter.ToUInt16(d, 6), BitConverter.ToUInt16(d, 8));
        if (d.Length >= 4 && d[0] == 0xFF && d[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < d.Length)
            {
                if (d[i] != 0xFF) { i++; continue; }
                var marker = d[i + 1]; if (marker is 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) { i += 2; continue; }
                var len = (d[i + 2] << 8) | d[i + 3]; if (len < 2) break;
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) return ("jpeg", (d[i + 7] << 8) | d[i + 8], (d[i + 5] << 8) | d[i + 6]);
                i += 2 + len;
            }
            return ("jpeg", 0, 0);
        }
        return ("", 0, 0);
    }

    private static uint Crc32(byte[] d, int offset, int length)
    {
        var crc = 0xFFFFFFFFu;
        for (var i = offset; i < offset + length; i++) { crc ^= d[i]; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1; }
        return ~crc;
    }

    private static int BigEndian32(byte[] d, int o) => (d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3];

    public static BitmapSource Decode(byte[] data)
    {
        var v = Validate(data); if (!v.Ok) throw new InvalidDataException("The picture is not usable: " + v.Reason);
        var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile; bmp.StreamSource = new MemoryStream(data); bmp.EndInit(); bmp.Freeze(); return bmp;
    }

    /// <summary>Draws one of the built-in presets as a picture of the given size, in the accent colour.</summary>
    public static BitmapSource Preset(string id, int size, Color accent)
    {
        var brush = new SolidColorBrush(accent); brush.Freeze(); var white = Brushes.White; var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var s = size / 64.0; dc.PushTransform(new ScaleTransform(s, s));
            dc.DrawRoundedRectangle(brush, null, new Rect(2, 2, 60, 60), 14, 14);
            switch (id)
            {
                case "cloud": dc.DrawGeometry(white, null, Geometry.Parse("M20,42 a9,9 0 0 1 2,-17.8 a12,12 0 0 1 23,2.3 a8,8 0 0 1 -1,15.5 Z")); break;
                case "stack": for (var i = 0; i < 3; i++) dc.DrawRoundedRectangle(white, null, new Rect(16, 16 + i * 11, 32, 8), 3, 3); break;
                case "key": dc.DrawEllipse(white, null, new Point(24, 32), 9, 9); dc.DrawRectangle(white, null, new Rect(30, 30, 20, 4)); dc.DrawRectangle(white, null, new Rect(42, 34, 4, 6)); dc.DrawEllipse(brush, null, new Point(24, 32), 3.5, 3.5); break;
                case "hex": dc.DrawGeometry(white, null, Geometry.Parse("M32,12 L50,22 L50,42 L32,52 L14,42 L14,22 Z")); dc.DrawEllipse(brush, null, new Point(32, 32), 7, 7); break;
                default: throw new ArgumentException("Unknown preset: " + id, nameof(id));
            }
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32); bmp.Render(visual); bmp.Freeze(); return bmp;
    }

    public static string? ValidateOptions(LogoOptions o)
    {
        if (double.IsNaN(o.Zoom) || o.Zoom is < 1 or > 4) return "zoom";
        if (double.IsNaN(o.FocalX) || o.FocalX is < 0 or > 1 || double.IsNaN(o.FocalY) || o.FocalY is < 0 or > 1) return "focal";
        if (double.IsNaN(o.SafeArea) || o.SafeArea is < 0 or > 0.3) return "safe-area";
        if (!ColourModel.TryParse(o.Background, out _)) return "background";
        return null;
    }

    /// <summary>Frames the picture into a square of the given size with fit, zoom, focal point, safe margin and background.</summary>
    public static BitmapSource Frame(BitmapSource source, LogoOptions o, int size)
    {
        if (ValidateOptions(o) is { } bad) throw new ArgumentException("Invalid logo option: " + bad);
        ColourModel.TryParse(o.Background, out var bg); var back = new SolidColorBrush(Color.FromArgb((byte)Math.Round(bg.A * 255), (byte)bg.R, (byte)bg.G, (byte)bg.B));
        var inner = size * (1 - 2 * o.SafeArea); var offset = size * o.SafeArea;
        var scale = o.Fit == LogoFit.Cover ? Math.Max(inner / source.PixelWidth, inner / source.PixelHeight) : Math.Min(inner / source.PixelWidth, inner / source.PixelHeight);
        scale *= o.Zoom; var w = source.PixelWidth * scale; var h = source.PixelHeight * scale;
        // The focal point is the part of the picture kept at the centre when it is larger than the frame.
        var x = offset + (inner - w) * (w > inner ? o.FocalX : 0.5); var y = offset + (inner - h) * (h > inner ? o.FocalY : 0.5);
        var visual = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(back, null, new Rect(0, 0, size, size));
            if (o.Fit == LogoFit.Cover || o.Zoom > 1) dc.PushClip(new RectangleGeometry(new Rect(offset, offset, inner, inner)));
            dc.DrawImage(source, new Rect(x, y, w, h));
            if (o.Fit == LogoFit.Cover || o.Zoom > 1) dc.Pop();
        }
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32); bmp.Render(visual); bmp.Freeze(); return bmp;
    }

    public static byte[] ToPng(BitmapSource b) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray(); }

    /// <summary>Everything the person will be told is lost or changed by this conversion.</summary>
    public static LogoReport Report(BitmapSource source, LogoOptions o)
    {
        var losses = new List<string>();
        if (Math.Min(source.PixelWidth, source.PixelHeight) < 256) losses.Add("small-source");
        if (Math.Abs(source.PixelWidth - source.PixelHeight) > 1 && o.Fit == LogoFit.Cover) losses.Add("cropped");
        if (o.Zoom > 1) losses.Add("zoomed");
        if (ColourModel.TryParse(o.Background, out var bg) && bg.A >= 1) losses.Add("opaque-background");
        return new(losses);
    }

    /// <summary>A multi-size icon file of PNG images, valid for Windows. Sizes of 256 are stored as 0 in the directory, as the format requires.</summary>
    public static byte[] BuildIco(BitmapSource source, LogoOptions o)
    {
        var images = IconSizes.Select(s => (Size: s, Png: ToPng(Frame(source, o, s)))).ToList();
        using var ms = new MemoryStream(); using var w = new BinaryWriter(ms);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)images.Count);
        var offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images) { w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)(size >= 256 ? 0 : size)); w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32); w.Write(png.Length); w.Write(offset); offset += png.Length; }
        foreach (var (_, png) in images) w.Write(png);
        return ms.ToArray();
    }

    /// <summary>Writes the active logo (framed PNG at every size plus the icon) into a folder. The new files replace the old ones only after all of them were written.</summary>
    public static void Activate(string folder, BitmapSource source, LogoOptions o)
    {
        var staging = Path.Combine(folder, ".staging-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(staging);
        try
        {
            foreach (var s in Sizes) File.WriteAllBytes(Path.Combine(staging, "logo-" + s + ".png"), ToPng(Frame(source, o, s)));
            File.WriteAllBytes(Path.Combine(staging, "logo.ico"), BuildIco(source, o));
            foreach (var f in Directory.GetFiles(staging)) File.Move(f, Path.Combine(folder, Path.GetFileName(f)), true);
        }
        finally { try { Directory.Delete(staging, true); } catch (IOException) { } }
    }

    public static void Reset(string folder) { foreach (var f in Directory.Exists(folder) ? Directory.GetFiles(folder, "logo*") : []) { try { File.Delete(f); } catch (IOException) { } } }
}
