using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.DataFolders;

internal static class DataFoldersStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["folder.page"] = new("Data folders", "資料夾位置", "Data folders (where your stuff lives)"),
        ["folder.help"] = new("Choose where the profile folder and the save folder live. Nothing moves until the new place passes every check, and the old folder stays until the copy is verified.", "選擇設定檔資料夾和儲存資料夾的位置。新位置通過所有檢查前不會搬動任何東西,舊資料夾會保留到複本驗證完成。"),
        ["folder.profile"] = new("Profile folder", "設定檔資料夾"), ["folder.save"] = new("Save folder", "儲存資料夾"),
        ["folder.profile.help"] = new("Holds your settings and the version history. It is a local repository, so every settled change has a revision.", "存放你的設定和版本記錄。這是本機儲存庫,每次穩定變更都有修訂版。"),
        ["folder.save.help"] = new("Where files you export or save are kept by default.", "預設存放你匯出或儲存的檔案。"),
        ["folder.current"] = new("Current: {0}", "目前:{0}"), ["folder.default"] = new("Default: {0}", "預設:{0}"),
        ["folder.browse"] = new("Browse…", "瀏覽…"), ["folder.resetDefault"] = new("Back to default", "還原為預設"),
        ["folder.chosen"] = new("Chosen: {0}", "已選擇:{0}"),
        ["folder.mode"] = new("Existing data", "現有資料"),
        ["folder.mode.move"] = new("Move it", "搬移"), ["folder.mode.copy"] = new("Copy it", "複製"), ["folder.mode.fresh"] = new("Start fresh", "重新開始"),
        ["folder.mode.help"] = new("Move copies everything, verifies each file by hash, then offers to remove the old folder as a separate step. Copy leaves the old folder. Start fresh uses an empty folder.", "搬移會複製全部內容並逐檔以雜湊驗證,之後另外詢問是否移除舊資料夾。複製保留舊資料夾。重新開始則使用空資料夾。"),
        ["folder.apply"] = new("Apply to the chosen folder", "套用至所選資料夾"),
        ["folder.progress"] = new("Copying {0} of {1} files", "正在複製 {0} / {1} 個檔案"),
        ["folder.move.ok"] = new("{0} files ({1} bytes) were copied and every one was verified. The change applies after a restart.", "已複製 {0} 個檔案({1} 位元組)並逐一驗證。變更將於重新啟動後生效。"),
        ["folder.move.failed"] = new("The copy failed, so the old folder is still the live one: {0}", "複製失敗,因此舊資料夾仍然是使用中的:{0}"),
        ["folder.move.verifyFailed"] = new("A copied file did not match ({0}), so the old folder is still the live one.", "有複製的檔案不相符({0}),因此舊資料夾仍然是使用中的。"),
        ["folder.move.cancelled"] = new("Cancelled. The old folder is still the live one.", "已取消。舊資料夾仍然是使用中的。"),
        ["folder.fresh.ok"] = new("The new folder is ready and empty. The change applies after a restart.", "新資料夾已就緒且為空。變更將於重新啟動後生效。"),
        ["folder.history.ok"] = new("The version history was found intact at the new place.", "已確認版本記錄在新位置完整無缺。"),
        ["folder.history.bad"] = new("The version history could not be verified at the new place.", "無法在新位置驗證版本記錄。"),
        ["folder.removeOld"] = new("Remove the old folder", "移除舊資料夾"),
        ["folder.removeOld.help"] = new("Only offered after a verified copy. This deletes {0}.", "只會在驗證複製後提供。這會刪除 {0}。"),
        ["folder.removeOld.done"] = new("The old folder was removed.", "舊資料夾已移除。"), ["folder.removeOld.fail"] = new("The old folder could not be removed completely.", "舊資料夾無法完全移除。"),
        ["folder.restart"] = new("Restart needed", "需要重新啟動"), ["folder.restart.note"] = new("The new place is used from the next start. Nothing is half applied.", "新位置會在下次啟動時使用。不會只套用一半。"),
        ["folder.missing"] = new("The chosen profile folder is not reachable: {0}. Pick it again or go back to the default.", "所選的設定檔資料夾無法存取:{0}。請重新選擇或還原為預設。"),
        ["folder.err.empty"] = new("Choose a folder first.", "請先選擇資料夾。"), ["folder.err.path"] = new("That is not a full folder path.", "這不是完整的資料夾路徑。"),
        ["folder.err.root"] = new("A whole drive cannot be used. Choose a folder on it.", "不能使用整個磁碟機,請選擇其中的資料夾。"),
        ["folder.err.system"] = new("That is inside a system folder ({0}).", "該位置在系統資料夾內({0})。"),
        ["folder.err.install"] = new("That is the install folder or inside it.", "該位置是安裝資料夾或其內部。"),
        ["folder.err.same"] = new("That is the folder already in use.", "該資料夾已經在使用中。"),
        ["folder.err.nestedCurrent"] = new("That is inside the folder in use.", "該位置在使用中的資料夾內。"),
        ["folder.err.other"] = new("The profile and save folders cannot be the same or inside each other.", "設定檔資料夾和儲存資料夾不能相同或互相包含。"),
        ["folder.err.write"] = new("That folder is not writable: {0}", "無法寫入該資料夾:{0}"),
        ["folder.err.space"] = new("There is not enough free space for the data that would move.", "可用空間不足以容納要搬移的資料。"),
        ["folder.size"] = new("Data to move: {0} bytes", "要搬移的資料:{0} 位元組"),
    };
}
