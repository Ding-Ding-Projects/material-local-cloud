using System.Text;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class Base64Checks
{
    public static async Task Run(Action<string, bool> check)
    {
        var bytes = Encoding.UTF8.GetBytes("hello?>~");
        check("base64: standard round trip", Base64Tools.Decode(Base64Tools.Encode(bytes, Base64Variant.Standard), Base64Variant.Standard, true).Bytes.SequenceEqual(bytes));
        var url = Base64Tools.Encode(bytes, Base64Variant.UrlSafe, false);
        check("base64: url-safe has no + / =", !url.Contains('+') && !url.Contains('/') && !url.Contains('='));
        check("base64: url-safe round trip without padding", Base64Tools.Decode(url, Base64Variant.UrlSafe, true, false).Bytes.SequenceEqual(bytes));
        check("base64: strict refuses bad character", !Base64Tools.Decode("abc$", Base64Variant.Standard, true).Success);
        check("base64: lenient ignores whitespace", Base64Tools.Decode("aGVs bG8=", Base64Variant.Standard, false).Success);
        check("base64: known vector", Base64Tools.Encode("Man"u8, Base64Variant.Standard) == "TWFu" && Base64Tools.Encode("Ma"u8, Base64Variant.Standard) == "TWE=");
        var mime = Base64Tools.Encode(new byte[200], Base64Variant.Mime);
        check("base64: mime lines at most 76", mime.Split("\r\n").All(l => l.Length <= 76));
        var du = Base64Tools.BuildDataUrl("text/plain", "hi"u8);
        check("base64: data url round trip", Base64Tools.TryParseDataUrl(du, out var d, out _) && d!.MimeType == "text/plain" && d.Bytes.SequenceEqual("hi"u8.ToArray()));
        check("base64: sha256 known", Base64Tools.Sha256Hex("abc"u8) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        var file = Path.GetTempFileName(); await File.WriteAllBytesAsync(file, new byte[5000].Select((_, i) => (byte)i).ToArray());
        await using var input = File.OpenRead(file); var sw = new StringWriter();
        var hash = await Base64Tools.EncodeStreamAsync(input, sw, Base64Variant.Standard, true);
        var back = Base64Tools.Decode(sw.ToString(), Base64Variant.Standard, false).Bytes;
        check("base64: streamed file round trip with hash", back.Length == 5000 && Base64Tools.Sha256Hex(back) == hash);
        input.Close(); File.Delete(file);
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var cancelled = false; try { Base64Tools.Decode(new string('A', 4_000_000), Base64Variant.Standard, true, true, null, cts.Token); } catch (OperationCanceledException) { cancelled = true; }
        check("base64: decoding honours cancellation", cancelled);
    }
}
