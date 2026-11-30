using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Home;

internal static class HomeStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["home.title"] = new("Home", "主頁"),
        ["home.help"] = new("Engine health, live requests and the services that are running.", "引擎狀態、即時請求和運行中的服務。"),
        ["home.services"] = new("Services", "服務"),
        ["home.chart"] = new("Requests, last 60 seconds", "請求,最近 60 秒"),
        ["home.recent"] = new("Recent requests", "最近請求"),
        ["home.stopped"] = new("The engine is stopped. Start it from the title bar to see live data.", "引擎已停止。請從標題列啟動以查看即時資料。"),
        ["home.none"] = new("No requests yet. Point an SDK or the command line at the local endpoint.", "暫時沒有請求。請把 SDK 或命令列指向本機端點。"),
        ["home.perMin"] = new("{0} requests in the last minute", "最近一分鐘 {0} 個請求"),
    };
}
