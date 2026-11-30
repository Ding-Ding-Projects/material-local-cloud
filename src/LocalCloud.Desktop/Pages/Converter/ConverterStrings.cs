using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Converter;

internal static class ConverterStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["cv.title"] = new("File converter", "檔案轉換器"),
        ["cv.help"] = new("Convert many files at once with the converters built into this app: text encodings, CSV, TSV, JSON, XML, YAML, images and archives. Nothing is uploaded and no outside converter is run.", "使用應用程式內建的轉換器一次轉換多個檔案：文字編碼、CSV、TSV、JSON、XML、YAML、圖片和壓縮檔。不會上傳任何內容，也不會執行外部轉換器。", "Swap formats in bulk, politely, on your own machine."),
        ["cv.conversion"] = new("Conversion", "轉換類型"), ["cv.encoding"] = new("Output text encoding", "輸出文字編碼"), ["cv.quality"] = new("JPEG quality", "JPEG 品質"),
        ["cv.files"] = new("Files to convert", "要轉換的檔案"), ["cv.add"] = new("Add files", "新增檔案"), ["cv.clear"] = new("Clear list", "清除清單"), ["cv.outFolder"] = new("Output folder", "輸出資料夾"),
        ["cv.run"] = new("Convert", "轉換"), ["cv.cancel"] = new("Cancel", "取消"), ["cv.progress"] = new("Conversion progress", "轉換進度"), ["cv.results"] = new("Results", "結果"),
        ["cv.noFiles"] = new("Add at least one file first.", "請先新增至少一個檔案。"), ["cv.done"] = new("{0} of {1} converted", "已轉換 {0} / {1}"), ["cv.cancelled"] = new("Cancelled. Files already written are kept.", "已取消。已寫入的檔案會保留。"),
        ["cv.unavailable"] = new("Not available", "不可用"), ["cv.unavailableHelp"] = new("These conversions need software this app does not carry, so they are listed but disabled.", "這些轉換需要本應用程式沒有附帶的軟件，因此只列出而不啟用。"),
    };
}
