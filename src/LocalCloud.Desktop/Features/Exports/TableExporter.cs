using System.IO;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace LocalCloud.Desktop.Features;

/// <summary>Every table export format: the five text formats of <see cref="TableExport"/> plus XML, YAML, a real XLSX package and a simple PDF.</summary>
public static class TableExporter
{
    public static readonly IReadOnlyList<string> Formats = ["CSV", "TSV", "JSON", "XML", "YAML", "Markdown", "HTML", "XLSX", "PDF"];

    public static string Extension(string format) => format switch { "XML" => "xml", "YAML" => "yaml", "XLSX" => "xlsx", "PDF" => "pdf", _ => TableExport.Extension(format) };
    public static bool IsBinary(string format) => format is "XLSX" or "PDF";

    /// <summary>The export as bytes. Text formats are UTF-8 without a byte order mark.</summary>
    public static byte[] Render(string format, string table, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows, DateTimeOffset exported) => format switch
    {
        "XLSX" => Xlsx(table, TableExport.UniqueHeaders(headers), rows),
        "PDF" => Pdf(table, TableExport.UniqueHeaders(headers), rows, exported),
        "XML" => Encoding.UTF8.GetBytes(Xml(table, TableExport.UniqueHeaders(headers), rows, exported)),
        "YAML" => Encoding.UTF8.GetBytes(Yaml(table, TableExport.UniqueHeaders(headers), rows, exported)),
        _ => Encoding.UTF8.GetBytes(TableExport.Render(format, table, headers, rows, exported)),
    };

    private static string Cell(string[] row, int i) => i < row.Length ? row[i] ?? "" : "";

    /// <summary>XML 1.0 forbids most control characters; they are dropped rather than producing a file no parser accepts.</summary>
    public static string XmlSafe(string value) => new(value.Where(c => c is '\t' or '\n' or '\r' || (c >= ' ' && c != '￾' && c != '￿')).ToArray());

    private static string ElementName(int index) => "c" + (index + 1);

