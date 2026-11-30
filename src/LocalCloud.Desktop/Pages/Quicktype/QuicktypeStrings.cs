using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Quicktype;

internal static class QuicktypeStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["qt.title"] = new("JSON types", "JSON 類型工作室"),
        ["qt.help"] = new("Paste JSON and get matching types for C#, TypeScript, Python, Go, Java, Kotlin, Swift and Rust, or a JSON Schema. Edit the document as a tree.", "貼上 JSON 即可產生 C#、TypeScript、Python、Go、Java、Kotlin、Swift、Rust 類型或 JSON Schema，並可用樹狀方式編輯文件。", "Feed it JSON, get types in nine languages, argue with the tree."),
        ["qt.json"] = new("JSON document", "JSON 文件"), ["qt.tabs"] = new("JSON sections", "JSON 分頁"), ["qt.types"] = new("Types", "類型"), ["qt.tree"] = new("Tree editor", "樹狀編輯器"),
        ["qt.open"] = new("Open file", "開啟檔案"), ["qt.format"] = new("Format", "排版"), ["qt.target"] = new("Target language", "目標語言"), ["qt.root"] = new("Root type name", "根類型名稱"),
        ["qt.output"] = new("Generated code", "產生的程式碼"), ["qt.invalid"] = new("Not valid JSON: {0}", "不是有效的 JSON：{0}"), ["qt.copy"] = new("Copy", "複製"), ["qt.save"] = new("Save file", "儲存檔案"),
        ["qt.value"] = new("Value (JSON)", "值（JSON）"), ["qt.newName"] = new("New property name", "新屬性名稱"), ["qt.set"] = new("Set value", "設定值"), ["qt.add"] = new("Add", "新增"), ["qt.remove"] = new("Remove", "移除"),
        ["qt.treeHelp"] = new("Select a node, edit its value, add a property or item, or remove it. Edits rewrite the document above.", "選取節點後可編輯值、新增屬性或項目，或移除。編輯會改寫上方的文件。"),
    };
}
