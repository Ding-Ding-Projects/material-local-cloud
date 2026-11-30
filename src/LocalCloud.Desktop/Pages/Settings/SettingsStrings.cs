using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Preferences;

internal static class SettingsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["set.title"] = new("Settings", "設定"),
        ["set.help"] = new("Language, appearance, motion, personal wording and sounds. Changes apply at once and are kept for next time.", "語言、外觀、動態、個人用語和聲音。變更即時生效並會保留。"),
        ["set.language"] = new("Language and tone", "語言與語氣"),
        ["set.lang"] = new("Language", "語言"),
        ["set.funny"] = new("Funny level", "趣味程度"),
        ["set.funny0"] = new("Plain", "正經"), ["set.funny1"] = new("Light", "輕鬆"), ["set.funny2"] = new("Playful", "搞笑"), ["set.funny3"] = new("Silly", "癲"),
        ["set.emoji"] = new("Show emoji", "顯示表情符號"),
        ["set.appearance"] = new("Appearance", "外觀"),
        ["set.theme"] = new("Theme", "主題"), ["set.themeLight"] = new("Light", "淺色"), ["set.themeDark"] = new("Dark", "深色"), ["set.themeSystem"] = new("Follow Windows", "跟隨 Windows"),
        ["set.accent"] = new("Accent colour", "強調色"), ["set.accentHint"] = new("A hex colour such as #6675E8", "十六進位顏色,例如 #6675E8"),
        ["set.accentBad"] = new("Use a hex colour such as #6675E8.", "請輸入十六進位顏色,例如 #6675E8。"),
        ["set.contrast"] = new("High contrast", "高對比"),
        ["set.motion"] = new("Motion", "動態"),
        ["set.motionMaster"] = new("Animations", "動畫"), ["set.reduced"] = new("Reduce motion", "減少動態"),
        ["set.speed"] = new("Global speed", "整體速度"), ["set.duration"] = new("duration in milliseconds", "時長(毫秒)"),
        ["set.motionOn"] = new("On", "開"),
        ["set.motionNote"] = new("Reduced motion always wins: when Windows or this switch asks for it, nothing moves whatever is set below.", "減少動態優先:當 Windows 或此開關要求時,以下設定都不會產生動態。"),
        ["set.wording"] = new("Personal wording", "個人用語"),
        ["set.wordingHelp"] = new("Load a wording file to replace phrases inside every label. It stays on this computer, sealed for your account. You can also drop the file anywhere on the window.", "載入用語檔,取代所有標籤內的詞語。檔案只留在此電腦並為你的帳戶加密。也可以把檔案拖到視窗任何位置。"),
        ["set.wordingOn"] = new("Wording is loaded: {0} entries.", "已載入用語:{0} 項。"), ["set.wordingOff"] = new("No wording file is loaded.", "尚未載入用語檔。"),
        ["set.wordingUpload"] = new("Load wording file", "載入用語檔"), ["set.wordingClear"] = new("Clear wording", "清除用語"),
        ["set.school"] = new("School mode (pauses personal wording)", "學校模式(暫停個人用語)"),
        ["set.feedback"] = new("Feedback and recovery", "回饋與還原"),
        ["set.sounds"] = new("Action sounds", "操作聲音"),
        ["set.reset"] = new("Reset all settings", "重設所有設定"), ["set.resetDone"] = new("Settings were reset.", "設定已重設。"),
        ["motion.page-entry"] = new("Page entry", "頁面進入"), ["motion.list-stagger"] = new("List stagger", "清單依序出現"), ["motion.dialog"] = new("Dialogs", "對話框"),
        ["motion.menu"] = new("Menus", "選單"), ["motion.sheet"] = new("Sheets", "底部面板"), ["motion.toast"] = new("Toasts", "提示訊息"),
        ["motion.tab-change"] = new("Tab changes", "分頁切換"), ["motion.progress"] = new("Progress", "進度"), ["motion.live-pulse"] = new("Live pulses", "即時脈衝"), ["motion.hover-lift"] = new("Hover lift", "懸停浮起"),
        ["motion.card"] = new("Cards", "卡片"), ["motion.cascade"] = new("Menu cascade", "選單逐項展開"), ["motion.split-panel"] = new("Split panel", "分割面板"),
        ["motion.message-bar"] = new("Message bars", "訊息列"), ["motion.tooltip"] = new("Tooltips", "提示框"), ["motion.switch"] = new("Switches", "開關"),
        ["motion.chart"] = new("Charts", "圖表"), ["motion.table-row"] = new("Table rows", "表格列"), ["motion.press"] = new("Press", "按下"),
        ["motion.focus"] = new("Focus", "焦點"), ["motion.engine"] = new("Engine graphic", "引擎圖像"), ["motion.map"] = new("Region map", "區域地圖"), ["motion.takeover"] = new("Success and failure", "成功與失敗全螢幕"),
    };
}
