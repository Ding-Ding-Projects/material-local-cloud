using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Home;

internal static class HomeStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["home.title"] = new("Home", "主頁"),
        ["home.help"] = new("The engine, its calls, the services you use and what just happened.", "引擎、呼叫、你常用的服務和剛剛發生的事。"),
        ["home.w.engine"] = new("Local engine", "本機引擎"), ["home.w.calls"] = new("Calls per second", "每秒呼叫"), ["home.w.recent"] = new("Recently visited", "最近瀏覽"),
        ["home.w.health"] = new("Service health", "服務狀態"), ["home.w.usage"] = new("Usage, always free", "用量,永遠免費"), ["home.w.happened"] = new("What just happened", "剛剛發生"),
        ["home.running"] = new("Running", "運行中"), ["home.waking"] = new("Waking up", "啟動中"), ["home.stopping"] = new("Stopping", "停止中"), ["home.failed"] = new("Failed", "失敗"), ["home.stoppedState"] = new("Stopped", "已停止"),
        ["home.noAddress"] = new("No address yet", "尚未有位址"), ["home.uptime"] = new("Uptime", "運行時間"), ["home.callsToday"] = new("Calls today", "今日呼叫"), ["home.median"] = new("Median answer", "中位回應"),
        ["home.errorsToday"] = new("Errors today", "今日錯誤"), ["home.storage"] = new("Storage in data folder", "資料夾儲存量"), ["home.free"] = new("Free: runs on this computer", "免費:在本機運行"),
        ["home.graphic"] = new("The engine and its services", "引擎和它的服務"), ["home.nowWord"] = new("now", "現在"), ["home.nowCalls"] = new("{0} now", "現時 {0}"),
        ["home.ready"] = new("Ready", "就緒"), ["home.nReady"] = new("{0} ready", "{0} 項就緒"), ["home.noRecent"] = new("Services you open appear here.", "你開啟過的服務會顯示在這裡。"),
        ["home.allRequests"] = new("All requests", "所有請求"),
        ["home.stopped"] = new("The engine is stopped. Start it to see live data.", "引擎已停止。啟動後即可看到即時資料。"),
        ["home.none"] = new("No requests yet. Point an SDK or the command line at the local endpoint.", "暫時沒有請求。請把 SDK 或命令列指向本機端點。"),
        ["home.customize"] = new("Customise", "自訂"), ["home.done"] = new("Done", "完成"), ["home.add"] = new("Add widgets", "加入小工具"), ["home.reset"] = new("Reset layout", "重設版面"),
        ["home.empty"] = new("No widgets are shown. Use Add widgets to bring some back.", "沒有顯示任何小工具。請用「加入小工具」加回來。"), ["home.allShown"] = new("Every widget is already shown", "所有小工具已顯示"),
        ["home.moveEarlier"] = new("Move {0} earlier", "把 {0} 前移"), ["home.moveLater"] = new("Move {0} later", "把 {0} 後移"), ["home.remove"] = new("Remove {0}", "移除 {0}"),
    };
}
