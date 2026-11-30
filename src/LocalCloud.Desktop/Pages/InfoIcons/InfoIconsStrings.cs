using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.InfoIcons;

internal static class InfoIconsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["info.about"] = new("About {0}", "關於 {0}"),
        ["info.title"] = new("What this does", "這是什麼"),
        ["info.page"] = new("Explanations", "說明"),
        ["info.help"] = new("Every setting explains itself with a line under it and an info icon. This page lists all of them so you can search.", "每個設定下方都有一行說明和資訊圖示。此頁列出全部說明,方便搜尋。"),
        ["info.icons"] = new("Show info icons", "顯示資訊圖示"),
        ["info.icons.help"] = new("Hides the small info icon beside each setting. The one-line description stays.", "隱藏每個設定旁的資訊圖示,但保留一行說明。"),
        ["info.search"] = new("Search explanations", "搜尋說明"),
        ["info.count"] = new("{0} explanations", "{0} 項說明"),
        ["info.reset"] = new("Reset", "重設"), ["info.resetDone"] = new("Info icon settings were reset.", "資訊圖示設定已重設。"),
    };
}
