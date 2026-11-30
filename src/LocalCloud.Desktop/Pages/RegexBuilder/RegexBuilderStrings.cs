using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.RegexBuilder;

internal static class RegexBuilderStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["rx.title"] = new("Regex builder", "正則表達式建構器"),
        ["rx.help"] = new("Build, test, explain and convert a regular expression. Every search field has its own builder with its own pattern, flags and sample.", "建立、測試、解釋及轉換正則表達式。每個搜尋欄都有自己的建構器、模式、旗標和樣本。", "Poke a pattern until it behaves. Every search box gets its own private workbench."),
        ["rx.open"] = new("Regex builder", "正則建構器"), ["rx.close"] = new("Close", "關閉"),
        ["rx.pattern"] = new("Pattern", "模式"), ["rx.sample"] = new("Sample text", "樣本文字"), ["rx.matches"] = new("Matches", "符合項目"),
        ["rx.flag"] = new("Flag", "旗標"), ["rx.engine"] = new("Engine", "引擎"), ["rx.empty"] = new("Type a pattern to test it.", "輸入模式即可測試。"),
        ["rx.apply"] = new("Use in search", "用於搜尋"), ["rx.applied"] = new("Pattern applied to the search field.", "已將模式套用到搜尋欄。"),
        ["rx.escape"] = new("Escape as literal", "跳脫為純文字"), ["rx.tabs"] = new("Builder sections", "建構器分頁"),
        ["rx.test"] = new("Test", "測試"), ["rx.cases"] = new("Test cases", "測試案例"), ["rx.explain"] = new("Explain", "解釋"), ["rx.replace"] = new("Replace", "取代"),
        ["rx.split"] = new("Split", "分割"), ["rx.convert"] = new("Convert", "轉換"), ["rx.library"] = new("Library", "資料庫"), ["rx.history"] = new("History", "歷史"),
        ["rx.flavours"] = new("Flavours", "風味"), ["rx.diagnose"] = new("Diagnose", "診斷"),
        ["rx.casesBox"] = new("Expected outcomes", "預期結果"), ["rx.casesHelp"] = new("One line each: start with + for must match or - for must not match.", "每行一項：+ 代表必須符合，- 代表不可符合。"), ["rx.results"] = new("Results", "結果"),
        ["rx.explainNote"] = new("The explanation is written in English only; it explains the .NET syntax.", "解釋只提供英文，內容說明 .NET 語法。"), ["rx.refresh"] = new("Refresh", "重新整理"),
        ["rx.replacement"] = new("Replacement", "取代文字"), ["rx.output"] = new("Output", "輸出"), ["rx.replaced"] = new("{0} replacements", "共取代 {0} 處"), ["rx.pieces"] = new("Pieces", "分段"),
        ["rx.target"] = new("Target", "目標"), ["rx.kind"] = new("Operation", "操作"), ["rx.copy"] = new("Copy", "複製"), ["rx.lossy"] = new("Lossy conversion.", "轉換會損失部分資訊。"),
        ["rx.use"] = new("Use", "使用"), ["rx.delete"] = new("Delete", "刪除"), ["rx.save"] = new("Save", "儲存"), ["rx.saveName"] = new("Name", "名稱"),
        ["rx.saveRefused"] = new("Give the pattern a name and make sure it is valid.", "請輸入名稱並確保模式有效。"), ["rx.snippets"] = new("Ready-made patterns", "現成模式"), ["rx.saved"] = new("Saved patterns", "已儲存模式"),
        ["rx.experiments"] = new("Experiments", "實驗"), ["rx.recent"] = new("Recent patterns", "最近使用"), ["rx.flavourNote"] = new("Which constructs each regex flavour supports.", "各正則風味支援的語法。"), ["rx.run"] = new("Run", "執行"),
    };
}
