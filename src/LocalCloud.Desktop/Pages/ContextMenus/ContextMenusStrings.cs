using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.ContextMenus;

internal static class ContextMenusStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ctx.page"] = new("Context menus", "右鍵選單", "Context menus (right-click everything)"),
        ["ctx.help"] = new("Right-click or press Shift+F10 on anything for the actions that fit it. Shortcuts are shown beside each line.", "在任何項目上按右鍵或 Shift+F10,即可看到適用的操作。每一行旁邊會顯示快速鍵。"),
        ["ctx.on"] = new("Context menus everywhere", "全面啟用右鍵選單"),
        ["ctx.on.help"] = new("When off, right-click does nothing special and the Windows default applies.", "關閉後,按右鍵不會出現這些選單,改用 Windows 預設行為。"),
        ["ctx.try"] = new("Try it here", "在這裡試試"),
        ["ctx.try.text"] = new("Right-click this text, or the box below.", "請在這段文字或下方的輸入框按右鍵。"),
        ["ctx.try.box"] = new("Type something, select it and right-click", "輸入一些文字,選取後按右鍵"),
        ["ctx.cut"] = new("Cut", "剪下"), ["ctx.copy"] = new("Copy", "複製"), ["ctx.paste"] = new("Paste", "貼上"), ["ctx.selectAll"] = new("Select all", "全選"),
        ["ctx.copyText"] = new("Copy text", "複製文字"), ["ctx.copyName"] = new("Copy name", "複製名稱"), ["ctx.whatIs"] = new("What is this?", "這是什麼?"),
        ["ctx.palette"] = new("Open the command palette", "開啟指令面板"), ["ctx.notifications"] = new("Open the notification centre", "開啟通知中心"),
        ["ctx.lines"] = new("Lines every menu can show", "每個選單可顯示的項目"),
        ["ctx.reset"] = new("Reset context menus", "重設右鍵選單"), ["ctx.resetDone"] = new("Context menus were reset.", "右鍵選單已重設。"),
    };
}
