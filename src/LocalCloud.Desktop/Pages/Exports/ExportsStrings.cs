using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Exports;

internal static class ExportsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["exp.title"] = new("Table exports", "表格匯出"),
        ["exp.help"] = new("Turn delimited text into CSV, TSV, JSON, XML, YAML, Markdown, HTML, XLSX or PDF. Every table in the app uses the same exporter through its Export button.", "將分隔文字轉成 CSV、TSV、JSON、XML、YAML、Markdown、HTML、XLSX 或 PDF。應用程式內每個表格都透過匯出按鈕使用同一個匯出器。", "One pile of rows, nine ways to hand it over."),
        ["exp.export"] = new("Export", "匯出"), ["exp.name"] = new("Table name", "表格名稱"), ["exp.input"] = new("Table data", "表格資料"), ["exp.delimiter"] = new("Separator", "分隔符"),
        ["exp.format"] = new("Format", "格式"), ["exp.preview"] = new("Preview", "預覽"), ["exp.open"] = new("Open file", "開啟檔案"), ["exp.save"] = new("Save export", "儲存匯出"), ["exp.copy"] = new("Copy preview", "複製預覽"),
        ["exp.summary"] = new("{0} columns, {1} rows", "{0} 欄，{1} 列"), ["exp.binary"] = new("{0} is a binary format: {1} bytes. Save it to view it.", "{0} 是二進位格式：{1} 位元組。請儲存後檢視。"),
        ["exp.saved"] = new("Saved {0}", "已儲存 {0}"), ["exp.failed"] = new("Could not save: {0}", "無法儲存：{0}"),
        ["exp.note"] = new("PDF draws printable ASCII only; other characters appear as question marks. Use XLSX or HTML for full Unicode.", "PDF 只繪製可列印的 ASCII，其他字元會顯示為問號。需要完整 Unicode 請用 XLSX 或 HTML。"),
    };
}
