using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Locks;

internal static class LocksStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["lock.page"] = new("Toy locks", "玩具鎖", "Toy locks (a speed bump with a keyhole)"),
        ["lock.help"] = new("Lock any tab or control with a PIN, a password or an authenticator code. A locked control is really disabled and asks for its own unlock. Every lock is just for fun, never security.", "用 PIN、密碼或驗證碼鎖住任何分頁或控制項。上鎖的控制項真的會停用,並要求各自的解鎖。所有鎖都只是為了好玩,不是保安。"),
        ["lock.disclosure"] = new("This lock is just for fun. It is not security, not encryption and not protection from anyone else who has this computer.", "這個鎖只是好玩,不是保安、不是加密,也不能防止其他能使用這台電腦的人。"),
        ["lock.recovery"] = new("To reset every lock, delete this folder: {0}", "要重設所有鎖,請刪除這個資料夾:{0}"),
        ["lock.policy.None"] = new("Confirm only", "只需確認"), ["lock.policy.Pin"] = new("PIN", "PIN"), ["lock.policy.Authenticator"] = new("Authenticator code", "驗證碼"),
        ["lock.policy.Password"] = new("Password", "密碼"), ["lock.policy.PinPassword"] = new("PIN plus password", "PIN 加密碼"), ["lock.policy.PasswordTotp"] = new("Password plus code", "密碼加驗證碼"),
        ["lock.policy.PinTotp"] = new("PIN plus code", "PIN 加驗證碼"), ["lock.policy.PasswordPinTotp"] = new("Password, PIN and code", "密碼、PIN 加驗證碼"),
        ["lock.factor.Pin"] = new("PIN", "PIN"), ["lock.factor.Password"] = new("Password", "密碼"), ["lock.factor.Totp"] = new("Authenticator code", "驗證碼"),
        ["lock.duration.Once"] = new("This action only", "只此一次操作"), ["lock.duration.FiveMinutes"] = new("5 minutes", "5 分鐘"), ["lock.duration.OneHour"] = new("1 hour", "1 小時"), ["lock.duration.UntilRestart"] = new("Until the app closes", "直到應用程式關閉"),
        ["lock.duration"] = new("Stay unlocked for", "解鎖持續時間"), ["lock.policy"] = new("Policy", "方式"),
        ["lock.waiting"] = new("Waiting until {0}.", "請等到 {0}。"), ["lock.unlocked"] = new("{0} is unlocked.", "{0} 已解鎖。"),
        ["lock.unavailable"] = new("The authenticator secret could not be read on this computer.", "此電腦無法讀取驗證碼密鑰。"),
        ["lock.wrongWait"] = new("That did not match. {0}", "不正確。{0}"), ["lock.wrong"] = new("That did not match. Free attempts left: {0}.", "不正確。剩餘免費嘗試次數:{0}。"),
        ["lock.unlockTitle"] = new("Unlock {0}", "解鎖 {0}"), ["lock.confirm"] = new("Unlock", "解鎖"),
        ["lock.step"] = new("Step {0} of {1}: {2}", "第 {0} / {1} 步:{2}"), ["lock.submit"] = new("Submit", "提交"), ["lock.cancel"] = new("Cancel", "取消"),
        ["lock.recoveryCode"] = new("Recovery code", "復原碼"), ["lock.recoveryWrong"] = new("That recovery code did not work.", "該復原碼無效。"),
        ["lock.digits"] = new("{0} digits entered", "已輸入 {0} 位數字"), ["lock.pinManual"] = new("PIN typed by hand", "手動輸入 PIN"),
        ["lock.clear"] = new("Clear", "清除"), ["lock.back"] = new("Back", "退格"), ["lock.digit"] = new("Digit {0}", "數字 {0}"),
        ["lock.wizardTitle"] = new("Lock {0}", "鎖住 {0}"), ["lock.wizardTarget"] = new("This lock is only for: {0}", "此鎖只適用於:{0}"),
        ["lock.pinHelp"] = new("4 to 12 digits", "4 至 12 位數字"), ["lock.pwdHelp"] = new("8 to 128 characters", "8 至 128 個字元"),
        ["lock.totpHelp"] = new("Scan the code with an authenticator app or type the key, then enter the code it shows.", "用驗證碼應用程式掃描,或輸入密鑰,然後輸入它顯示的驗證碼。"),
        ["lock.qrName"] = new("QR code that pairs an authenticator for {0}", "為 {0} 配對驗證碼的 QR 碼"), ["lock.confirmCode"] = new("Code shown by your authenticator", "驗證碼應用程式顯示的驗證碼"),
        ["lock.confirmWrong"] = new("That code did not match, so the lock was not created.", "驗證碼不符,因此沒有建立鎖。"),
        ["lock.ack"] = new("I understand this lock is only for fun", "我明白這個鎖只是好玩"), ["lock.ackNeeded"] = new("Tick the box to confirm you understand.", "請勾選確認你已明白。"),
        ["lock.create"] = new("Create lock", "建立鎖"), ["lock.created"] = new("{0} is now locked.", "{0} 已上鎖。"),
        ["lock.codes"] = new("Recovery codes", "復原碼"), ["lock.codes.help"] = new("Keep these. Each works once. They are shown only now and are stored only as hashes.", "請妥善保存。每個只能用一次。只會顯示這一次,系統只保存雜湊。"),
        ["lock.codes.copy"] = new("Copy codes", "複製復原碼"), ["lock.done"] = new("Done", "完成"),
        ["lock.cmd.unlock"] = new("Unlock a lock…", "解鎖…"), ["lock.open"] = new("open", "已開啟"), ["lock.none"] = new("No locks yet. Right-click anything and choose Lock this element.", "暫時沒有鎖。在任何項目按右鍵,選擇「鎖住此項目」。"),
        ["lock.locked"] = new("locked", "已上鎖"), ["lock.unlock"] = new("Unlock {0}…", "解鎖 {0}…"), ["lock.lockAgain"] = new("Lock again", "再次上鎖"), ["lock.thisElement"] = new("Lock this element…", "鎖住此項目…"),
        ["lock.list"] = new("Locks", "鎖列表"), ["lock.search"] = new("Search locks", "搜尋鎖"), ["lock.state.locked"] = new("Locked", "已上鎖"), ["lock.state.open"] = new("Open", "已開啟"),
        ["lock.relock"] = new("Lock again", "再次上鎖"), ["lock.remove"] = new("Remove lock", "移除鎖"), ["lock.removeNeeds"] = new("Unlock it first, then remove it.", "請先解鎖,再移除。"),
        ["lock.relockSel"] = new("Lock selected again", "再次鎖上所選"), ["lock.removeSel"] = new("Remove selected unlocked locks", "移除所選的已開啟的鎖"),
        ["lock.removed"] = new("Lock removed.", "已移除鎖。"), ["lock.count"] = new("{0} locks", "{0} 個鎖"), ["lock.empty"] = new("No locks match.", "沒有符合的鎖。"),
        ["lock.shuffle"] = new("Shuffle the keypad", "打亂數字鍵盤"), ["lock.shuffle.help"] = new("Randomises the digit positions each time. Off by default.", "每次隨機排列數字位置。預設關閉。"),
        ["lock.ladderLink"] = new("The unlock ladder", "解鎖階梯"), ["lock.ticketLink"] = new("Support Tickets", "支援服務單"),
        ["lock.reset"] = new("Reset lock settings", "重設鎖設定"), ["lock.resetDone"] = new("Lock settings were reset.", "鎖設定已重設。"),
    };
}
