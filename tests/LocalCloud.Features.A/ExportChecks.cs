using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class ExportChecks
{
    public static async Task Run(Action<string, bool> check)
    {
        string[] headers = ["id", "name", "name"];
        List<string[]> rows = [["1", "Ada, \"C\"", "x<y&z"], ["2", "multi\nline", "中文"]];
        var now = DateTimeOffset.UtcNow;
        string Text(string f) => Encoding.UTF8.GetString(TableExporter.Render(f, "t", headers, rows, now));
        check("export: csv quotes commas and quotes", Text("CSV").Contains("\"Ada, \"\"C\"\"\""));
        var (h, r) = TableExporter.ParseDelimited(Text("CSV"), ',');
        check("export: csv round trips through the parser", h.Count == 3 && r.Count == 2 && r[0][1] == "Ada, \"C\"" && r[1][1] == "multi\nline");
        check("export: tsv uses tabs", Text("TSV").Split("\r\n")[0] == "id\tname\tname (2)");
        check("export: duplicate headers made unique", Text("JSON").Contains("name (2)"));
        var xml = XDocument.Parse(Text("XML"));
        check("export: xml is well formed with escaping", xml.Descendants("c3").First().Value == "x<y&z" && xml.Descendants("row").Count() == 2);
        check("export: xml drops control characters", XDocument.Parse(TableExporter.Xml("t", ["a"], [["bad\u0001char"]], now)).Descendants("c1").First().Value == "badchar");
        var yaml = Text("YAML");
        check("export: yaml scalars are quoted", yaml.Contains("\"Ada, \\\"C\\\"\"") && yaml.Contains("\"multi\\nline\"") && yaml.Contains("count: 2"));
        check("export: yaml empty rows", TableExporter.Yaml("t", ["a"], [], now).Contains("rows: []"));
        check("export: markdown escapes pipes", TableExport.MarkdownCell("a|b") == "a\\|b");
        check("export: html escapes", Text("HTML").Contains("x&lt;y&amp;z"));
        var xlsx = TableExporter.Render("XLSX", "t", headers, rows, now);
        using (var zip = new ZipArchive(new MemoryStream(xlsx)))
        {
            var names = zip.Entries.Select(e => e.FullName).ToHashSet();
            check("export: xlsx has the required parts", names.IsSupersetOf(["[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/worksheets/sheet1.xml"]));
            var sheet = XDocument.Load(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            check("export: xlsx sheet holds every row and the text", sheet.Descendants(ns + "row").Count() == 3 && sheet.Descendants(ns + "t").Any(t => t.Value == "中文"));
            foreach (var e in zip.Entries) XDocument.Load(e.Open());
            check("export: every xlsx part is well formed xml", true);
        }
        check("export: xlsx column letters", TableExporter.ColumnName(0) == "A" && TableExporter.ColumnName(25) == "Z" && TableExporter.ColumnName(26) == "AA" && TableExporter.ColumnName(701) == "ZZ" && TableExporter.ColumnName(702) == "AAA");
        var pdf = Encoding.Latin1.GetString(TableExporter.Render("PDF", "t", headers, rows, now));
        check("export: pdf structure", pdf.StartsWith("%PDF-1.4") && pdf.TrimEnd().EndsWith("%%EOF") && pdf.Contains("/Type /Page") && pdf.Contains("startxref"));
        var big = Enumerable.Range(0, 200).Select(i => new[] { i.ToString() }).ToList();
        check("export: pdf paginates", Encoding.Latin1.GetString(TableExporter.Render("PDF", "t", ["n"], big, now)).Split("/Type /Page ").Length - 1 >= 4);
        var xrefOffset = int.Parse(pdf.Split("startxref\n")[1].Split('\n')[0]);
        check("export: pdf xref offset points at the table", pdf[xrefOffset..].StartsWith("xref"));
        // bulk runner
        var seen = new List<int>();
        var result = await BulkRunner.RunAsync([1, 2, 3, 4], (i, _) => { if (i == 2) throw new InvalidOperationException("two failed"); seen.Add(i); return Task.CompletedTask; });
        check("bulk: errors do not stop the run", result.Succeeded == 3 && result.Failed == 1 && result.Failures.Single().Error == "two failed" && seen.SequenceEqual([1, 3, 4]));
        using var cts = new CancellationTokenSource();
        var cancelled = await BulkRunner.RunAsync([1, 2, 3], (i, c) => { if (i == 1) cts.Cancel(); return Task.CompletedTask; }, null, cts.Token);
        check("bulk: cancelling accounts for every item", cancelled.Cancelled && cancelled.Succeeded == 1 && cancelled.Skipped == 2 && cancelled.Items.Count == 3);
        check("bulk: select modes", BulkRunner.Select(["a", "b", "c"], ["a"], "invert").SetEquals(["b", "c"]) && BulkRunner.Select(["a", "b"], [], "all").Count == 2 && BulkRunner.Select(["a"], ["a"], "none").Count == 0);
    }
}
