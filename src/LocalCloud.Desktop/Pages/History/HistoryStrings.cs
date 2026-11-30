using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.History;

internal static class HistoryStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["hist.page"] = new("Version history", "版本記錄", "Version history (the undo that remembers)"),
        ["hist.help"] = new("Every settled change to your settings is kept as a revision in a local repository inside the profile folder. Restoring adds a new revision and never erases an old one.", "你的設定每次穩定變更都會在設定檔資料夾內的本機儲存庫保留為一個修訂版。還原只會新增修訂版,不會刪除舊的。"),
        ["hist.on"] = new("Record revisions", "記錄修訂版"),
        ["hist.on.help"] = new("When on, a revision is saved a few seconds after your settings change. It runs in the background and never delays what you do.", "開啟後,設定變更數秒後會儲存一個修訂版。在背景執行,不會拖慢你的操作。"),
        ["hist.now"] = new("Record a revision now", "立即記錄修訂版"),
        ["hist.now.done"] = new("A revision was recorded.", "已記錄修訂版。"), ["hist.now.none"] = new("Nothing has changed since the last revision.", "自上次修訂版後沒有變更。"),
        ["hist.search"] = new("Search revisions", "搜尋修訂版"),
        ["hist.action"] = new("Kind", "類型"), ["hist.action.all"] = new("All", "全部"), ["hist.action.settings"] = new("Settings", "設定"), ["hist.action.restore"] = new("Restores", "還原"), ["hist.action.init"] = new("Start", "開始"),
        ["hist.count"] = new("{0} revisions", "{0} 個修訂版"),
        ["hist.empty"] = new("No revisions yet. Change a setting and one appears shortly.", "暫時沒有修訂版。更改一項設定,稍後就會出現。"),
        ["hist.restore"] = new("Restore settings from here", "由此還原設定"),
        ["hist.restore.done"] = new("Settings were restored from {0}. The restore is a new revision.", "已由 {0} 還原設定。此還原會成為新的修訂版。"),
        ["hist.restore.fail"] = new("That revision has no settings to restore.", "該修訂版沒有可還原的設定。"),
        ["hist.excluded"] = new("Left out of history: caches, locks, logs, temporary files and sealed secret stores.", "不納入記錄:快取、鎖定檔、記錄檔、暫存檔和加密的機密儲存。"),
        ["hist.error"] = new("The last recording failed: {0}", "上次記錄失敗:{0}"),
        ["hist.tracked"] = new("Files in history", "記錄中的檔案"),
        ["hist.reset"] = new("Reset history settings", "重設記錄設定"), ["hist.resetDone"] = new("History settings were reset.", "記錄設定已重設。"),
    };
}
