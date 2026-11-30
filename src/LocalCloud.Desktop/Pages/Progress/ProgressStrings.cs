using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Progress;

internal static class ProgressStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ops.page"] = new("Operations", "操作進度", "Operations (watch the thing being done)"),
        ["ops.help"] = new("Long operations show real progress where you started them, cannot be started twice, can be cancelled and can be resumed after the app closes. When one breaks, recovery is right beside it.", "長時間操作會在你開始的地方顯示真實進度,不會被重複啟動,可以取消,而且在應用程式關閉後可以繼續。出錯時,復原選項就在旁邊。"),
        ["ops.cmd"] = new("Open operations", "開啟操作進度"),
        ["ops.status.Running"] = new("Running", "進行中"), ["ops.status.Done"] = new("Done", "完成"), ["ops.status.Failed"] = new("Failed", "失敗"), ["ops.status.Cancelled"] = new("Cancelled", "已取消"),
        ["ops.cancel"] = new("Cancel", "取消"), ["ops.output"] = new("Output", "輸出"),
        ["ops.verify"] = new("Verify the profile folder", "驗證設定檔資料夾"), ["ops.verify.help"] = new("Reads every file in the profile folder and computes its hash, showing each one. A real operation for trying progress, cancel, resume and recovery.", "讀取設定檔資料夾內每個檔案並計算雜湊,逐一顯示。這是用來試用進度、取消、繼續和復原的真實操作。"),
        ["ops.verify.git"] = new("Also check the version history files (slower)", "同時檢查版本記錄檔案(較慢)"),
        ["ops.verify.git.help"] = new("Declining leaves the version history files unchecked. The settings files are still verified.", "不選取的話,版本記錄檔案不會被檢查。設定檔仍會被驗證。"),
        ["ops.start"] = new("Start", "開始"), ["ops.running"] = new("Already running. It cannot be started again until it ends.", "正在進行。結束前不能重複啟動。"),
        ["ops.fail"] = new("Run a check that fails on purpose", "執行一個故意失敗的檢查"), ["ops.fail.help"] = new("Stops itself with an error so you can see the recovery surface. It changes nothing.", "會自己以錯誤停止,讓你看到復原介面。不會改變任何東西。"),
        ["ops.current"] = new("Current and recent", "目前和最近"), ["ops.none"] = new("Nothing has run yet.", "尚未執行任何操作。"),
        ["ops.interrupted"] = new("Unfinished from last time", "上次未完成"), ["ops.resume"] = new("Resume from step {0}", "由第 {0} 步繼續"), ["ops.discard"] = new("Discard", "捨棄"),
        ["ops.recovery"] = new("When it breaks", "出錯時"), ["ops.recovery.what"] = new("{0} stopped: {1}", "{0} 已停止:{1}"),
        ["ops.recovery.retry"] = new("Try again", "再試一次"), ["ops.recovery.handoff"] = new("Copy a hand-off for a coding assistant", "複製給程式助手的交接內容"),
        ["ops.recovery.copied"] = new("Hand-off copied. It names this situation and forbids remedies that lose work.", "已複製交接內容。內容說明了這個情況,並禁止會丟失成果的補救方式。"),
        ["ops.recovery.never"] = new("The hand-off tells the assistant never to use: {0}.", "交接內容會告訴助手絕不可使用:{0}。"),
        ["ops.recovery.none"] = new("Nothing has failed.", "沒有失敗的操作。"),
        ["ops.progress"] = new("{0}% · {1} lines of output", "{0}% · {1} 行輸出"),
    };
}
