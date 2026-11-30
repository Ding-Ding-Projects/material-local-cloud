using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.OfflineDocs;

internal static class OfflineDocsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["od.title"] = new("Documentation", "說明文件"),
        ["od.help"] = new("Read the feature articles without a network. Search every article with a pattern; links between articles open inside the reader.", "無需網絡即可閱讀功能文章。可用模式搜尋所有文章；文章之間的連結會在閱讀器內開啟。", "The manual, in the room with you."),
        ["od.search"] = new("Search articles", "搜尋文章"), ["od.searchHint"] = new("Title, path or text", "標題、路徑或內容"), ["od.reader"] = new("Article reader", "文章閱讀器"),
        ["od.open"] = new("Open a docs folder", "開啟文件資料夾"), ["od.none"] = new("No documentation folder was found next to the app. Open a folder of Markdown files.", "應用程式旁找不到文件資料夾。請開啟含有 Markdown 檔案的資料夾。"),
        ["od.count"] = new("{0} of {1} articles", "{0} / {1} 篇文章"), ["od.missing"] = new("That link points outside the loaded articles: {0}", "該連結指向已載入文章以外：{0}"),
    };
}
