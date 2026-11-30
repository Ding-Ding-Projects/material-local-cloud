using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Converter;

internal static class ConverterStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["cv.d.text-encoding"] = new("Re-encode text between UTF-8, UTF-16, UTF-32, Latin-1 and ASCII.", "喺 UTF-8、UTF-16、UTF-32、Latin-1 同 ASCII 之間重新編碼文字。"),
        ["cv.d.csv-json"] = new("Rows become an array of objects keyed by the header row.", "每一行變成一個物件,欄名跟標題列,整份變成物件陣列。"),
        ["cv.d.json-csv"] = new("An array of flat objects becomes rows; columns are the union of keys.", "平面物件陣列變成多行,欄位係所有鍵嘅聯集。"),
        ["cv.d.json-xml"] = new("Objects become elements; arrays repeat the element named item.", "物件變成元素,陣列就重複名為 item 嘅元素。"),
        ["cv.d.xml-json"] = new("Elements become objects; repeated names become arrays; attributes are prefixed with @.", "元素變成物件,重複名稱變成陣列,屬性前面加 @。"),
        ["cv.d.json-yaml"] = new("Block-style YAML with every string quoted.", "區塊式 YAML,每個字串都加引號。"),
        ["cv.d.csv-tsv"] = new("Same table, tab separated.", "同一個表格,改用 Tab 分隔。"),
        ["cv.d.tsv-csv"] = new("Same table, comma separated.", "同一個表格,改用逗號分隔。"),
        ["cv.d.json-pretty"] = new("Indents a JSON document.", "將 JSON 文件縮排整齊。"),
        ["cv.d.json-min"] = new("Removes all insignificant whitespace.", "移除所有冇意義嘅空白。"),
        ["cv.d.image-png"] = new("Decoded and re-encoded with the Windows imaging codecs.", "用 Windows 影像編解碼器解碼再重新編碼。"),
        ["cv.d.image-jpg"] = new("Re-encoded at the chosen quality; transparency is flattened to white.", "按所選品質重新編碼,透明部分會變白色。"),
        ["cv.d.image-bmp"] = new("Uncompressed bitmap.", "未壓縮點陣圖。"),
        ["cv.d.image-gif"] = new("First frame, 256 colours.", "只取第一格,256 色。"),
        ["cv.d.image-tiff"] = new("First frame.", "只取第一格。"),
        ["cv.d.zip-tar"] = new("Repacks every entry; names are kept.", "重新打包每個項目,檔名保持不變。"),
        ["cv.d.tar-zip"] = new("Repacks every entry; names are kept.", "重新打包每個項目,檔名保持不變。"),
        ["cv.d.gzip"] = new("Compresses one file with gzip.", "用 gzip 壓縮單一檔案。"),
        ["cv.d.gunzip"] = new("Decompresses a gzip file.", "解壓縮 gzip 檔案。"),
        ["cv.title"] = new("File converter", "檔案轉換器"),
        ["cv.help"] = new("Convert many files at once with the converters built into this app: text encodings, CSV, TSV, JSON, XML, YAML, images and archives. Nothing is uploaded and no outside converter is run.", "使用應用程式內建的轉換器一次轉換多個檔案：文字編碼、CSV、TSV、JSON、XML、YAML、圖片和壓縮檔。不會上傳任何內容，也不會執行外部轉換器。", "Swap formats in bulk, politely, on your own machine."),
        ["cv.conversion"] = new("Conversion", "轉換類型"), ["cv.encoding"] = new("Output text encoding", "輸出文字編碼"), ["cv.quality"] = new("JPEG quality", "JPEG 品質"),
        ["cv.files"] = new("Files to convert", "要轉換的檔案"), ["cv.add"] = new("Add files", "新增檔案"), ["cv.clear"] = new("Clear list", "清除清單"), ["cv.outFolder"] = new("Output folder", "輸出資料夾"),
        ["cv.run"] = new("Convert", "轉換"), ["cv.cancel"] = new("Cancel", "取消"), ["cv.progress"] = new("Conversion progress", "轉換進度"), ["cv.results"] = new("Results", "結果"),
        ["cv.noFiles"] = new("Add at least one file first.", "請先新增至少一個檔案。"), ["cv.done"] = new("{0} of {1} converted", "已轉換 {0} / {1}"), ["cv.cancelled"] = new("Cancelled. Files already written are kept.", "已取消。已寫入的檔案會保留。"),
        ["cv.unavailable"] = new("Not available", "不可用"), ["cv.unavailableHelp"] = new("These conversions need software this app does not carry, so they are listed but disabled.", "這些轉換需要本應用程式沒有附帶的軟件，因此只列出而不啟用。"),
    };
}
