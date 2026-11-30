using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Adhd;

internal static class AdhdStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["adhd.page"] = new("Attention modes", "專注模式", "Attention modes (fewer things yelling at you)"),
        ["adhd.help"] = new("Five independent modes that change how the window looks and behaves. Each is off until you turn it on. They are interface choices, nothing more.", "五個各自獨立的模式,改變視窗的外觀和行為。預設全部關閉,由你開啟。它們只是介面選項。"),
        ["adhd.focus"] = new("Focus", "專注"),
        ["adhd.focus.help"] = new("Dims everything outside the page you are working on. Nothing is hidden and nothing is blocked: the exit button is always at the top.", "調暗你正在使用的頁面以外的所有地方。不會隱藏或阻擋任何東西,頂部隨時有退出按鈕。"),
        ["adhd.focus.on"] = new("Focus is on", "專注已開啟"), ["adhd.focus.exit"] = new("Exit focus", "退出專注"),
        ["adhd.low"] = new("Low stimulation", "低刺激"),
        ["adhd.low.help"] = new("Turns off animation and sounds and keeps toasts to warnings and errors. It adds to the Windows reduced-motion setting and never overrides it.", "關閉動畫和聲音,彈出提示只保留警告和錯誤。它是 Windows 減少動態設定的補充,不會覆蓋該設定。"),
        ["adhd.time"] = new("Time awareness", "時間意識"),
        ["adhd.time.help"] = new("Shows the time, how long the window has been open and how long since anything changed. It states numbers and never nags.", "顯示時間、視窗已開啟多久,以及多久沒有變動。只陳述數字,不會催促。"),
        ["adhd.time.line"] = new("{0} · open for {1} · no activity for {2}", "{0} · 已開啟 {1} · {2} 沒有活動"),
        ["adhd.one"] = new("One thing at a time", "一次一件事"),
        ["adhd.one.help"] = new("Keeps one next action visible. You choose it, and it stays until you mark it done, even after a restart.", "讓一個下一步行動保持可見。由你決定,在你標示完成前會一直保留,重新啟動後亦然。"),
        ["adhd.one.next"] = new("Next: {0}", "下一步:{0}"), ["adhd.one.done"] = new("Done", "完成"), ["adhd.one.set"] = new("Set", "設定"), ["adhd.one.ask"] = new("What is the one next thing?", "下一件事是什麼?"),
        ["adhd.momentum"] = new("Momentum", "起步提示"),
        ["adhd.momentum.help"] = new("Offers a quiet prompt when the window has had no input for a while. Choosing not now silences it for the period you pick.", "視窗一段時間沒有輸入時,給出安靜的提示。選擇暫時不要,會在你選的期間內不再提示。"),
        ["adhd.momentum.minutes"] = new("Minutes without input before the prompt", "多少分鐘沒有輸入才提示"),
        ["adhd.momentum.minutes.help"] = new("Between 5 and 240 minutes.", "範圍 5 至 240 分鐘。"),
        ["adhd.momentum.line"] = new("Nothing has changed here for {0} minutes.", "這裡已經 {0} 分鐘沒有變動。"),
        ["adhd.momentum.hour"] = new("Not now: 1 hour", "暫時不要:1 小時"), ["adhd.momentum.today"] = new("Not now: today", "暫時不要:今天"), ["adhd.momentum.dismiss"] = new("Dismiss", "關閉"),
        ["adhd.toggle.focus"] = new("Toggle focus", "切換專注"), ["adhd.toggle.low"] = new("Toggle low stimulation", "切換低刺激"), ["adhd.toggle.time"] = new("Toggle time awareness", "切換時間意識"),
        ["adhd.toggle.one"] = new("Toggle one thing at a time", "切換一次一件事"), ["adhd.toggle.momentum"] = new("Toggle momentum", "切換起步提示"),
        ["adhd.hm"] = new("{0} h {1} min", "{0} 小時 {1} 分鐘"), ["adhd.m"] = new("{0} min", "{0} 分鐘"), ["adhd.lt"] = new("under a minute", "不足一分鐘"),
        ["adhd.school"] = new("School mode keeps all five modes available and never turns one on or off for you.", "學校模式會保留全部五個模式,也不會替你開啟或關閉任何一個。"),
        ["adhd.reset"] = new("Turn every mode off", "關閉所有模式"), ["adhd.resetDone"] = new("All attention modes are off.", "所有專注模式已關閉。"),
    };
}
