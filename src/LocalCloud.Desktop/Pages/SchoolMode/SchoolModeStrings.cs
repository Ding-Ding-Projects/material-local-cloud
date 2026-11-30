using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.SchoolMode;

internal static class SchoolModeStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["school.page"] = new("School mode", "學校模式", "School mode (homework behaviour)"),
        ["school.title"] = new("{0}", "{0}"),
        ["school.help"] = new("A shared switch for every app on this computer. While it is on the app speaks plain English, personal wording is paused and the Cantonese and wording controls are not shown.", "這台電腦上所有應用程式共用的開關。開啟時,應用程式只用簡單英文,個人用語暫停,也不顯示粵語和用語的控制項。"),
        ["school.state.on"] = new("On", "開啟"), ["school.state.off"] = new("Off", "關閉"),
        ["school.disclosure"] = new("This mode is a lock you set for yourself, not security. Anyone who can delete the shared application-data record can switch it off.", "這個模式是你替自己設的鎖,不是保安措施。任何能刪除共用應用程式資料記錄的人都能把它關掉。"),
        ["school.turnOn"] = new("Turn on", "開啟"), ["school.turnOff"] = new("Turn off", "關閉模式"),
        ["school.on.done"] = new("School mode is on.", "學校模式已開啟。"), ["school.off.done"] = new("School mode is off.", "學校模式已關閉。"),
        ["school.enter"] = new("PIN or password", "PIN 或密碼"),
        ["school.wrong"] = new("That is not right. Free attempts left: {0}.", "不正確。剩餘免費嘗試次數:{0}。"),
        ["school.waiting"] = new("Too many wrong answers. Try again at {0}.", "答錯次數過多。請於 {0} 後再試。"),
        ["school.hello.turnOff"] = new("Verify with Windows Hello", "用 Windows Hello 驗證"),
        ["school.hello.message"] = new("Turn off School mode", "關閉學校模式"),
        ["school.hello.failed"] = new("Windows Hello did not verify you.", "Windows Hello 未能驗證你。"),
        ["school.name"] = new("Name", "名稱"), ["school.name.help"] = new("What this mode is called everywhere. After renaming only the chosen name appears.", "此模式在所有地方的名稱。改名後只會顯示你選的名稱。"),
        ["school.name.save"] = new("Rename", "改名"), ["school.name.saved"] = new("Renamed to {0}.", "已改名為 {0}。"),
        ["school.secret"] = new("PIN or password to turn it off", "關閉所需的 PIN 或密碼"),
        ["school.secret.help"] = new("A PIN of 4 to 12 digits or a password of 6 to 64 characters. Only a salted hash is kept. Without one, anyone can turn the mode off.", "4 至 12 位數字 PIN,或 6 至 64 個字元的密碼。只保存加鹽雜湊。沒有設定時,任何人都能關閉此模式。"),
        ["school.secret.new"] = new("New PIN or password", "新的 PIN 或密碼"), ["school.secret.current"] = new("Current PIN or password", "目前的 PIN 或密碼"),
        ["school.secret.save"] = new("Save secret", "儲存"), ["school.secret.saved"] = new("The PIN or password was saved.", "PIN 或密碼已儲存。"), ["school.secret.currentWrong"] = new("The current PIN or password is not right.", "目前的 PIN 或密碼不正確。"),
        ["school.err.nameEmpty"] = new("Enter a name.", "請輸入名稱。"), ["school.err.nameLong"] = new("The name can be at most 40 characters.", "名稱最多 40 個字元。"), ["school.err.nameControl"] = new("The name cannot contain control characters.", "名稱不可包含控制字元。"),
        ["school.err.secret"] = new("Use a PIN of 4 to 12 digits, or a password of 6 to 64 characters.", "請使用 4 至 12 位數字 PIN,或 6 至 64 個字元的密碼。"),
        ["school.method"] = new("How to turn it off", "關閉方式"), ["school.method.secret"] = new("PIN or password", "PIN 或密碼"), ["school.method.passkey"] = new("Windows Hello", "Windows Hello"),
        ["school.method.help"] = new("Windows Hello needs a fingerprint reader, camera or PIN set up in Windows. If it cannot be used, the PIN or password is asked instead.", "Windows Hello 需要在 Windows 設定指紋、相機或 PIN。如無法使用,會改為詢問 PIN 或密碼。"),
        ["school.hello.available"] = new("Windows Hello is available on this computer.", "此電腦可使用 Windows Hello。"),
        ["school.hello.NoDevice"] = new("This computer has no device that Windows Hello can use.", "此電腦沒有可供 Windows Hello 使用的裝置。"),
        ["school.hello.NotConfigured"] = new("Windows Hello is not set up for this Windows account.", "此 Windows 帳戶尚未設定 Windows Hello。"),
        ["school.hello.DisabledByPolicy"] = new("Windows Hello is turned off by a policy on this computer.", "此電腦的原則已關閉 Windows Hello。"),
        ["school.hello.Busy"] = new("Windows Hello is busy. Try again in a moment.", "Windows Hello 忙碌中,請稍後再試。"),
        ["school.hello.Unsupported"] = new("Windows Hello cannot be used here.", "此處無法使用 Windows Hello。"),
        ["school.schedule"] = new("Schedule", "時間表"),
        ["school.schedule.on"] = new("Turn on by itself during these hours", "在這些時段自動開啟"),
        ["school.schedule.help"] = new("The mode switches on at the start time on the chosen days and off again at the end if the schedule turned it on. It never turns off a mode you switched on yourself.", "在所選日子的開始時間自動開啟;若是由時間表開啟的,結束時自動關閉。不會關閉你自己開啟的模式。"),
        ["school.schedule.start"] = new("From (24-hour)", "開始(24 小時制)"), ["school.schedule.end"] = new("Until (24-hour)", "結束(24 小時制)"),
        ["school.schedule.timeBad"] = new("Use a time such as 08:30.", "請輸入時間,例如 08:30。"),
        ["school.day.0"] = new("Mon", "一"), ["school.day.1"] = new("Tue", "二"), ["school.day.2"] = new("Wed", "三"), ["school.day.3"] = new("Thu", "四"), ["school.day.4"] = new("Fri", "五"), ["school.day.5"] = new("Sat", "六"), ["school.day.6"] = new("Sun", "日"),
        ["school.days"] = new("Days", "日子"),
        ["school.effects"] = new("While it is on", "開啟時"),
        ["school.effects.list"] = new("The language is English with a plain tone. Personal wording is paused. Cantonese, bilingual, funny levels and wording controls are not shown. The unlock ladder starts at the sums.", "語言為英文,語氣平實。個人用語暫停。不顯示粵語、雙語、趣味程度和用語的控制項。解鎖階梯從算術開始。"),
        ["school.reset"] = new("Delete the shared record", "刪除共用記錄"),
        ["school.reset.help"] = new("Removes the name, the secret and the on state for every app. This is the documented way to reset the mode.", "移除所有應用程式的名稱、密碼和開啟狀態。這是重設此模式的正式方法。"),
        ["school.reset.done"] = new("The School mode record was deleted.", "學校模式記錄已刪除。"),
    };
}
