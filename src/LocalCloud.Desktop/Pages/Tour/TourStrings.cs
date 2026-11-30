using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Tour;

internal static class TourStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["tour.page"] = new("Guided tour", "導覽", "Guided tour (a short walk with a pointer)"),
        ["tour.help"] = new("A short walk through the real controls. Skip any time and pick up where you left off, or replay it from the start.", "帶你走過真正的控制項。隨時可略過,之後可由中斷處繼續,也可從頭重播。"),
        ["tour.cmd.start"] = new("Start or resume the tour", "開始或繼續導覽"), ["tour.cmd.replay"] = new("Replay the tour from the start", "從頭重播導覽"),
        ["tour.offer"] = new("A short guided tour is available. Open Guided tour to start it, or skip it for good.", "有一個簡短導覽。開啟「導覽」即可開始,也可以永遠略過。"),
        ["tour.finished"] = new("That is the tour. You can replay it any time from Guided tour.", "導覽完畢。你隨時可在「導覽」重播。"),
        ["tour.notFound"] = new("That control is not on screen right now, so this step is a plain note.", "該控制項目前不在畫面上,所以這一步只是文字說明。"),
        ["tour.progress"] = new("Step {0} of {1}", "第 {0} / {1} 步"), ["tour.next"] = new("Next", "下一步"), ["tour.finish"] = new("Finish", "完成"), ["tour.back"] = new("Back", "上一步"), ["tour.skip"] = new("Skip tour", "略過導覽"),
        ["tour.start"] = new("Start the tour", "開始導覽"), ["tour.resume"] = new("Resume at step {0}", "由第 {0} 步繼續"), ["tour.replay"] = new("Replay from the start", "從頭重播"),
        ["tour.status.never"] = new("You have not taken the tour yet.", "你還沒有進行導覽。"), ["tour.status.skipped"] = new("You skipped the tour at step {0}.", "你在第 {0} 步略過了導覽。"),
        ["tour.status.done"] = new("You finished the tour.", "你已完成導覽。"), ["tour.status.running"] = new("The tour is running.", "導覽進行中。"),
        ["tour.steps"] = new("The stops", "導覽站點"), ["tour.go"] = new("Show step {0}", "顯示第 {0} 步"),
        ["tour.title.rail"] = new("The rail", "側邊欄"), ["tour.body.rail"] = new("Every page and tool is listed here. Open one to get a tab; closing a tab never deletes anything.", "所有頁面和工具都列在這裡。開啟一個就會有分頁;關閉分頁不會刪除任何東西。"),
        ["tour.title.search"] = new("Search everything", "搜尋一切"), ["tour.body.search"] = new("Find a service, a resource or a setting by typing a few letters. The same box takes a regular expression.", "輸入幾個字母就能找到服務、資源或設定。同一個框也接受正規表示式。"),
        ["tour.title.palette"] = new("The command palette", "指令面板"), ["tour.body.palette"] = new("Press Ctrl+Shift+P anywhere to run any command. Shortcuts are listed beside each command and can be changed.", "在任何地方按 Ctrl+Shift+P 執行任何指令。快速鍵顯示在指令旁,並且可以更改。"),
        ["tour.title.bell"] = new("Notifications", "通知"), ["tour.body.bell"] = new("Every notice is kept in the notification centre. Toasts never take focus and quiet hours keep them away at night.", "所有通知都保留在通知中心。彈出提示不會搶走焦點,靜音時段會在夜間避開它們。"),
        ["tour.title.settings"] = new("Settings", "設定"), ["tour.body.settings"] = new("Language, theme, motion and personal wording live here. Every setting explains itself and can be reset.", "語言、主題、動態和個人用語在這裡。每個設定都有說明,也可以重設。"),
        ["tour.title.context"] = new("Right-click anything", "任何地方按右鍵"), ["tour.body.context"] = new("Every element has a context menu with the actions that fit it and the shortcuts beside them.", "每個項目都有右鍵選單,列出適用的操作和快速鍵。"),
        ["tour.title.locks"] = new("Toy locks", "玩具鎖"), ["tour.body.locks"] = new("Lock any tab or control with a PIN, password or authenticator code. It is just for fun, never security.", "用 PIN、密碼或驗證碼鎖住任何分頁或控制項。只是好玩,不是保安。"),
        ["tour.title.modes"] = new("Attention modes", "專注模式"), ["tour.body.modes"] = new("Five independent modes: focus, low stimulation, time awareness, one thing at a time and momentum. All off until you turn them on.", "五個獨立模式:專注、低刺激、時間意識、一次一件事和起步提示。你開啟前全部關閉。"),
        ["tour.title.authenticator"] = new("The authenticator", "驗證碼"), ["tour.body.authenticator"] = new("One-time codes for your accounts, kept only on this computer. Add them by link, picture or camera.", "你各個帳戶的一次性驗證碼,只保存在這台電腦。可用連結、圖片或相機新增。"),
        ["tour.title.history"] = new("Version history", "版本記錄"), ["tour.body.history"] = new("Every settled change to your settings is a revision you can restore from. Restoring never erases the past.", "你的設定每次穩定變更都是一個可還原的修訂版。還原不會抹去過去。"),
        ["tour.reset"] = new("Forget tour progress", "清除導覽進度"), ["tour.resetDone"] = new("Tour progress was cleared.", "導覽進度已清除。"),
    };
}
