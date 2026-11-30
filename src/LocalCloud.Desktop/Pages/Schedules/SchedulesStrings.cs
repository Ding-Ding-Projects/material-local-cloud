using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Schedules;

internal static class SchedulesStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["sched.page"] = new("Scheduled settings", "定時設定", "Scheduled settings (the app sets its own alarm)"),
        ["sched.help"] = new("Lend a setting a different value at chosen times. While a rule is active its value shows; your own saved choice comes back when it ends, and a change you make meanwhile wins until the rule ends.", "在指定時間讓某個設定暫用另一個值。規則生效時顯示它的值;規則結束後恢復你自己儲存的選擇,期間你自己做的更改優先,直到規則結束。"),
        ["sched.rules"] = new("Rules", "規則"), ["sched.count"] = new("{0} rules", "{0} 條規則"), ["sched.empty"] = new("No rules yet. Add one below.", "暫時沒有規則。請在下方新增。"),
        ["sched.now"] = new("Applying now", "目前生效"), ["sched.nothing"] = new("No rule is active now.", "目前沒有生效的規則。"),
        ["sched.setting.Language"] = new("Language", "語言"), ["sched.setting.Theme"] = new("Theme", "主題"), ["sched.setting.Density"] = new("Density", "密度"), ["sched.setting.Accent"] = new("Accent colour", "強調色"),
        ["sched.setting.FontSize"] = new("Font size", "字體大小"), ["sched.setting.Motion"] = new("Motion", "動態"), ["sched.setting.DisplayName"] = new("App name", "應用程式名稱"),
        ["sched.value.English"] = new("English", "英文"), ["sched.value.Cantonese"] = new("Cantonese", "廣東話"), ["sched.value.Bilingual"] = new("Bilingual", "雙語"),
        ["sched.value.Dark"] = new("Dark", "深色"), ["sched.value.Light"] = new("Light", "淺色"), ["sched.value.System"] = new("Follow Windows", "跟隨 Windows"),
        ["sched.value.Compact"] = new("Compact", "緊湊"), ["sched.value.Comfortable"] = new("Comfortable", "舒適"), ["sched.value.Spacious"] = new("Spacious", "寬鬆"),
        ["sched.value.Off"] = new("Off", "關閉"), ["sched.value.Reduced"] = new("Reduced", "減少"), ["sched.value.Standard"] = new("Standard", "標準"), ["sched.value.Expressive"] = new("Expressive", "豐富"),
        ["sched.new"] = new("New rule", "新增規則"), ["sched.label"] = new("Label (optional)", "標籤(選填)"), ["sched.setting"] = new("Setting", "設定"), ["sched.valueLabel"] = new("Value", "值"),
        ["sched.valueFree"] = new("Value (hex colour, a size from 12 to 22, or a name)", "值(十六進位顏色、12 至 22 的大小,或名稱)"),
        ["sched.source"] = new("Where the value comes from", "值的來源"), ["sched.source.Local"] = new("Typed here", "在此輸入"), ["sched.source.File"] = new("A local file", "本機檔案"),
        ["sched.source.note"] = new("Network sources (HTTPS and Home Assistant) are not built yet. Local and file rules work.", "網絡來源(HTTPS 和 Home Assistant)尚未建置。本機和檔案規則可用。"),
        ["sched.everyDay"] = new("Every day", "每天"), ["sched.days"] = new("Days", "日子"),
        ["sched.day.0"] = new("Sun", "日"), ["sched.day.1"] = new("Mon", "一"), ["sched.day.2"] = new("Tue", "二"), ["sched.day.3"] = new("Wed", "三"), ["sched.day.4"] = new("Thu", "四"), ["sched.day.5"] = new("Fri", "五"), ["sched.day.6"] = new("Sat", "六"),
        ["sched.start"] = new("From (24-hour, 20:00)", "開始(24 小時制,20:00)"), ["sched.end"] = new("Until (07:00, may pass midnight)", "結束(07:00,可跨越午夜)"),
        ["sched.from"] = new("First date (2026-12-24, optional)", "首日(2026-12-24,選填)"), ["sched.to"] = new("Last date (optional)", "末日(選填)"), ["sched.priority"] = new("Priority (higher wins)", "優先級(高者勝)"),
        ["sched.add"] = new("Add rule", "新增規則"), ["sched.added"] = new("Rule added.", "已新增規則。"), ["sched.delete"] = new("Delete rule", "刪除規則"), ["sched.enabled"] = new("Enabled", "已啟用"),
        ["sched.file"] = new("Schedule file", "時間表檔案"), ["sched.file.help"] = new("A small JSON file with version 1 and the settings to lend. It is read from disk only and validated as a whole.", "一個小型 JSON 檔案,包含版本 1 和要借出的設定。只從磁碟讀取並整體驗證。"),
        ["sched.file.pick"] = new("Choose file…", "選擇檔案…"), ["sched.file.clear"] = new("Forget the file", "取消檔案"), ["sched.file.ok"] = new("The file is valid: {0} settings.", "檔案有效:{0} 項設定。"), ["sched.file.bad"] = new("The file was refused, so nothing is applied from it: {0}", "檔案被拒絕,因此不會套用其內容:{0}"),
        ["sched.file.none"] = new("No file chosen.", "未選擇檔案。"),
        ["sched.err.setting"] = new("The setting is not one that can be scheduled.", "該設定不能定時。"), ["sched.err.value"] = new("The value is not allowed for this setting.", "該值不適用於此設定。"),
        ["sched.err.start"] = new("The start time must look like 08:30.", "開始時間必須像 08:30。"), ["sched.err.end"] = new("The end time must look like 21:00.", "結束時間必須像 21:00。"),
        ["sched.err.days"] = new("Choose at least one weekday.", "請至少選擇一個星期日子。"), ["sched.err.from"] = new("The first date must look like 2026-12-24.", "首日必須像 2026-12-24。"),
        ["sched.err.to"] = new("The last date must look like 2026-12-31.", "末日必須像 2026-12-31。"), ["sched.err.order"] = new("The last date is before the first date.", "末日早於首日。"),
        ["sched.err.other"] = new("This rule is not complete.", "此規則尚未完整。"),
        ["sched.school"] = new("School mode keeps the language in English even when a rule schedules another.", "學校模式會保持英文,即使規則排定其他語言。"),
        ["sched.reset"] = new("Delete every rule", "刪除所有規則"), ["sched.resetDone"] = new("All rules were deleted.", "已刪除所有規則。"),
    };
}
