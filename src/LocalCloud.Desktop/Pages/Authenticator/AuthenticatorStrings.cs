using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Authenticator;

internal static class AuthenticatorStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["auth.page"] = new("Authenticator", "驗證碼", "Authenticator (six digits, thirty seconds)"),
        ["auth.help"] = new("Keep one-time codes for your accounts. Everything stays on this computer and is sealed for your Windows account. Nothing is sent anywhere.", "保存你各個帳戶的一次性驗證碼。一切只留在這台電腦,並為你的 Windows 帳戶加密。不會傳送任何東西。"),
        ["auth.cmd"] = new("Open the authenticator", "開啟驗證碼"),
        ["auth.search"] = new("Search accounts", "搜尋帳戶"), ["auth.count"] = new("{0} accounts", "{0} 個帳戶"), ["auth.empty"] = new("No accounts yet. Add one below.", "暫時沒有帳戶。請在下方新增。"),
        ["auth.clock.behind"] = new("This computer's clock is earlier than this app was built, so codes will be refused. Fix the date and time in Windows Settings.", "這台電腦的時鐘比本應用程式建置時間更早,驗證碼會被拒絕。請在 Windows 設定修正日期和時間。"),
        ["auth.clock.ahead"] = new("This computer's clock is many years ahead, so codes will be refused. Fix the date and time in Windows Settings.", "這台電腦的時鐘快了很多年,驗證碼會被拒絕。請在 Windows 設定修正日期和時間。"),
        ["auth.code"] = new("Code", "驗證碼"), ["auth.next"] = new("Next: {0}", "下一個:{0}"), ["auth.seconds"] = new("{0} seconds left", "剩下 {0} 秒"),
        ["auth.copy"] = new("Copy code", "複製驗證碼"), ["auth.copied"] = new("Code copied.", "已複製驗證碼。"),
        ["auth.rename"] = new("Rename", "改名"), ["auth.delete"] = new("Delete", "刪除"), ["auth.up"] = new("Move up", "上移"), ["auth.down"] = new("Move down", "下移"),
        ["auth.deleteAsk"] = new("Delete {0}? The secret is removed from this computer and cannot be recovered unless you have a backup.", "刪除 {0}?密鑰會從這台電腦移除,除非有備份否則無法復原。"),
        ["auth.deleteYes"] = new("Delete", "刪除"), ["auth.cancel"] = new("Cancel", "取消"), ["auth.deleted"] = new("Account deleted.", "帳戶已刪除。"),
        ["auth.add"] = new("Add an account", "新增帳戶"),
        ["auth.add.link"] = new("Paste an otpauth link", "貼上 otpauth 連結"), ["auth.add.linkBtn"] = new("Add link", "新增連結"),
        ["auth.add.file"] = new("QR from a picture file…", "由圖片檔讀取 QR…"), ["auth.add.clip"] = new("QR from the clipboard picture", "由剪貼簿圖片讀取 QR"), ["auth.add.camera"] = new("Scan with the camera…", "用相機掃描…"),
        ["auth.add.manual"] = new("Enter by hand", "手動輸入"), ["auth.issuer"] = new("Issuer", "發行者"), ["auth.name"] = new("Account name", "帳戶名稱"), ["auth.secret"] = new("Secret (base32)", "密鑰(base32)"),
        ["auth.algorithm"] = new("Algorithm", "演算法"), ["auth.digits"] = new("Digits", "位數"), ["auth.period"] = new("Period in seconds", "週期(秒)"),
        ["auth.added"] = new("Account added: {0}.", "已新增帳戶:{0}。"), ["auth.dup"] = new("That account is already here.", "該帳戶已經存在。"),
        ["auth.fail"] = new("That could not be added: {0}", "無法新增:{0}"),
        ["auth.bulk"] = new("Selected accounts", "所選帳戶"), ["auth.bulkDelete"] = new("Delete selected", "刪除所選"), ["auth.bulkBackup"] = new("Back up selected", "備份所選"),
        ["auth.backup"] = new("Encrypted backup", "加密備份"), ["auth.backup.help"] = new("A backup is encrypted with your passphrase (AES-256-GCM, PBKDF2). It is the only export that holds secrets.", "備份以你的密碼短語加密(AES-256-GCM、PBKDF2)。這是唯一包含密鑰的匯出。"),
        ["auth.passphrase"] = new("Passphrase (8 or more characters)", "密碼短語(8 個字元以上)"),
        ["auth.backup.export"] = new("Export encrypted backup", "匯出加密備份"), ["auth.backup.import"] = new("Import encrypted backup", "匯入加密備份"),
        ["auth.backup.done"] = new("Backup written to {0}.", "備份已寫入 {0}。"), ["auth.backup.imported"] = new("{0} accounts imported, {1} already present.", "已匯入 {0} 個帳戶,{1} 個已存在。"),
        ["auth.export"] = new("Export list without secrets", "匯出清單(不含密鑰)"), ["auth.export.done"] = new("Exported without secrets to {0}. Secrets are not included.", "已匯出至 {0},不含密鑰。"),
        ["auth.export.note"] = new("Ordinary exports leave secrets out and say so. Only the encrypted backup contains them.", "一般匯出不含密鑰並會說明。只有加密備份包含密鑰。"),
        ["auth.camera.title"] = new("Scan a QR code with the camera", "用相機掃描 QR 碼"), ["auth.camera.start"] = new("Start camera", "啟動相機"), ["auth.camera.close"] = new("Close", "關閉"),
        ["auth.camera.none"] = new("No camera was found on this computer.", "找不到相機。"), ["auth.camera.pick"] = new("Camera", "相機"),
        ["auth.camera.fail.PermissionDenied"] = new("Camera access is turned off for this app. Allow it in Windows Settings under Privacy and security, then Camera.", "此應用程式的相機存取已關閉。請在 Windows 設定的隱私權和安全性中允許相機。"),
        ["auth.camera.fail.NoCamera"] = new("No camera was found on this computer.", "找不到相機。"), ["auth.camera.fail.InUse"] = new("The camera is being used by another app.", "相機正被其他應用程式使用。"),
        ["auth.camera.fail.Timeout"] = new("No authenticator QR code was found in time.", "未能在時限內找到驗證碼 QR 碼。"), ["auth.camera.fail.Unavailable"] = new("The camera could not be started.", "無法啟動相機。"),
        ["auth.camera.searching"] = new("Looking for a QR code. Hold it steady in front of the camera.", "正在尋找 QR 碼。請把它穩定地對準相機。"),
        ["auth.reset"] = new("Nothing to reset here: accounts are only removed by deleting them.", "這裡沒有可重設的項目:帳戶只能逐個刪除。"),
    };
}
