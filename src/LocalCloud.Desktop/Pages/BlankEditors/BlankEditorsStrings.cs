using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.BlankEditors;

internal static class BlankEditorsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["be.page"] = new("Presets for empty editors", "空白編輯器的預設", "Presets for empty editors (never start from nothing)"),
        ["be.help"] = new("An editor that opens to nothing offers presets. Each one says exactly what it creates and sets, and applying it is one recorded step you can undo.", "打開時空白的編輯器會提供預設。每個預設都清楚說明會建立和設定什麼,套用後是一個有記錄、可復原的步驟。"),
        ["be.presets"] = new("Presets", "預設"), ["be.sets"] = new("Sets:", "會設定:"), ["be.apply"] = new("Apply", "套用"), ["be.applied"] = new("Applied: {0}.", "已套用:{0}。"),
        ["be.undo"] = new("Undo the last preset", "復原上一個預設"), ["be.undone"] = new("The last preset was undone.", "已復原上一個預設。"),
        ["preset.defaults"] = new("Start from the real defaults", "由真正的預設值開始"), ["preset.defaults.desc"] = new("The values the app ships with. This is also what reset does, so the two can never disagree.", "應用程式出廠時的值。重設也是這樣做,所以兩者不會不一致。"),
        ["be.schedules"] = new("Scheduled settings", "定時設定"), ["be.quiet"] = new("Quiet hours", "靜音時段"),
        ["be.sched.night"] = new("Dark at night", "夜間深色"), ["be.sched.night.desc"] = new("One rule: the dark theme from 20:00 to 07:00 every day.", "一條規則:每天 20:00 至 07:00 使用深色主題。"),
        ["be.sched.evening"] = new("Bigger text in the evening", "傍晚較大字體"), ["be.sched.evening.desc"] = new("One rule: font size 16 from 18:00 to 22:00.", "一條規則:18:00 至 22:00 字體大小 16。"),
        ["be.sched.calm"] = new("Calm nights", "寧靜夜晚"), ["be.sched.calm.desc"] = new("One rule: reduced motion from 21:00 to 07:00.", "一條規則:21:00 至 07:00 減少動態。"),
        ["be.quiet.night"] = new("Nights", "夜間"), ["be.quiet.night.desc"] = new("Quiet hours from 22:00 to 07:00; errors still break through.", "22:00 至 07:00 靜音;錯誤仍會突破。"),
        ["be.quiet.work"] = new("Out of office", "下班時間"), ["be.quiet.work.desc"] = new("Quiet hours from 18:00 to 09:00; errors still break through.", "18:00 至 09:00 靜音;錯誤仍會突破。"),
        ["be.quiet.total"] = new("Everything quiet", "全日靜音"), ["be.quiet.total.desc"] = new("Quiet all day, errors included.", "全日靜音,包括錯誤。"),
        ["be.empty"] = new("The editors below open to nothing, so each offers presets.", "以下編輯器打開時是空白的,所以各自提供預設。"),
    };
}
