using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Extensions;

internal static class ExtensionsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ext.page"] = new("Extensions", "擴充功能", "Extensions (guests, strictly supervised)"),
        ["ext.help"] = new("An extension is a separate program that talks to this app over standard input and output. Every extension is off until you enable it, and it can only do what you allow.", "擴充功能是獨立程式,透過標準輸入和輸出與本應用程式溝通。每個擴充功能在你啟用前都是關閉的,而且只能做你允許的事。"),
        ["ext.installed"] = new("Installed", "已安裝"), ["ext.none"] = new("No extensions installed.", "尚未安裝擴充功能。"), ["ext.count"] = new("{0} extensions", "{0} 個擴充功能"),
        ["ext.install"] = new("Install from a folder…", "由資料夾安裝…"), ["ext.openFolder"] = new("Open the extensions folder", "開啟擴充功能資料夾"),
        ["ext.installed.ok"] = new("Installed {0}. It is off until you enable it.", "已安裝 {0}。啟用前保持關閉。"),
        ["ext.err.missing"] = new("That folder has no extension.json.", "該資料夾沒有 extension.json。"), ["ext.err.too-large"] = new("The manifest is too large.", "清單檔太大。"),
        ["ext.err.json"] = new("The manifest is not valid JSON.", "清單檔不是有效的 JSON。"), ["ext.err.not-object"] = new("The manifest must be one JSON object.", "清單檔必須是一個 JSON 物件。"),
        ["ext.err.id"] = new("The id must be lowercase letters, digits, dots, dashes or underscores, 2 to 49 characters.", "識別碼必須是小寫字母、數字、點、連字號或底線,2 至 49 個字元。"),
        ["ext.err.name"] = new("The name must be 1 to 60 characters.", "名稱必須是 1 至 60 個字元。"), ["ext.err.version"] = new("The version must look like 1.0.0.", "版本必須像 1.0.0。"),
        ["ext.err.description"] = new("The description is too long.", "說明太長。"), ["ext.err.entry"] = new("The entry must be a file inside the extension's own folder.", "進入點必須是擴充功能自己資料夾內的檔案。"),
        ["ext.err.entry-missing"] = new("The entry file is not in the folder.", "資料夾內找不到進入點檔案。"), ["ext.err.args"] = new("The arguments are not valid.", "參數無效。"),
        ["ext.err.permissions"] = new("A permission is unknown or repeated.", "有權限不明或重複。"), ["ext.err.unknown-field"] = new("The manifest has a field this app does not know.", "清單檔有本應用程式不認識的欄位。"),
        ["ext.err.exists"] = new("An extension with this id is already installed.", "已安裝相同識別碼的擴充功能。"), ["ext.err.too-big"] = new("The extension is larger than 10 MB or has more than 200 files.", "擴充功能大於 10 MB 或超過 200 個檔案。"),
        ["ext.err.folder.move.failed"] = new("The copy failed.", "複製失敗。"), ["ext.err.folder.move.verifyFailed"] = new("A copied file did not match.", "有複製的檔案不相符。"),
        ["ext.state.Stopped"] = new("Off", "關閉"), ["ext.state.Starting"] = new("Starting", "啟動中"), ["ext.state.Running"] = new("Running", "執行中"), ["ext.state.Exited"] = new("Stopped by itself", "自行停止"), ["ext.state.Failed"] = new("Failed", "失敗"),
        ["ext.enable"] = new("Enable…", "啟用…"), ["ext.disable"] = new("Disable", "停用"), ["ext.remove"] = new("Remove", "移除"), ["ext.restart"] = new("Restart", "重新啟動"),
        ["ext.review"] = new("Enable {0}", "啟用 {0}"), ["ext.review.help"] = new("It asks for the permissions below. Untick any you do not want it to have. It runs as a separate program with its own folder as its working directory and none of this app's environment.", "它要求以下權限。不想給的請取消勾選。它會以獨立程式執行,以自己的資料夾為工作目錄,且不繼承本應用程式的環境變數。"),
        ["ext.review.none"] = new("It asks for no permissions.", "它不要求任何權限。"), ["ext.review.go"] = new("Enable with these permissions", "以這些權限啟用"),
        ["ext.perm.notifications.post"] = new("Show notices in the notification centre", "在通知中心顯示通知"), ["ext.perm.settings.read"] = new("Read settings whose names start with ext.share.", "讀取名稱以 ext.share. 開頭的設定"),
        ["ext.perm.palette.add"] = new("Add commands to the command palette", "在指令面板加入指令"), ["ext.perm.log.write"] = new("Write lines to its own log here", "在此寫入自己的記錄"),
        ["ext.granted"] = new("Allowed: {0}", "已允許:{0}"), ["ext.asks"] = new("Asks for: {0}", "要求:{0}"), ["ext.noperm"] = new("nothing", "沒有"),
        ["ext.log"] = new("Log", "記錄"), ["ext.error"] = new("Last error: {0}", "最後錯誤:{0}"), ["ext.exit"] = new("Exit code {0}", "結束代碼 {0}"),
        ["ext.format"] = new("How to write one", "如何撰寫"),
        ["ext.format.text"] = new("A folder holding extension.json (id, name, version, entry, optional args, permissions) and the entry program. The program reads one JSON-RPC 2.0 message per line from standard input and writes one per line to standard output. The host sends ext.initialize, ext.runCommand and ext.shutdown; the extension may call host.notify, host.getSetting, host.addCommand and host.log, each only with its permission.", "一個資料夾,內有 extension.json(id、name、version、entry、選填的 args、permissions)和進入點程式。程式從標準輸入每行讀一則 JSON-RPC 2.0 訊息,並向標準輸出每行寫一則。主程式會傳送 ext.initialize、ext.runCommand 和 ext.shutdown;擴充功能可以呼叫 host.notify、host.getSetting、host.addCommand 和 host.log,各需對應權限。"),
        ["ext.removeAsk"] = new("Remove {0} and its files?", "移除 {0} 及其檔案?"), ["ext.cancel"] = new("Cancel", "取消"), ["ext.removed"] = new("Extension removed.", "已移除擴充功能。"),
    };
}
