using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalCloud.Desktop.Features;

/// <summary>One conversion the app can really do in-process.</summary>
public sealed record ConverterAdapter(string Id, string From, string To, string Description, Func<byte[], ConvertOptions, byte[]> Run);

/// <summary>A conversion that is listed but cannot run here, with the reason.</summary>
public sealed record UnavailableAdapter(string From, string To, string Reason);

public sealed record ConvertOptions(string Encoding = "utf-8", int Quality = 90, string Name = "file");

public sealed record ConvertResult(bool Ok, byte[]? Bytes, string? Error, string Extension);

/// <summary>
/// The honest adapter registry: only conversions implemented with bundled code are enabled. Everything else is listed as
/// unavailable with the reason; nothing is downloaded and no external converter is run.
/// </summary>
public static class ConverterRegistry
{
    public const int MaxBytes = 64 * 1024 * 1024;
    public static readonly IReadOnlyList<string> Encodings = ["utf-8", "utf-16", "utf-16BE", "utf-32", "iso-8859-1", "ascii"];

    static ConverterRegistry() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static Encoding GetEncoding(string name) => name.ToLowerInvariant() switch
    {
        "utf-8" => new UTF8Encoding(false), "utf-16" => new UnicodeEncoding(false, false), "utf-16be" => new UnicodeEncoding(true, false), "utf-32" => new UTF32Encoding(false, false), "iso-8859-1" => Encoding.Latin1, "ascii" => Encoding.ASCII,
        _ => throw new ArgumentException("Unknown encoding: " + name, nameof(name)),
    };

