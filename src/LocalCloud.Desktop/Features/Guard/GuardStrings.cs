using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Guard;

internal static class GuardStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["guard.title"] = new("Guard", "守護", "Guard (the bouncer for your work)"),
        ["guard.help"] = new("Keeps your work safe if the app closes or crashes, and keeps the engine running.", "App 閂咗或者閃退時保住你嘅工作,同埋令引擎繼續運行。"),
        ["guard.on"] = new("Guard is on", "守護已開啟"), ["guard.off"] = new("Guard is off", "守護已關閉"),
        ["guard.enable"] = new("Watch the app and the engine", "監察 App 同引擎"),
        ["guard.background"] = new("Keep the engine running after the app closes", "App 閂咗之後保持引擎運行"),
        ["guard.limits"] = new("Restart limits", "重啟上限"),
        ["guard.appLimit"] = new("App restarts in 10 minutes", "10 分鐘內 App 重啟次數"),
        ["guard.engineLimit"] = new("Engine restarts in 10 minutes", "10 分鐘內引擎重啟次數"),
        ["guard.limitHelp"] = new("After the limit, nothing is restarted automatically and the Guard tells you why.", "去到上限就唔再自動重啟,守護會話你知原因。"),
        ["guard.closeChoice"] = new("When work is running and the app closes", "有工作進行時閂 App"),
        ["guard.choice.ask"] = new("Ask me", "問我"), ["guard.choice.keep"] = new("Keep running", "繼續運行"), ["guard.choice.stop"] = new("Stop safely", "安全停止"),
        ["guard.incidents"] = new("Recent incidents", "最近事件"),
        ["guard.none"] = new("Nothing has gone wrong. Good.", "冇出過事,好。"),
        ["guard.export"] = new("Export incidents", "匯出事件"), ["guard.exported"] = new("Incidents copied to the clipboard.", "事件已複製到剪貼簿。"),
        ["guard.exportNote"] = new("Reports hold the error type, a stack and the version only. No messages, data or request bodies.", "報告只包含錯誤類型、堆疊同版本,冇訊息、資料或請求內容。"),
        ["guard.checks"] = new("Checks build only", "只限檢查版"),
        ["guard.test.handled"] = new("Raise a handled error", "引發一個已處理錯誤"),
        ["guard.test.crash"] = new("Crash the app on purpose", "故意令 App 閃退"),
        ["guard.test.hang"] = new("Freeze the window for 25 seconds", "令視窗凍結 25 秒"),
        ["guard.notStarted"] = new("The guard is not started in a check or probe run. Open the app normally to watch for crashes.", "檢查或探測模式唔會啟動守護。正常開啟應用程式先會監察閃退。"),
        ["guard.unavailable"] = new("The guard file is missing from this installation, so crashes are not watched.", "此安裝缺少守護檔案,所以唔會監察閃退。"),

        ["guard.close.title"] = new("Work is still running", "仍有工作進行中"),
        ["guard.close.body"] = new("{0} running, {1} unsaved. What should happen to it?", "有 {0} 項進行中、{1} 項未儲存。點處理?"),
        ["guard.close.keep"] = new("Keep running in the background", "留喺背景繼續運行"),
        ["guard.close.stop"] = new("Stop everything safely", "安全停止所有工作"),
        ["guard.close.cancel"] = new("Cancel", "取消"),
        ["guard.close.remember"] = new("Remember my choice", "記住我嘅選擇"),

        ["guard.recovered.title"] = new("Your session was restored", "已還原你嘅工作階段"),
        ["guard.recovered.crash"] = new("The app stopped unexpectedly. Your tabs, layout and drafts were restored from the last save.", "App 意外停咗。已根據最後一次儲存還原你嘅分頁、版面同草稿。"),
        ["guard.recovered.unclean"] = new("The last session did not close normally. Your tabs, layout and drafts were restored.", "上一次未能正常結束。已還原你嘅分頁、版面同草稿。"),
        ["guard.recovered.limit"] = new("The app stopped several times in a row, so it was not restarted automatically. Open the Guard page to see what happened.", "App 連續停咗幾次,所以冇自動重開。請去「守護」頁睇發生乜事。"),
        ["guard.details"] = new("Show details", "睇詳情"), ["guard.dismiss"] = new("Close", "關閉"),
        ["guard.handled.title"] = new("Something went wrong", "出咗啲問題"),
        ["guard.handled.body"] = new("A step failed, but the app is still safe to use. Your drafts were saved first.", "其中一步失敗,但 App 仍然安全可用。草稿已先行儲存。"),
        ["guard.handled.copy"] = new("Copy report", "複製報告"),
        ["guard.status"] = new("Guard", "守護"),
        ["guard.cmd.open"] = new("Open Guard", "開啟守護"),
        ["guard.incident.app-crash"] = new("App crashed, restarted", "App 閃退,已重啟"), ["guard.incident.app-closed"] = new("App closed on purpose", "App 已正常關閉"),
        ["guard.incident.hang"] = new("App stopped answering", "App 冇回應"), ["guard.incident.hang-cleared"] = new("App answered again", "App 已回應"),
        ["guard.incident.hang-ended"] = new("App ended by you", "App 已由你結束"),
        ["guard.incident.restart-limit"] = new("App restart limit reached", "App 重啟已達上限"),
        ["guard.incident.engine-crash"] = new("Engine crashed", "引擎閃退"), ["guard.incident.engine-restarted"] = new("Engine restarted", "引擎已重啟"),
        ["guard.incident.engine-stopped"] = new("Engine stopped on purpose", "引擎已正常停止"),
        ["guard.incident.engine-restart-limit"] = new("Engine restart limit reached", "引擎重啟已達上限"),
        ["guard.incident.handled-exception"] = new("Handled error", "已處理錯誤"),
    };
}
