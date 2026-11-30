using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.ExternalEditor;

internal static class ExternalEditorStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ee.title"] = new("External editor", "外部編輯器"),
        ["ee.help"] = new("Send text to your own editor. The text goes into a private temporary file, and every save in the editor comes straight back here.", "將文字交給你自己的編輯器。文字會放進私人暫存檔，編輯器內的每次儲存都會即時傳回此處。", "Let a grown-up editor handle the big edits."),
        ["ee.editor"] = new("Editor", "編輯器"), ["ee.custom"] = new("Custom program", "自訂程式"), ["ee.exe"] = new("Program path", "程式路徑"), ["ee.args"] = new("Arguments", "參數"), ["ee.argsHint"] = new("Use {file} where the file path goes", "在檔案路徑的位置使用 {file}"),
        ["ee.customHelp"] = new("For a custom program give its full path and the arguments, with {file} where the file goes. No shell is used.", "自訂程式請填寫完整路徑和參數，並在檔案位置使用 {file}。不會使用命令列殼層。"),
        ["ee.text"] = new("Text", "文字"), ["ee.open"] = new("Open in editor", "在編輯器中開啟"), ["ee.pull"] = new("Reload from file", "從檔案重新載入"), ["ee.stop"] = new("Stop watching", "停止監看"),
        ["ee.opened"] = new("Opened. Save in the editor to send changes back.", "已開啟。在編輯器內儲存即可傳回變更。"), ["ee.saved"] = new("Changes received at {0}", "已於 {0} 收到變更"), ["ee.pulled"] = new("Reloaded from the file.", "已從檔案重新載入。"),
        ["ee.stopped"] = new("Stopped. The temporary file was removed.", "已停止，暫存檔已移除。"), ["ee.cannot"] = new("Could not open the editor: {0}", "無法開啟編輯器：{0}"),
    };
}