    /// <summary>Decodes text honouring a byte order mark first, then the given fallback encoding.</summary>
    public static string DecodeText(byte[] data, string fallback = "utf-8")
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) return Encoding.UTF8.GetString(data, 3, data.Length - 3);
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xFE && data[2] == 0 && data[3] == 0) return Encoding.UTF32.GetString(data, 4, data.Length - 4);
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE) return Encoding.Unicode.GetString(data, 2, data.Length - 2);
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(data, 2, data.Length - 2);
        return GetEncoding(fallback).GetString(data);
    }

    public static readonly IReadOnlyList<ConverterAdapter> Adapters =
    [
        new("text-encoding", "Text", "Text (other encoding)", "Re-encode text between UTF-8, UTF-16, UTF-32, Latin-1 and ASCII.", (d, o) => GetEncoding(o.Encoding).GetBytes(DecodeText(d))),
        new("csv-json", "CSV", "JSON", "Rows become an array of objects keyed by the header row.", (d, _) => Json(Csv(DecodeText(d)))),
        new("json-csv", "JSON", "CSV", "An array of flat objects becomes rows; columns are the union of keys.", (d, _) => Utf8(JsonToCsv(DecodeText(d)))),
        new("json-xml", "JSON", "XML", "Objects become elements; arrays repeat the element named item.", (d, _) => Utf8(JsonToXml(DecodeText(d)))),
        new("xml-json", "XML", "JSON", "Elements become objects; repeated names become arrays; attributes are prefixed with @.", (d, _) => Utf8(XmlToJson(DecodeText(d)))),
        new("json-yaml", "JSON", "YAML", "Block-style YAML with every string quoted.", (d, _) => Utf8(JsonToYaml(DecodeText(d)))),
        new("csv-tsv", "CSV", "TSV", "Same table, tab separated.", (d, _) => { var (h, r) = Csv(DecodeText(d)); return TableExporter.Render("TSV", "t", h, r, DateTimeOffset.Now); }),
        new("tsv-csv", "TSV", "CSV", "Same table, comma separated.", (d, _) => { var (h, r) = TableExporter.ParseDelimited(DecodeText(d), '\t'); return TableExporter.Render("CSV", "t", h, r, DateTimeOffset.Now); }),
        new("json-pretty", "JSON", "JSON (formatted)", "Indents a JSON document.", (d, _) => Utf8(JsonTreeEdit.Format(JsonTreeEdit.Parse(DecodeText(d))))),
        new("json-min", "JSON", "JSON (minified)", "Removes all insignificant whitespace.", (d, _) => Utf8(JsonTreeEdit.Parse(DecodeText(d))?.ToJsonString() ?? "null")),
        new("image-png", "Image (BMP, JPEG, GIF, TIFF, PNG)", "PNG", "Decoded and re-encoded with the Windows imaging codecs.", (d, o) => Image(d, "png", o)),
        new("image-jpg", "Image (BMP, JPEG, GIF, TIFF, PNG)", "JPEG", "Re-encoded at the chosen quality; transparency is flattened to white.", (d, o) => Image(d, "jpg", o)),
        new("image-bmp", "Image (BMP, JPEG, GIF, TIFF, PNG)", "BMP", "Uncompressed bitmap.", (d, o) => Image(d, "bmp", o)),
        new("image-gif", "Image (BMP, JPEG, GIF, TIFF, PNG)", "GIF", "First frame, 256 colours.", (d, o) => Image(d, "gif", o)),
        new("image-tiff", "Image (BMP, JPEG, GIF, TIFF, PNG)", "TIFF", "First frame.", (d, o) => Image(d, "tiff", o)),
        new("zip-tar", "ZIP", "TAR", "Repacks every entry; names are kept.", (d, _) => ZipToTar(d)),
        new("tar-zip", "TAR", "ZIP", "Repacks every entry; names are kept.", (d, _) => TarToZip(d)),
        new("gzip", "Any file", "GZ", "Compresses one file with gzip.", (d, _) => Gzip(d)),
        new("gunzip", "GZ", "Original file", "Decompresses a gzip file.", (d, _) => Gunzip(d)),
    ];

    /// <summary>Formats that people ask for and that need software this app does not carry. Listed so the gap is visible, never faked.</summary>
    public static readonly IReadOnlyList<UnavailableAdapter> Unavailable =
    [
        new("DOCX / ODT / RTF", "PDF", "Needs a word-processor layout engine; none is bundled."), new("PDF", "DOCX / images", "Needs a PDF renderer; none is bundled."),
        new("Video / audio (MP4, MKV, MP3, FLAC)", "any other", "Needs an encoder library such as FFmpeg; the app does not download or run external converters."),
        new("HEIC / WebP / AVIF / RAW images", "PNG / JPEG", "Windows codecs for these are optional store extensions and are not guaranteed to be present."),
        new("7z / RAR", "ZIP / TAR", "Needs their archive libraries; none is bundled."), new("XLSX / ODS", "CSV", "Spreadsheet reading is not implemented in the converter (XLSX export is in Table exports)."),
        new("Markdown", "HTML / PDF", "Not implemented in the converter; the documentation reader renders Markdown for viewing."),
    ];

    public static ConverterAdapter? Find(string id) => Adapters.FirstOrDefault(a => a.Id == id);

    public static string Extension(string id) => id switch
    {
        "text-encoding" => "txt", "csv-json" or "json-pretty" or "json-min" or "xml-json" => "json", "json-csv" or "tsv-csv" => "csv", "json-xml" => "xml", "json-yaml" => "yaml", "csv-tsv" => "tsv",
        "image-png" => "png", "image-jpg" => "jpg", "image-bmp" => "bmp", "image-gif" => "gif", "image-tiff" => "tiff", "zip-tar" => "tar", "tar-zip" => "zip", "gzip" => "gz", _ => "bin",
    };

    /// <summary>Runs one adapter with size limits; failures become a message, never an exception.</summary>
    public static ConvertResult Convert(string id, byte[] data, ConvertOptions options)
    {
        var a = Find(id); if (a is null) return new(false, null, "Unknown conversion.", "bin");
        if (data.Length > MaxBytes) return new(false, null, "The file is larger than " + MaxBytes / 1024 / 1024 + " MiB.", Extension(id));
        try { return new(true, a.Run(data, options), null, Extension(id)); }
        catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException or System.Xml.XmlException or NotSupportedException or IOException or NotImplementedException or System.Runtime.InteropServices.COMException) { return new(false, null, e.Message, Extension(id)); }
    }

    /// <summary>Converts many files in order with progress and cancellation; each file succeeds or fails on its own.</summary>
    public static async Task<IReadOnlyList<(string Source, ConvertResult Result, string? Output)>> RunQueueAsync(string id, IReadOnlyList<string> sources, string outputFolder, ConvertOptions options, IProgress<(int Done, int Total)>? progress, CancellationToken cancellation)
    {
        var results = new List<(string, ConvertResult, string?)>();
        Directory.CreateDirectory(outputFolder);
        for (var i = 0; i < sources.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var src = sources[i];
            ConvertResult r; string? output = null;
            try
            {
                var info = new FileInfo(src);
                if (info.Length > MaxBytes) r = new(false, null, "The file is larger than " + MaxBytes / 1024 / 1024 + " MiB.", Extension(id));
                else { var bytes = await File.ReadAllBytesAsync(src, cancellation); r = await Task.Run(() => Convert(id, bytes, options with { Name = Path.GetFileNameWithoutExtension(src) }), cancellation); }
                if (r.Ok)
                {
                    output = Unique(Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(src) + "." + r.Extension));
                    await File.WriteAllBytesAsync(output, r.Bytes!, cancellation);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r = new(false, null, e.Message, Extension(id)); }
            results.Add((src, r, output)); progress?.Report((i + 1, sources.Count));
        }
        return results;
    }

    /// <summary>Never overwrites: a taken name gets a numeric suffix.</summary>
    public static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!; var name = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (var i = 2; ; i++) { var p = Path.Combine(dir, name + " (" + i + ")" + ext); if (!File.Exists(p)) return p; }
    }

    private static byte[] Utf8(string s) => new UTF8Encoding(false).GetBytes(s);

    private static (IReadOnlyList<string> Headers, IReadOnlyList<string[]> Rows) Csv(string text) => TableExporter.ParseDelimited(text, ',');

    private static byte[] Json((IReadOnlyList<string> Headers, IReadOnlyList<string[]> Rows) t)
    {
        var headers = TableExport.UniqueHeaders(t.Headers);
        var arr = new JsonArray(); foreach (var row in t.Rows) { var o = new JsonObject(); for (var i = 0; i < headers.Count; i++) o[headers[i]] = i < row.Length ? row[i] : ""; arr.Add(o); }
        return Utf8(JsonTreeEdit.Format(arr));
    }

    private static string JsonToCsv(string json)
    {
        var node = JsonTreeEdit.Parse(json); if (node is JsonObject single) node = new JsonArray(single.DeepClone());
        if (node is not JsonArray arr) throw new InvalidDataException("Expected an array of objects.");
        var headers = new List<string>(); foreach (var o in arr.OfType<JsonObject>()) foreach (var k in o.Select(p => p.Key)) if (!headers.Contains(k)) headers.Add(k);
        var rows = arr.Select(n => n is JsonObject o ? headers.Select(h => o[h] is null ? "" : o[h] is JsonValue v ? (v.TryGetValue<string>(out var s) ? s : v.ToJsonString()) : o[h]!.ToJsonString()).ToArray() : throw new InvalidDataException("Every item must be an object.")).ToList();
        return Encoding.UTF8.GetString(TableExporter.Render("CSV", "t", headers, rows, DateTimeOffset.Now));
    }

    private static string XmlName(string n) { var s = new string(n.Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' ? c : '_').ToArray()); return s.Length == 0 || char.IsDigit(s[0]) || s[0] is '-' or '.' ? "_" + s : s; }

    private static XElement ToXml(string name, JsonNode? n) => n switch
    {
        JsonObject o => new XElement(XmlName(name), o.Select(p => p.Value is JsonArray a ? new XElement(XmlName(p.Key), a.Select(x => ToXml("item", x))) : ToXml(p.Key, p.Value))),
        JsonArray a => new XElement(XmlName(name), a.Select(x => ToXml("item", x))),
        null => new XElement(XmlName(name)),
        _ => new XElement(XmlName(name), ((JsonValue)n).TryGetValue<string>(out var s) ? TableExporter.XmlSafe(s) : n.ToJsonString()),
    };

    private static string JsonToXml(string json) => "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + ToXml("root", JsonTreeEdit.Parse(json));

    private static JsonNode? FromXml(XElement e)
    {
        var obj = new JsonObject();
        foreach (var a in e.Attributes().Where(a => !a.IsNamespaceDeclaration)) obj["@" + a.Name.LocalName] = a.Value;
        foreach (var g in e.Elements().GroupBy(x => x.Name.LocalName))
        {
            var items = g.ToList();
            obj[g.Key] = items.Count == 1 ? FromXml(items[0]) : new JsonArray(items.Select(FromXml).ToArray());
        }
        if (!e.HasElements) return obj.Count == 0 ? JsonValue.Create(e.Value) : new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())).Append(KeyValuePair.Create("#text", (JsonNode?)JsonValue.Create(e.Value))));
        return obj;
    }

    private static string XmlToJson(string xml)
    {
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersFromEntities = 0 };
        using var reader = System.Xml.XmlReader.Create(new StringReader(xml), settings);
        var doc = XDocument.Load(reader);
        return JsonTreeEdit.Format(new JsonObject { [doc.Root!.Name.LocalName] = FromXml(doc.Root) });
    }

    private static string JsonToYaml(string json)
    {
        var sb = new StringBuilder();
        void Write(JsonNode? n, int indent, bool inList)
        {
            var pad = new string(' ', indent);
            switch (n)
            {
                case JsonObject o when o.Count == 0: sb.Append(inList ? "" : pad).AppendLine("{}"); break;
                case JsonObject o:
                    var first = true;
                    foreach (var (k, v) in o)
                    {
                        sb.Append(inList && first ? "" : pad).Append(TableExporter.YamlScalar(k)).Append(':'); first = false;
                        if (v is JsonObject { Count: > 0 } or JsonArray { Count: > 0 }) { sb.AppendLine(); Write(v, indent + 2, false); } else { sb.Append(' '); Write(v, 0, true); }
                    }
                    break;
                case JsonArray a when a.Count == 0: sb.Append(inList ? "" : pad).AppendLine("[]"); break;
                case JsonArray a:
                    foreach (var item in a)
                    {
                        sb.Append(pad).Append("- ");
                        if (item is JsonObject { Count: > 0 }) Write(item, indent + 2, true);
                        else if (item is JsonArray { Count: > 0 }) { sb.AppendLine(); Write(item, indent + 2, false); }
                        else Write(item, 0, true);
                    }
                    break;
                case null: sb.AppendLine("null"); break;
                default: { var v = (JsonValue)n; sb.AppendLine(v.TryGetValue<string>(out var s) ? TableExporter.YamlScalar(s) : v.ToJsonString()); break; }
            }
        }
        Write(JsonTreeEdit.Parse(json), 0, false);
        return sb.ToString();
    }

    private static byte[] Image(byte[] data, string format, ConvertOptions o)
    {
        var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(data), System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        System.Windows.Media.Imaging.BitmapSource frame = decoder.Frames[0];
        if (format == "jpg" && frame.Format.HasAlpha())
        {
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen()) { dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new System.Windows.Rect(0, 0, frame.PixelWidth, frame.PixelHeight)); dc.DrawImage(frame, new System.Windows.Rect(0, 0, frame.PixelWidth, frame.PixelHeight)); }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(frame.PixelWidth, frame.PixelHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); rtb.Render(visual); frame = rtb;
        }
        System.Windows.Media.Imaging.BitmapEncoder enc = format switch
        {
            "png" => new System.Windows.Media.Imaging.PngBitmapEncoder(), "jpg" => new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = Math.Clamp(o.Quality, 1, 100) },
            "bmp" => new System.Windows.Media.Imaging.BmpBitmapEncoder(), "gif" => new System.Windows.Media.Imaging.GifBitmapEncoder(), "tiff" => new System.Windows.Media.Imaging.TiffBitmapEncoder(), _ => throw new ArgumentException("format"),
        };
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
        using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray();
    }

    private static bool HasAlpha(this System.Windows.Media.PixelFormat f) { var n = f.ToString(); return n.Contains("bgra", StringComparison.OrdinalIgnoreCase) || n.Contains("rgba", StringComparison.OrdinalIgnoreCase); }

    private static byte[] Gzip(byte[] d) { using var ms = new MemoryStream(); using (var g = new GZipStream(ms, CompressionLevel.Optimal, true)) g.Write(d); return ms.ToArray(); }
    private static byte[] Gunzip(byte[] d)
    {
        using var g = new GZipStream(new MemoryStream(d), CompressionMode.Decompress); using var o = new MemoryStream();
        var buffer = new byte[81920]; long total = 0; int n;
        while ((n = g.Read(buffer)) > 0) { total += n; if (total > MaxBytes) throw new InvalidDataException("The decompressed data exceeds the size limit."); o.Write(buffer, 0, n); }
        return o.ToArray();
    }

    private static string SafeEntryName(string name)
    {
        var n = name.Replace('\\', '/').TrimStart('/');
        if (n.Split('/').Any(p => p == "..")) throw new InvalidDataException("An entry name tries to leave the archive folder: " + name);
        return n;
    }

    private static byte[] ZipToTar(byte[] d)
    {
        using var zip = new ZipArchive(new MemoryStream(d), ZipArchiveMode.Read); using var ms = new MemoryStream();
        using (var tar = new System.Formats.Tar.TarWriter(ms, true))
        {
            long total = 0;
            foreach (var e in zip.Entries)
            {
                var name = SafeEntryName(e.FullName); if (name.Length == 0) continue;
                if (e.FullName.EndsWith('/')) { tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.Directory, name)); continue; }
                total += e.Length; if (total > MaxBytes) throw new InvalidDataException("The archive expands beyond the size limit.");
                var entry = new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, name) { DataStream = e.Open() }; tar.WriteEntry(entry);
            }
        }
        return ms.ToArray();
    }

    private static byte[] TarToZip(byte[] d)
    {
        using var tar = new System.Formats.Tar.TarReader(new MemoryStream(d)); using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            long total = 0; System.Formats.Tar.TarEntry? e;
            while ((e = tar.GetNextEntry()) is not null)
            {
                var name = SafeEntryName(e.Name); if (name.Length == 0) continue;
                if (e.EntryType == System.Formats.Tar.TarEntryType.Directory) { zip.CreateEntry(name.TrimEnd('/') + "/"); continue; }
                if (e.DataStream is null) continue;
                total += e.Length; if (total > MaxBytes) throw new InvalidDataException("The archive expands beyond the size limit.");
                using var o = zip.CreateEntry(name, CompressionLevel.Optimal).Open(); e.DataStream.CopyTo(o);
            }
        }
        return ms.ToArray();
    }
}
