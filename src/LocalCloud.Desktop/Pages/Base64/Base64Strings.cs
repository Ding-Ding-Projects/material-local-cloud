using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Base64;

internal static class Base64Strings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["b64.title"] = new("Base64", "Base64 工具"),
        ["b64.help"] = new("Encode and decode text and files with the standard, URL-safe and MIME alphabets. Everything stays on this computer.", "以標準、URL 安全及 MIME 字母表編碼和解碼文字及檔案。所有處理都在本機完成。", "Turn bytes into letters and back again, without leaving the building."),
        ["b64.tabs"] = new("Base64 sections", "Base64 分頁"), ["b64.text"] = new("Text", "文字"), ["b64.file"] = new("File", "檔案"), ["b64.url"] = new("Data URL", "資料 URL"),
        ["b64.input"] = new("Input", "輸入"), ["b64.output"] = new("Output", "輸出"), ["b64.variant"] = new("Alphabet", "字母表"), ["b64.encoding"] = new("Text encoding", "文字編碼"),
        ["b64.padding"] = new("Padding", "補位"), ["b64.strict"] = new("Strict decoding", "嚴格解碼"), ["b64.encode"] = new("Encode", "編碼"), ["b64.decode"] = new("Decode", "解碼"),
        ["b64.swap"] = new("Use output as input", "輸出變輸入"), ["b64.copy"] = new("Copy output", "複製輸出"), ["b64.ok"] = new("Done. {0} bytes, SHA-256 {1}", "完成。{0} 位元組，SHA-256 {1}"),
        ["b64.fail"] = new("Could not decode: {0} (offset {1})", "無法解碼：{0}（位置 {1}）"), ["b64.notText"] = new("The decoded bytes are not valid text in this encoding; save them as a file instead.", "解碼後的位元組不是此編碼的有效文字，請改存成檔案。"),
        ["b64.encodeFile"] = new("Encode a file to a text file", "將檔案編碼成文字檔"), ["b64.decodeFile"] = new("Decode a text file to a file", "將文字檔解碼成檔案"),
        ["b64.fileDone"] = new("Saved {0}. {1} bytes, SHA-256 {2}", "已儲存 {0}。{1} 位元組，SHA-256 {2}"), ["b64.cancel"] = new("Cancel", "取消"), ["b64.cancelled"] = new("Cancelled.", "已取消。"),
        ["b64.mime"] = new("MIME type", "MIME 類型"), ["b64.build"] = new("Build data URL from a file", "由檔案建立資料 URL"), ["b64.parse"] = new("Parse data URL", "解析資料 URL"),
        ["b64.dataUrl"] = new("Data URL", "資料 URL"), ["b64.saveBytes"] = new("Save decoded bytes", "儲存解碼位元組"),
    };
}
