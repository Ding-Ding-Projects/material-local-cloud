using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.SupportDesk;

internal static class SupportDeskStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["support.page"] = new("Support Tickets", "支援服務單", "Support Tickets (the Department of Forgotten Things)"),
        ["support.help"] = new("Locked out? File a ticket. The desk will log it, then show the only thing that works: the folder to delete yourself.", "被鎖在外面?開一張服務單。服務台會記錄,然後指出唯一有用的方法:自己刪除的資料夾。"),
        ["support.disclosure"] = new("Nothing is sent anywhere. A ticket exists only on this computer, no network request is made, no data is collected, and nobody is reading it.", "沒有任何東西會被傳送出去。服務單只存在於這台電腦,不會發出網絡請求、不收集任何資料,也沒有人會閱讀。"),
        ["support.severityNote"] = new("Severity is written down and then treated exactly like every other severity.", "嚴重程度會被記下,然後與其他嚴重程度一視同仁。"),
        ["support.forgot"] = new("Forgotten your password? Support Tickets", "忘記密碼?支援服務單"),
        ["support.new"] = new("New ticket", "新服務單"), ["support.category"] = new("Category", "類別"), ["support.severity"] = new("Severity", "嚴重程度"),
        ["support.cat.ForgotPin"] = new("Forgot my PIN", "忘記 PIN"), ["support.cat.ForgotPassword"] = new("Forgot my password", "忘記密碼"), ["support.cat.LostAuthenticator"] = new("Lost my authenticator", "遺失驗證碼應用程式"),
        ["support.cat.LostRecoveryCodes"] = new("Lost my recovery codes", "遺失復原碼"), ["support.cat.SomethingElse"] = new("Something else", "其他"),
        ["support.sev.Low"] = new("Low", "低"), ["support.sev.Medium"] = new("Medium", "中"), ["support.sev.High"] = new("High", "高"), ["support.sev.Critical"] = new("Critical", "緊急"),
        ["support.st.Open"] = new("New", "新建"), ["support.st.Acknowledged"] = new("Acknowledged", "已確認"), ["support.st.Investigating"] = new("Investigating", "調查中"), ["support.st.Resolved"] = new("Resolved", "已解決"),
        ["support.description"] = new("What happened (optional)", "發生了什麼(選填)"), ["support.create"] = new("File ticket", "提交服務單"),
        ["support.created"] = new("Ticket {0} was filed on this computer.", "服務單 {0} 已在這台電腦建立。"),
        ["support.advance"] = new("Advance", "推進"), ["support.resolveNow"] = new("Resolve now", "立即解決"),
        ["support.openFolder"] = new("Open the application-data folder", "開啟應用程式資料資料夾"), ["support.folder"] = new("Folder: {0}", "資料夾:{0}"),
        ["support.copyPath"] = new("Copy path", "複製路徑"), ["support.opened"] = new("The folder was opened in your file manager. Delete it yourself there; the app never deletes it.", "資料夾已在檔案總管開啟。請在那裡自行刪除;應用程式永遠不會代你刪除。"),
        ["support.openFail"] = new("The file manager could not be started. Open this path yourself: {0}", "無法啟動檔案總管。請自行開啟這個路徑:{0}"),
        ["support.search"] = new("Search tickets", "搜尋服務單"), ["support.export"] = new("Export tickets", "匯出服務單"), ["support.exported"] = new("Tickets were exported to {0}.", "服務單已匯出至 {0}。"),
        ["support.remove"] = new("Remove selected", "移除所選"), ["support.empty"] = new("No tickets.", "沒有服務單。"), ["support.count"] = new("{0} tickets", "{0} 張服務單"),
        ["support.cmd"] = new("Support Tickets", "支援服務單"),
        ["support.msg.first-response"] = new("Your ticket has been logged on this computer. Please do not wait for a reply: no person will write one.", "你的服務單已記錄在這台電腦。請不要等待回覆:不會有人回覆。"),
        ["support.msg.investigating"] = new("The desk has read the manual once. The manual says the only way back in is to delete the app's data folder yourself.", "服務台把手冊讀過一遍。手冊說,唯一的方法是自己刪除應用程式的資料資料夾。"),
        ["support.msg.resolution"] = new("Resolution: open the data folder below and delete it in your file manager. The app never deletes it for you.", "解決方法:開啟下方的資料資料夾,並在檔案總管自行刪除。應用程式永遠不會代你刪除。"),
        ["support.lead.first-response"] = new("Thank you for contacting the Department of Forgotten Things.", "多謝聯絡遺忘事務部。"),
        ["support.lead.investigating"] = new("Our specialists have convened (it was one specialist, and it was the app).", "我們的專家已開會(其實只有一位專家,就是這個應用程式)。"),
        ["support.lead.resolution"] = new("Case closed with great ceremony.", "個案隆重結案。"),
    };
}
