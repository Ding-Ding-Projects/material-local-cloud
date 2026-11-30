using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.DisplayName;

internal static class DisplayNameStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["name.page"] = new("App name", "應用程式名稱", "App name (what should it call itself?)"),
        ["name.help"] = new("Change the name this app shows in the title bar and wherever it introduces itself. Only the name you see changes.", "更改本應用程式在標題列和自我介紹處顯示的名稱。只有你看到的名稱會改變。"),
        ["name.input"] = new("Display name", "顯示名稱"), ["name.input.help"] = new("1 to 80 characters, no control characters.", "1 至 80 個字元,不可包含控制字元。"),
        ["name.apply"] = new("Rename", "改名"), ["name.reset"] = new("Back to the shipped name", "還原為出廠名稱"),
        ["name.shipped"] = new("Shipped name: {0}", "出廠名稱:{0}"), ["name.current"] = new("Shown now: {0}", "目前顯示:{0}"),
        ["name.done"] = new("The app is now called {0}.", "應用程式現在叫做 {0}。"), ["name.resetDone"] = new("The shipped name is back.", "已還原為出廠名稱。"),
        ["name.nochange"] = new("That is already the name.", "已經是這個名稱。"),
        ["name.err.length"] = new("Use 1 to 80 characters.", "請使用 1 至 80 個字元。"), ["name.err.control"] = new("The name cannot contain control characters.", "名稱不可包含控制字元。"),
        ["name.unchanged"] = new("What does not change", "不會改變的東西"),
        ["name.unchanged.list"] = new("The data folder, the installer and package ids, the update feed and diagnostics keep the shipped name. Each rename and reset is recorded as one revision in the version history.", "資料資料夾、安裝程式和套件識別、更新來源及診斷資料都沿用出廠名稱。每次改名和還原都會在版本記錄中留下一個修訂版。"),
        ["name.data"] = new("Data folder: {0}", "資料資料夾:{0}"), ["name.diag"] = new("Diagnostics send: {0}", "診斷資料使用:{0}"),
    };
}
