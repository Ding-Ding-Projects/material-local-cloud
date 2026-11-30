using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.QrPairing;

internal static class QrPairingStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["qr.page"] = new("Pair an authenticator", "配對驗證碼", "Pair an authenticator (point your phone at the screen)"),
        ["qr.help"] = new("Make a new secret on this computer, scan its QR code with your phone's authenticator, then type back one code to arm it. The QR is drawn here and no service is contacted.", "在這台電腦產生新密鑰,用手機的驗證碼應用程式掃描 QR 碼,再輸入一個驗證碼啟用。QR 碼在本機繪製,不會聯絡任何服務。"),
        ["qr.issuer"] = new("Issuer", "發行者"), ["qr.account"] = new("Account name", "帳戶名稱"),
        ["qr.generate"] = new("Make a new secret", "產生新密鑰"), ["qr.generated"] = new("A new secret was made. It is not saved until you confirm a code.", "已產生新密鑰。在你確認驗證碼前不會儲存。"),
        ["qr.alt"] = new("QR code that pairs an authenticator for {0}", "為 {0} 配對驗證碼的 QR 碼"),
        ["qr.secret"] = new("Secret (grouped base32)", "密鑰(分組 base32)"), ["qr.reveal"] = new("Reveal the secret", "顯示密鑰"), ["qr.hide"] = new("Hide the secret", "隱藏密鑰"),
        ["qr.params"] = new("Algorithm {0}, {1} digits, {2} second period", "演算法 {0}、{1} 位數、{2} 秒週期"),
        ["qr.copySecret"] = new("Copy secret", "複製密鑰"), ["qr.copied"] = new("Secret copied.", "已複製密鑰。"),
        ["qr.confirm"] = new("Code shown by your authenticator", "驗證碼應用程式顯示的驗證碼"), ["qr.confirmBtn"] = new("Confirm and save", "確認並儲存"),
        ["qr.wrong"] = new("That code did not match. Check the phone and try again. Nothing was saved.", "驗證碼不符。請檢查手機後再試。沒有儲存任何東西。"),
        ["qr.saved"] = new("Paired and saved to the authenticator: {0}.", "已配對並儲存到驗證碼:{0}。"),
        ["qr.scanQuiet"] = new("The QR keeps its white border and black squares in both themes so phones can read it.", "QR 碼在兩種主題下都保留白邊和黑色方塊,方便手機讀取。"),
        ["qr.link"] = new("Show the link instead", "改為顯示連結"), ["qr.none"] = new("Make a secret first.", "請先產生密鑰。"),
        ["qr.open"] = new("Open the authenticator", "開啟驗證碼"),
    };
}
