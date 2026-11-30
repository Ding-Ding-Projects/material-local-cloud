using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Requests;

internal static class RequestsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["req.title"] = new("Requests", "請求"),
        ["req.help"] = new("Every call the engine handled, newest first. Bodies and credentials are never kept.", "引擎處理過的每個呼叫,最新在前。不會保存內容和憑證。"),
        ["req.filter"] = new("Filter requests", "篩選請求"),
        ["req.empty"] = new("No requests match.", "沒有符合的請求。"),
        ["req.time"] = new("Time", "時間"), ["req.service"] = new("Service", "服務"), ["req.operation"] = new("Operation", "操作"),
        ["req.status"] = new("Status", "狀態"), ["req.ms"] = new("Duration", "時長"), ["req.principal"] = new("Principal", "身分"),
        ["req.refresh"] = new("Refresh", "重新整理"), ["req.count"] = new("{0} requests", "{0} 個請求"),
        ["req.error"] = new("Error code", "錯誤代碼"), ["req.auth"] = new("Authorization", "授權"),
        ["req.stopped"] = new("Start the engine to see requests.", "請先啟動引擎以查看請求。"),
    };
}
