using System.Windows.Media;
using System.Windows.Media.Imaging;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class LogoChecks
{
    public static Task Run(Action<string, bool> check)
    {
        Exception? failure = null;
        var t = new Thread(() => { try { Body(check); } catch (Exception e) { failure = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (failure is not null) check("logo: threw " + failure.GetType().Name + ": " + failure.Message, false);
        return Task.CompletedTask;
    }

    private static byte[] Png(int w, int h, Color c)
    {
        var px = new byte[w * h * 4]; for (var i = 0; i < px.Length; i += 4) { px[i] = c.B; px[i + 1] = c.G; px[i + 2] = c.R; px[i + 3] = c.A; }
        return LogoStudio.ToPng(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4));
    }

    private static void Body(Action<string, bool> check)
    {
        var red = Png(64, 32, Color.FromRgb(255, 0, 0));
        check("logo: a real PNG validates with its true size", LogoStudio.Validate(red, "png") is { Ok: true, Width: 64, Height: 32, Format: "png" });
        check("logo: the claimed extension must match the bytes", LogoStudio.Validate(red, "jpg") is { Ok: false, Reason: "mismatch" });
        check("logo: empty, unsupported and truncated input is refused", LogoStudio.Validate([]).Reason == "empty" && LogoStudio.Validate("not a picture at all"u8.ToArray()).Reason == "unsupported" && !LogoStudio.Validate(red[..30]).Ok);
        check("logo: oversized input is refused before decoding", LogoStudio.Validate(new byte[(int)LogoStudio.MaxBytes + 1]).Reason == "too-large");
        var bomb = red.ToArray(); bomb[16] = 0x00; bomb[17] = 0x01; bomb[18] = 0x00; bomb[19] = 0x00; bomb[20] = 0x00; bomb[21] = 0x01; bomb[22] = 0x00; bomb[23] = 0x00; // header claims 65536 x 65536
        check("logo: a header claiming a decompression bomb is refused from the header alone", LogoStudio.Validate(bomb) is { Ok: false, Reason: "too-many-pixels" });
        check("logo: a header that disagrees with the picture is refused", !LogoStudio.Validate(Resized(red, 100, 100)).Ok);
        // animated gif
        var enc = new GifBitmapEncoder(); var f = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgr32, null, new byte[64], 16); enc.Frames.Add(BitmapFrame.Create(f)); enc.Frames.Add(BitmapFrame.Create(f));
        using var gifMs = new MemoryStream(); enc.Save(gifMs);
        var single = new GifBitmapEncoder(); single.Frames.Add(BitmapFrame.Create(f)); using var oneMs = new MemoryStream(); single.Save(oneMs);
        check("logo: an animated GIF is refused and a single frame accepted", LogoStudio.Validate(gifMs.ToArray(), "gif").Reason is "animated" or "corrupt" && LogoStudio.Validate(oneMs.ToArray(), "gif").Ok);
        // presets
        check("logo: every preset renders with visible content", LogoStudio.Presets.All(p => { var b = LogoStudio.Preset(p, 64, Color.FromRgb(62, 75, 208)); var px = new byte[64 * 64 * 4]; b.CopyPixels(px, 256, 0); return b.PixelWidth == 64 && px.Where((_, i) => i % 4 == 3).Count(a => a > 0) > 500; }));
        // framing
        var src = BitmapSource.Create(200, 100, 96, 96, PixelFormats.Bgra32, null, Fill(200, 100, 255, 0, 0, 255), 800);
        var contain = LogoStudio.Frame(src, new LogoOptions(LogoFit.Contain, 1, 0.5, 0.5, 0, "#00000000"), 100); var cover = LogoStudio.Frame(src, new LogoOptions(LogoFit.Cover, 1, 0.5, 0.5, 0, "#00000000"), 100);
        check("logo: contain letterboxes and cover fills the square", Alpha(contain, 50, 5) == 0 && Alpha(contain, 50, 50) == 255 && Alpha(cover, 50, 5) == 255 && Alpha(cover, 5, 50) == 255);
        var margin = LogoStudio.Frame(src, new LogoOptions(LogoFit.Cover, 1, 0.5, 0.5, 0.2, "#0000FF"), 100);
        check("logo: the safe margin keeps the picture off the edge and shows the background", Colour(margin, 2, 2) == (0, 0, 255) && Colour(margin, 50, 50).R == 255);
        // focal point: left half red, right half green, zoomed in
        var px2 = new byte[200 * 100 * 4]; for (var y = 0; y < 100; y++) for (var x = 0; x < 200; x++) { var i = (y * 200 + x) * 4; px2[i + 3] = 255; if (x < 100) px2[i + 2] = 255; else px2[i + 1] = 255; }
        var two = BitmapSource.Create(200, 100, 96, 96, PixelFormats.Bgra32, null, px2, 800);
        var left = LogoStudio.Frame(two, new LogoOptions(LogoFit.Cover, 3, 0, 0.5, 0, "#00000000"), 100); var rightSide = LogoStudio.Frame(two, new LogoOptions(LogoFit.Cover, 3, 1, 0.5, 0, "#00000000"), 100);
        check("logo: the focal point chooses which part of a zoomed picture is kept", Colour(left, 50, 50).R > 200 && Colour(rightSide, 50, 50).G > 200);
        check("logo: invalid options are refused", LogoStudio.ValidateOptions(new LogoOptions(Zoom: 9)) == "zoom" && LogoStudio.ValidateOptions(new LogoOptions(FocalX: 2)) == "focal" && LogoStudio.ValidateOptions(new LogoOptions(SafeArea: 0.9)) == "safe-area" && LogoStudio.ValidateOptions(new LogoOptions(Background: "nope")) == "background" && LogoStudio.ValidateOptions(new LogoOptions()) is null);
        check("logo: the report names every loss", LogoStudio.Report(src, new LogoOptions(LogoFit.Cover, 2, Background: "#FFFFFFFF")).Losses.OrderBy(x => x).SequenceEqual(new[] { "cropped", "opaque-background", "small-source", "zoomed" }));
        // icon
        var ico = LogoStudio.BuildIco(src, new LogoOptions());
        var count = BitConverter.ToUInt16(ico, 4);
        check("logo: the icon file has the header, every size and valid PNG images", ico[2] == 1 && count == LogoStudio.IconSizes.Length && Enumerable.Range(0, count).All(i => { var e = 6 + i * 16; var len = BitConverter.ToInt32(ico, e + 8); var off = BitConverter.ToInt32(ico, e + 12); return off + len <= ico.Length && ico[off] == 0x89 && ico[off + 1] == 0x50; }) && ico[6 + 6 * 16] == 0);
        // activate and rollback
        var dir = Path.Combine(Path.GetTempPath(), "mlc-lg-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        LogoStudio.Activate(dir, src, new LogoOptions());
        check("logo: activation writes every size and the icon and leaves no staging folder", LogoStudio.Sizes.All(s => File.Exists(Path.Combine(dir, "logo-" + s + ".png"))) && File.Exists(Path.Combine(dir, "logo.ico")) && Directory.GetDirectories(dir).Length == 0);
        var before = File.ReadAllBytes(Path.Combine(dir, "logo-64.png"));
        var threw = false; try { LogoStudio.Activate(dir, src, new LogoOptions(Zoom: 99)); } catch (ArgumentException) { threw = true; }
        check("logo: a failed activation keeps the previous logo untouched", threw && File.ReadAllBytes(Path.Combine(dir, "logo-64.png")).SequenceEqual(before) && Directory.GetDirectories(dir).Length == 0);
        LogoStudio.Reset(dir); check("logo: reset removes the custom logo", Directory.GetFiles(dir).Length == 0);
        try { Directory.Delete(dir, true); } catch { }
    }

    private static byte[] Fill(int w, int h, byte r, byte g, byte b, byte a) { var p = new byte[w * h * 4]; for (var i = 0; i < p.Length; i += 4) { p[i] = b; p[i + 1] = g; p[i + 2] = r; p[i + 3] = a; } return p; }
    private static byte[] Resized(byte[] png, int w, int h) { var c = png.ToArray(); c[16] = 0; c[17] = 0; c[18] = 0; c[19] = (byte)w; c[20] = 0; c[21] = 0; c[22] = 0; c[23] = (byte)h; return c; }
    private static byte Alpha(BitmapSource b, int x, int y) { var px = new byte[4]; b.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), px, 4, 0); return px[3]; }
    private static (byte R, byte G, byte B) Colour(BitmapSource b, int x, int y) { var px = new byte[4]; b.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), px, 4, 0); return (px[2], px[1], px[0]); }
}
