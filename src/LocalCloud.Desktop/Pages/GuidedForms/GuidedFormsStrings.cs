using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.GuidedForms;

internal static class GuidedFormsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["gf.page"] = new("Guided forms", "引導式表單", "Guided forms (forms that know what to type)"),
        ["gf.help"] = new("Forms start with a valid suggestion, check each value as you type and have a clear button on every box. The guide asks one question at a time and uses the very same checks.", "表單一開始就有有效的建議值,輸入時逐項檢查,每個輸入框都有清除按鈕。引導一次問一個問題,並使用完全相同的檢查。"),
        ["gf.example"] = new("Example: a quick-open folder", "示範:快速開啟資料夾"), ["gf.example.note"] = new("This example form really saves a folder to the list below. It shows how guided forms behave; it is not a feature of its own.", "這個示範表單會真的把資料夾儲存到下方清單。它用來示範引導式表單的行為,不是獨立功能。"),
        ["gf.name"] = new("Name", "名稱"), ["gf.name.help"] = new("A short name for the folder, up to 63 characters.", "資料夾的簡短名稱,最多 63 個字元。"),
        ["gf.folder"] = new("Folder", "資料夾"), ["gf.folder.help"] = new("A full path to a folder that already exists. Type it or paste it.", "已存在資料夾的完整路徑。可輸入或貼上。"),
        ["gf.minutes"] = new("Check every (minutes)", "每隔多少分鐘檢查"), ["gf.minutes.help"] = new("How often to look at it, from 1 to 1440 minutes.", "多久查看一次,1 至 1440 分鐘。"),
        ["gf.kind"] = new("Opens in", "開啟方式"), ["gf.kind.help"] = new("Where it opens when you choose it.", "選擇它時在哪裡開啟。"),
        ["gf.saved"] = new("Saved folders", "已儲存的資料夾"), ["gf.none"] = new("None yet.", "尚無。"), ["gf.remove"] = new("Remove", "移除"),
        ["gf.duplicate"] = new("That name is already used.", "該名稱已被使用。"),
        ["form.suggested"] = new("Suggested value", "建議值"), ["form.custom"] = new("Custom", "自訂"), ["form.clear"] = new("Clear", "清除"), ["form.submit"] = new("Save", "儲存"), ["form.wizard"] = new("Guide me", "引導我"),
        ["form.next"] = new("Next", "下一步"), ["form.back"] = new("Back", "上一步"), ["form.cancel"] = new("Cancel", "取消"), ["form.step"] = new("Question {0} of {1}", "第 {0} / {1} 個問題"), ["form.done"] = new("Saved.", "已儲存。"),
        ["form.err.required"] = new("This cannot be empty.", "不可留空。"), ["form.err.tooLong"] = new("That is too long.", "太長了。"), ["form.err.control"] = new("No control characters, please.", "請勿使用控制字元。"),
        ["form.err.number"] = new("Enter a whole number.", "請輸入整數。"), ["form.err.range"] = new("That number is outside the allowed range.", "該數字超出允許範圍。"),
        ["form.err.path"] = new("Enter a full path such as C:\\Users\\you\\Documents.", "請輸入完整路徑,例如 C:\\Users\\you\\Documents。"), ["form.err.missing"] = new("That folder does not exist.", "該資料夾不存在。"), ["form.err.choice"] = new("Pick one of the choices.", "請選擇其中一個選項。"),
    };
}
