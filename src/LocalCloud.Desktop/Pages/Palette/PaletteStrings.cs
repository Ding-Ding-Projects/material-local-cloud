using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Palette;

internal static class PaletteStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["palette.page"] = new("Command palette", "指令面板", "Command palette (do anything from the keyboard)"),
        ["palette.help"] = new("Find any page, setting, command or service by typing a few letters. Press the shortcut anywhere to open it.", "輸入幾個字母就能找到任何頁面、設定、指令或服務。在任何地方按快速鍵即可開啟。"),
        ["palette.title"] = new("Command palette", "指令面板"),
        ["palette.placeholder"] = new("Type to find a page, setting or command", "輸入以尋找頁面、設定或指令"),
        ["palette.hint"] = new("Arrow keys choose, Enter runs, Escape closes. The .* switch searches with a regular expression.", "方向鍵選擇,Enter 執行,Escape 關閉。.* 開關可用正規表示式搜尋。"),
        ["palette.empty"] = new("Nothing matches.", "沒有符合的項目。"),
        ["palette.go"] = new("Go to {0}", "前往 {0}"),
        ["palette.open"] = new("Open the command palette", "開啟指令面板"),
        ["palette.theme"] = new("Switch light and dark theme", "切換淺色與深色主題"),
        ["palette.language"] = new("Cycle the language", "切換語言"),
        ["palette.motion"] = new("Toggle reduced motion", "切換減少動態"),
        ["palette.toasts"] = new("Toggle toasts", "切換彈出提示"),
        ["palette.teleport"] = new("Jump to the service", "跳到該服務"),
        ["palette.group.page"] = new("Page", "頁面"), ["palette.group.setting"] = new("Setting", "設定"), ["palette.group.command"] = new("Command", "指令"), ["palette.group.resource"] = new("Service", "服務"),
        ["palette.open.now"] = new("Open the palette", "開啟面板"),
        ["palette.limit"] = new("Results shown", "顯示結果數"),
        ["palette.limit.help"] = new("How many matches the palette lists at most. Between 5 and 40.", "面板最多列出多少個結果。範圍 5 至 40。"),
        ["palette.shortcuts"] = new("Keyboard shortcuts", "鍵盤快速鍵"),
        ["palette.shortcuts.help"] = new("Type a shortcut such as Ctrl+Shift+K for any command, or clear it to remove the shortcut. A shortcut already used elsewhere is refused.", "為任何指令輸入快速鍵,例如 Ctrl+Shift+K;清空則移除。已被使用的快速鍵會被拒絕。"),
        ["palette.search"] = new("Search commands", "搜尋指令"),
        ["palette.keyBad"] = new("Not a valid shortcut. Use a modifier and a key, such as Ctrl+Shift+K.", "快速鍵無效。請使用修飾鍵加按鍵,例如 Ctrl+Shift+K。"),
        ["palette.keyConflict"] = new("Already used by {0}.", "已被「{0}」使用。"),
        ["palette.keySaved"] = new("Shortcut saved.", "快速鍵已儲存。"),
        ["palette.resetKeys"] = new("Reset shortcuts and recents", "重設快速鍵與最近使用"),
        ["palette.resetDone"] = new("Palette settings were reset.", "面板設定已重設。"),
        ["palette.recents"] = new("Recently used", "最近使用"),
        ["palette.noRecents"] = new("Nothing used yet.", "尚未使用任何項目。"),
    };
}