    public static string Xml(string table, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows, DateTimeOffset exported)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<table name=\"").Append(SecurityElement.Escape(XmlSafe(table))).Append("\" exported=\"").Append(exported.ToString("o")).Append("\" count=\"").Append(rows.Count).Append("\">\n  <columns>\n");
        for (var i = 0; i < headers.Count; i++) sb.Append("    <column id=\"").Append(ElementName(i)).Append("\">").Append(SecurityElement.Escape(XmlSafe(headers[i]))).Append("</column>\n");
        sb.Append("  </columns>\n  <rows>\n");
        foreach (var row in rows)
        {
            sb.Append("    <row>\n");
            for (var i = 0; i < headers.Count; i++) sb.Append("      <").Append(ElementName(i)).Append('>').Append(SecurityElement.Escape(XmlSafe(Cell(row, i)))).Append("</").Append(ElementName(i)).Append(">\n");
            sb.Append("    </row>\n");
        }
        return sb.Append("  </rows>\n</table>\n").ToString();
    }

    /// <summary>A double-quoted YAML scalar, so any text (colons, leading dashes, newlines, the word "null") stays a string.</summary>
    public static string YamlScalar(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: if (c < ' ' || c == '\u007f') sb.Append("\\x").Append(((int)c).ToString("x2")); else sb.Append(c); break;
            }
        }
        return sb.Append('"').ToString();
    }

    public static string Yaml(string table, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows, DateTimeOffset exported)
    {
        var sb = new StringBuilder();
        sb.Append("table: ").AppendLine(YamlScalar(table)).Append("exported: ").AppendLine(YamlScalar(exported.ToString("o"))).Append("count: ").AppendLine(rows.Count.ToString());
        if (rows.Count == 0) return sb.Append("rows: []").AppendLine().ToString();
        sb.AppendLine("rows:");
        foreach (var row in rows)
            for (var i = 0; i < headers.Count; i++) sb.Append(i == 0 ? "  - " : "    ").Append(YamlScalar(headers[i])).Append(": ").AppendLine(YamlScalar(Cell(row, i)));
        return sb.ToString();
    }

    public static string ColumnName(int index)
    {
        var s = "";
        for (var n = index; n >= 0; n = n / 26 - 1) s = (char)('A' + n % 26) + s;
        return s;
    }

    /// <summary>A real Office Open XML workbook: a zip with one worksheet, inline strings and a bold header row.</summary>
    public static byte[] Xlsx(string table, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string name, string text) { var e = zip.CreateEntry(name, CompressionLevel.Optimal); using var w = new StreamWriter(e.Open(), new UTF8Encoding(false)); w.Write(text); }
            Add("[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/></Types>");
            Add("_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            var sheetName = new string((string.IsNullOrWhiteSpace(table) ? "Sheet1" : table).Where(c => !"[]:*?/\\".Contains(c)).Take(31).ToArray()); if (sheetName.Length == 0) sheetName = "Sheet1";
            Add("xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"" + SecurityElement.Escape(sheetName) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/><Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
            Add("xl/styles.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"2\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/><xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/></cellXfs></styleSheet>");
            var sheet = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
            void Row(int r, IEnumerable<string> cells, int style)
            {
                sheet.Append("<row r=\"").Append(r).Append("\">");
                var c = 0;
                foreach (var v in cells) { sheet.Append("<c r=\"").Append(ColumnName(c++)).Append(r).Append("\" t=\"inlineStr\" s=\"").Append(style).Append("\"><is><t xml:space=\"preserve\">").Append(SecurityElement.Escape(XmlSafe(v))).Append("</t></is></c>"); }
                sheet.Append("</row>");
            }
            Row(1, headers, 1);
            for (var i = 0; i < rows.Count; i++) Row(i + 2, headers.Select((_, c) => Cell(rows[i], c)), 0);
            sheet.Append("</sheetData></worksheet>");
            Add("xl/worksheets/sheet1.xml", sheet.ToString());
        }
        return ms.ToArray();
    }

    private static string PdfText(string s)
    {
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c < ' ' || c > '~') sb.Append('?');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// A simple multi-page PDF in the built-in Helvetica font. Only printable ASCII is drawn; any other character is
    /// shown as a question mark, which is a stated limit of this format (use XLSX or HTML for full Unicode).
    /// </summary>
    public static byte[] Pdf(string table, IReadOnlyList<string> headers, IReadOnlyList<string[]> rows, DateTimeOffset exported)
    {
        var lines = new List<string> { table, "Exported " + exported.ToString("u"), "" };
        lines.Add(string.Join(" | ", headers));
        lines.Add(new string('-', 60));
        foreach (var r in rows) lines.Add(string.Join(" | ", headers.Select((_, i) => Cell(r, i).Replace('\r', ' ').Replace('\n', ' '))));
        const int perPage = 52;
        var pages = lines.Chunk(perPage).ToList();
        var objects = new List<string>();
        var pageIds = Enumerable.Range(0, pages.Count).Select(i => 4 + i * 2).ToList();
        objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
        objects.Add("<< /Type /Pages /Kids [" + string.Join(" ", pageIds.Select(p => p + " 0 R")) + "] /Count " + pages.Count + " >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var p = 0; p < pages.Count; p++)
        {
            var content = new StringBuilder("BT /F1 9 Tf 40 800 Td 14 TL\n");
            foreach (var l in pages[p]) content.Append('(').Append(PdfText(l.Length > 120 ? l[..120] : l)).Append(") Tj T*\n");
            content.Append("ET");
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents " + (5 + p * 2) + " 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            objects.Add("<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream");
        }
        var pdf = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++) { offsets.Add(pdf.Length); pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count + 1).Append("\n0000000000 65535 f \n");
        foreach (var o in offsets) pdf.Append(o.ToString("D10")).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return Encoding.Latin1.GetBytes(pdf.ToString());
    }

    /// <summary>Parses comma or tab separated text with quoted fields into headers and rows.</summary>
    public static (IReadOnlyList<string> Headers, IReadOnlyList<string[]> Rows) ParseDelimited(string text, char separator)
    {
        var all = new List<string[]>(); var row = new List<string>(); var cell = new StringBuilder(); var quoted = false; var any = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
                continue;
            }
            if (c == '"') { quoted = true; any = true; }
            else if (c == separator) { row.Add(cell.ToString()); cell.Clear(); any = true; }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                if (any || cell.Length > 0) { row.Add(cell.ToString()); all.Add(row.ToArray()); }
                row.Clear(); cell.Clear(); any = false;
            }
            else { cell.Append(c); any = true; }
        }
        if (any || cell.Length > 0) { row.Add(cell.ToString()); all.Add(row.ToArray()); }
        return all.Count == 0 ? ([], []) : (all[0], all.Skip(1).ToList());
    }
}
