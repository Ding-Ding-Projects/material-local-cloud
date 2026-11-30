using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Notifications;

internal static class NotificationsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["notif.page"] = new("Notification centre", "通知中心", "Notification centre (the shouting corner)"),
        ["notif.help"] = new("Every notice is kept here. Toasts only interrupt when you allow it, and quiet hours keep them away at night.", "所有通知都會保留在這裡。只有你允許時才會彈出提示,夜間靜音時段不會打擾你。"),
        ["notif.region"] = new("Notifications", "通知"),
        ["notif.dismiss"] = new("Dismiss notification", "關閉通知"),
        ["notif.kind.info"] = new("Information", "資訊"), ["notif.kind.good"] = new("Success", "成功"), ["notif.kind.warn"] = new("Warning", "警告"), ["notif.kind.bad"] = new("Error", "錯誤"),
        ["notif.filter"] = new("Show", "顯示"),
        ["notif.unreadOnly"] = new("Unread only", "只看未讀"),
        ["notif.search"] = new("Search notifications", "搜尋通知"),
        ["notif.markAll"] = new("Mark all read", "全部標為已讀"), ["notif.clear"] = new("Clear history", "清除記錄"),
        ["notif.markOne"] = new("Mark read", "標為已讀"), ["notif.remove"] = new("Delete", "刪除"),
        ["notif.empty"] = new("No notifications match.", "沒有符合的通知。"),
        ["notif.unread"] = new("{0} unread", "{0} 則未讀"),
        ["notif.count"] = new("{0} notifications", "{0} 則通知"),
        ["notif.test"] = new("Send a test notification", "發送測試通知"),
        ["notif.testText"] = new("This is a test notification.", "這是一則測試通知。"),
        ["notif.settings"] = new("Delivery", "傳送方式"),
        ["notif.toasts"] = new("Show toasts", "顯示彈出提示"),
        ["notif.toasts.help"] = new("Toasts appear at the bottom and never take focus. Turn them off to read notices only here.", "彈出提示出現在底部,不會搶走焦點。關閉後只在這裡查看通知。"),
        ["notif.seconds"] = new("Toast time in seconds", "提示顯示秒數"),
        ["notif.seconds.help"] = new("How long an information toast stays. Errors stay until you dismiss them. Between 2 and 60.", "資訊提示停留多久。錯誤會一直顯示直到你關閉。範圍 2 至 60。"),
        ["notif.quiet"] = new("Quiet hours", "靜音時段"),
        ["notif.quiet.help"] = new("During quiet hours notices are still recorded, but toasts stay hidden.", "靜音時段內通知仍會記錄,但不會彈出提示。"),
        ["notif.quietStart"] = new("Quiet from (24-hour, for example 22:00)", "靜音開始(24 小時制,例如 22:00)"),
        ["notif.quietStart.help"] = new("The time quiet hours begin. The window may cross midnight.", "靜音開始時間,可以跨越午夜。"),
        ["notif.quietEnd"] = new("Quiet until (for example 07:00)", "靜音結束(例如 07:00)"),
        ["notif.quietEnd.help"] = new("The time quiet hours end.", "靜音結束時間。"),
        ["notif.quietErrors"] = new("Let errors break through", "錯誤可突破靜音"),
        ["notif.quietErrors.help"] = new("When on, an error toast still appears during quiet hours so a failure is never missed.", "開啟後,即使在靜音時段,錯誤提示仍會出現,不會錯過失敗。"),
        ["notif.quietNow"] = new("Quiet hours are active now.", "目前正處於靜音時段。"),
        ["notif.timeBad"] = new("Use a time such as 22:00.", "請輸入時間,例如 22:00。"),
        ["notif.capacity"] = new("History size", "記錄上限"),
        ["notif.capacity.help"] = new("How many notices to keep. Older ones are removed first. Between 20 and 2000.", "最多保留多少則通知,舊的先刪除。範圍 20 至 2000。"),
        ["notif.reset"] = new("Reset notification settings", "重設通知設定"),
        ["notif.resetDone"] = new("Notification settings were reset.", "通知設定已重設。"),
    };
}
