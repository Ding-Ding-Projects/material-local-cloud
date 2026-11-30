using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class ConverterChecks
{
    private static string Run(string id, string text, string enc = "utf-8") => Encoding.UTF8.GetString(ConverterRegistry.Convert(id, Encoding.UTF8.GetBytes(text), new ConvertOptions(enc)).Bytes ?? []);

    public static async Task Run(Action<string, bool> check)
    {
        check("converter: every adapter has an id, extension and description", ConverterRegistry.Adapters.All(a => a.Id.Length > 0 && (ConverterRegistry.Extension(a.Id) != "bin" || a.Id == "gunzip") && a.Description.Length > 0) && ConverterRegistry.Adapters.Select(a => a.Id).Distinct().Count() == ConverterRegistry.Adapters.Count);
        check("converter: unavailable list gives a reason for each", ConverterRegistry.Unavailable.Count > 0 && ConverterRegistry.Unavailable.All(u => u.Reason.Length > 10));
        var utf16 = ConverterRegistry.Convert("text-encoding", Encoding.UTF8.GetBytes("héllo 中"), new ConvertOptions("utf-16"));
        check("converter: text re-encoding round trips", utf16.Ok && Encoding.Unicode.GetString(utf16.Bytes!) == "héllo 中" && ConverterRegistry.DecodeText(Encoding.Unicode.GetPreamble().Concat(utf16.Bytes!).ToArray()) == "héllo 中");
        check("converter: BOM detected before the fallback", ConverterRegistry.DecodeText([0xEF, 0xBB, 0xBF, 0x41]) == "A");
        var json = Run("csv-json", "id,name\r\n1,\"A, B\"\r\n2,C");
        var arr = JsonNode.Parse(json)!.AsArray();
        check("converter: csv to json", arr.Count == 2 && arr[0]!["name"]!.GetValue<string>() == "A, B");
        check("converter: json to csv and back", Run("json-csv", json).Replace("\r\n", "\n") == "id,name\n1,\"A, B\"\n2,C\n");
        check("converter: json to csv refuses non-objects", !ConverterRegistry.Convert("json-csv", Encoding.UTF8.GetBytes("[1,2]"), new ConvertOptions()).Ok);
        var xml = Run("json-xml", "{\"a\":{\"b\":[1,2],\"c\":\"x<y\"}}");
        check("converter: json to xml is well formed", System.Xml.Linq.XDocument.Parse(xml).Descendants("c").Single().Value == "x<y" && xml.StartsWith("<?xml"));
        check("converter: xml to json groups repeats and attributes", JsonNode.Parse(Run("xml-json", "<r a=\"1\"><i>x</i><i>y</i></r>"))!["r"] is JsonObject o && o["@a"]!.GetValue<string>() == "1" && o["i"]!.AsArray().Count == 2);
        check("converter: xml with a DTD is refused", !ConverterRegistry.Convert("xml-json", Encoding.UTF8.GetBytes("<!DOCTYPE r [<!ENTITY x \"y\">]><r>&x;</r>"), new ConvertOptions()).Ok);
        var yaml = Run("json-yaml", "{\"a\":1,\"b\":[\"x\",{\"c\":null}],\"d\":{}}");
        check("converter: json to yaml", yaml.Contains("\"a\": 1") && yaml.Contains("- \"x\"") && yaml.Contains("\"d\": {}"));
        check("converter: csv to tsv and back", Run("csv-tsv", "a,b\r\n1,2").Contains("a\tb") && Run("tsv-csv", "a\tb\r\n1\t2") == "a,b\r\n1,2\r\n");
        check("converter: json formatting and minifying", Run("json-min", "{ \"a\" : [ 1 , 2 ] }") == "{\"a\":[1,2]}" && Run("json-pretty", "{\"a\":1}").Contains("\n"));
        check("converter: invalid json reported, not thrown", ConverterRegistry.Convert("json-min", Encoding.UTF8.GetBytes("{bad"), new ConvertOptions()) is { Ok: false, Error.Length: > 0 });
        // archives
        using var zipMs = new MemoryStream();
        using (var z = new ZipArchive(zipMs, ZipArchiveMode.Create, true)) { using var w = new StreamWriter(z.CreateEntry("dir/a.txt").Open()); w.Write("hello"); }
        var tar = ConverterRegistry.Convert("zip-tar", zipMs.ToArray(), new ConvertOptions());
        var back = ConverterRegistry.Convert("tar-zip", tar.Bytes!, new ConvertOptions());
        using var z2 = new ZipArchive(new MemoryStream(back.Bytes!));
        check("converter: zip to tar to zip keeps names and content", tar.Ok && back.Ok && new StreamReader(z2.GetEntry("dir/a.txt")!.Open()).ReadToEnd() == "hello");
        using var evil = new MemoryStream();
        using (var z = new ZipArchive(evil, ZipArchiveMode.Create, true)) { using var w = new StreamWriter(z.CreateEntry("../escape.txt").Open()); w.Write("x"); }
        check("converter: entry names that escape are refused", !ConverterRegistry.Convert("zip-tar", evil.ToArray(), new ConvertOptions()).Ok);
        var gz = ConverterRegistry.Convert("gzip", Encoding.UTF8.GetBytes("payload payload payload"), new ConvertOptions());
        check("converter: gzip round trip", gz.Ok && Encoding.UTF8.GetString(ConverterRegistry.Convert("gunzip", gz.Bytes!, new ConvertOptions()).Bytes!) == "payload payload payload");
        check("converter: gunzip of garbage reported", !ConverterRegistry.Convert("gunzip", [1, 2, 3, 4], new ConvertOptions()).Ok);
        check("converter: oversized input refused before work", !ConverterRegistry.Convert("gzip", new byte[ConverterRegistry.MaxBytes + 1], new ConvertOptions()).Ok);
        check("converter: unknown conversion reported", !ConverterRegistry.Convert("nope", [], new ConvertOptions()).Ok);
        // images
        var png = Png(); var jpg = ConverterRegistry.Convert("image-jpg", png, new ConvertOptions(Quality: 80));
        var bmp = ConverterRegistry.Convert("image-bmp", jpg.Bytes ?? [], new ConvertOptions()); var gif = ConverterRegistry.Convert("image-gif", png, new ConvertOptions());
        check("converter: image to JPEG, BMP and GIF with the right signatures", jpg.Ok && jpg.Bytes![0] == 0xFF && jpg.Bytes[1] == 0xD8 && bmp.Ok && bmp.Bytes![0] == (byte)'B' && gif.Ok && Encoding.ASCII.GetString(gif.Bytes!, 0, 3) == "GIF");
        check("converter: non-image data reported", !ConverterRegistry.Convert("image-png", [1, 2, 3], new ConvertOptions()).Ok);
        // queue
        var dir = Path.Combine(Path.GetTempPath(), "mlc-cv-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var a = Path.Combine(dir, "a.csv"); var b = Path.Combine(dir, "b.csv"); File.WriteAllText(a, "x\n1"); File.WriteAllText(b, "y\n2");
        var outDir = Path.Combine(dir, "out"); var progress = new List<int>();
        var q = await ConverterRegistry.RunQueueAsync("csv-json", [a, b, Path.Combine(dir, "missing.csv")], outDir, new ConvertOptions(), new Progress<(int Done, int Total)>(p => progress.Add(p.Done)), default);
        await Task.Delay(50);
        check("converter: queue converts each file on its own and reports failures", q.Count == 3 && q[0].Result.Ok && q[1].Result.Ok && !q[2].Result.Ok && File.Exists(q[0].Output));
        var q2 = await ConverterRegistry.RunQueueAsync("csv-json", [a], outDir, new ConvertOptions(), null, default);
        check("converter: output never overwrites an existing file", q2[0].Output != q[0].Output && File.Exists(q[0].Output));
        using var cts = new CancellationTokenSource(); cts.Cancel(); var cancelled = false;
        try { await ConverterRegistry.RunQueueAsync("csv-json", [a], outDir, new ConvertOptions(), null, cts.Token); } catch (OperationCanceledException) { cancelled = true; }
        check("converter: queue honours cancellation", cancelled);
        try { Directory.Delete(dir, true); } catch { }
    }

    private static byte[] Png()
    {
        var pixels = new byte[4 * 4 * 4]; for (var i = 0; i < pixels.Length; i += 4) { pixels[i] = 10; pixels[i + 1] = 200; pixels[i + 2] = 30; pixels[i + 3] = 128; }
        var src = System.Windows.Media.Imaging.BitmapSource.Create(4, 4, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, 16);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(src));
        using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray();
    }
}
