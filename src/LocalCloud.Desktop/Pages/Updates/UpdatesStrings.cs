using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Updates;

internal static class UpdatesStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["up.title"] = new("Updates", "更新"),
        ["up.help"] = new("Check an update feed, see a build that is coming soon, and see what an install did. The engine stays offline; every network use here is off until you switch it on.", "檢查更新來源、查看即將推出的版本，以及安裝結果。引擎保持離線；此處所有網絡功能預設關閉，須由你開啟。", "Is there a new build yet? Ask politely, and only when you say so."),
        ["up.running"] = new("Running version {0}", "目前版本 {0}"), ["up.feedTitle"] = new("Update feed", "更新來源"), ["up.feed"] = new("Feed address or folder", "來源位址或資料夾"), ["up.feedHint"] = new("A folder or RELEASES file on this computer, or an https address", "本機資料夾或 RELEASES 檔案，或 https 位址"),
        ["up.package"] = new("Package id", "套件識別碼"), ["up.network"] = new("Allow checking an https feed", "允許檢查 https 來源"), ["up.networkNotice"] = new("Checking an https feed contacts the address you typed and nothing else. A local folder or file never uses the network.", "檢查 https 來源只會連接你輸入的位址。本機資料夾或檔案不會使用網絡。"),
        ["up.networkOff"] = new("Network checks are off. Switch on the setting above, or use a local folder.", "網絡檢查已關閉。請開啟上方設定，或使用本機資料夾。"), ["up.check"] = new("Check for updates", "檢查更新"),
        ["up.noFeed"] = new("No feed found there, or it is larger than the limit.", "該處找不到來源，或檔案超出大小限制。"), ["up.available"] = new("Version {0} is available.", "有新版本 {0} 可用。"), ["up.current"] = new("This build ({0}) is up to date.", "此版本（{0}）已是最新。"),
        ["up.failed"] = new("Could not check: {0}", "無法檢查：{0}"), ["up.releases"] = new("Releases in the feed", "來源中的版本"),
        ["up.soonTitle"] = new("Update coming soon", "更新即將推出"), ["up.soon"] = new("Show update coming soon", "顯示更新即將推出"), ["up.soonNotice"] = new("This reads the public build runs of the repository from api.github.com. It is off by default and sends nothing about you.", "此功能會從 api.github.com 讀取儲存庫公開的建置紀錄。預設關閉，不會傳送任何關於你的資料。"),
        ["up.repo"] = new("Repository", "儲存庫"), ["up.workflow"] = new("Workflow file", "工作流程檔案"), ["up.soonRefresh"] = new("Look for a build", "查看建置"), ["up.soonOff"] = new("Switch on the setting above first.", "請先開啟上方設定。"),
        ["up.soonBad"] = new("That repository or workflow name is not valid.", "儲存庫或工作流程名稱無效。"), ["up.soonNone"] = new("No build is running right now.", "目前沒有進行中的建置。"),
        ["up.soonBuild"] = new("Build number {0}, commit {1}", "建置編號 {0}，提交 {1}"), ["up.soonState"] = new("State: {0}", "狀態：{0}"), ["up.soonStarted"] = new("Started {0}, running for {1}", "開始於 {0}，已進行 {1}"),
        ["up.soonEstimate"] = new("Estimated total {0} (the median of recent successful builds, an estimate and not a promise)", "預計總時間 {0}（近期成功建置的中位數，僅為估計）"), ["up.soonNoEstimate"] = new("No estimate: fewer than three earlier successful builds.", "沒有估計：先前成功的建置少於三次。"),
        ["up.previews"] = new("Result screens", "結果畫面"), ["up.previewHelp"] = new("These two buttons only show what the result screens look like. They do not install anything.", "這兩個按鈕只展示結果畫面的外觀，不會安裝任何東西。"),
        ["up.previewOk"] = new("Preview success screen", "預覽成功畫面"), ["up.previewBad"] = new("Preview failure screen", "預覽失敗畫面"), ["up.previewNote"] = new("Preview only: nothing restarts.", "僅為預覽：不會重新啟動。"),
        ["up.success"] = new("Installed", "安裝成功"), ["up.failure"] = new("Installation failed", "安裝失敗"), ["up.what"] = new("Installed", "已安裝"), ["up.where"] = new("Where", "位置"), ["up.exit"] = new("Exit code", "結束代碼"), ["up.took"] = new("Took", "耗時"),
        ["up.command"] = new("Command (secrets hidden)", "指令（已隱藏機密）"), ["up.output"] = new("Last lines of output", "輸出最後幾行"), ["up.masked"] = new("Secrets are hidden by pattern; check before sharing.", "機密依樣式隱藏；分享前請再檢查。"),
        ["up.restart"] = new("Restart now", "立即重新啟動"), ["up.copy"] = new("Copy details", "複製詳情"), ["up.dismiss"] = new("Dismiss", "關閉"),
    };
}
