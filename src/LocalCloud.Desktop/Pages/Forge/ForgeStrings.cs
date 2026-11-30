using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Forge;

internal static class ForgeStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["forge.page"] = new("Publish to GitHub", "發佈到 GitHub", "Publish to GitHub (send it out into the world, politely)"),
        ["forge.help"] = new("Send a folder to GitHub as a repository with your own signed-in account. It uses only git and gh, shows every command first and asks before anything leaves this computer.", "用你自己已登入的帳戶,把資料夾以儲存庫形式送到 GitHub。只使用 git 和 gh,先顯示每一條指令,並且在任何東西離開這台電腦前詢問你。"),
        ["forge.cmd"] = new("Open Publish to GitHub", "開啟發佈到 GitHub"),
        ["forge.accounts"] = new("Accounts", "帳戶"), ["forge.accounts.help"] = new("Several accounts can be signed in at once. The sign-in is kept by gh in the Windows credential store; this app never sees it.", "可同時登入多個帳戶。登入資料由 gh 保存在 Windows 憑證儲存區;本應用程式永遠看不到。"),
        ["forge.search"] = new("Search accounts", "搜尋帳戶"), ["forge.active"] = new("active", "使用中"), ["forge.noAccounts"] = new("No account is signed in. Sign in first.", "沒有已登入的帳戶。請先登入。"),
        ["forge.refresh"] = new("Refresh", "重新整理"), ["forge.setActive"] = new("Make active", "設為使用中"), ["forge.signOut"] = new("Sign out", "登出"), ["forge.signIn"] = new("Sign in with the browser", "用瀏覽器登入"),
        ["forge.signedOut"] = new("{0} was signed out.", "{0} 已登出。"), ["forge.switched"] = new("{0} is now the active account.", "{0} 現在是使用中的帳戶。"), ["forge.actionFailed"] = new("That did not work. gh said no.", "未能完成。gh 拒絕了。"),
        ["forge.signOutAsk"] = new("Sign {0} out of GitHub on this computer?", "要把 {0} 從這台電腦的 GitHub 登出嗎?"),
        ["forge.login.code"] = new("Enter this code on the GitHub page that opens: {0}", "請在開啟的 GitHub 頁面輸入此代碼:{0}"), ["forge.login.link"] = new("Open github.com/login/device", "開啟 github.com/login/device"),
        ["forge.login.wait"] = new("Waiting for you to finish in the browser…", "等待你在瀏覽器完成…"), ["forge.login.done"] = new("Signed in.", "已登入。"), ["forge.login.failed"] = new("Sign-in did not finish.", "登入未完成。"), ["forge.login.cancel"] = new("Cancel sign-in", "取消登入"),
        ["forge.publish"] = new("Publish a folder", "發佈資料夾"), ["forge.folder"] = new("Folder", "資料夾"), ["forge.browse"] = new("Choose folder…", "選擇資料夾…"),
        ["forge.account"] = new("Account", "帳戶"), ["forge.owner"] = new("Owner", "擁有者"), ["forge.name"] = new("Repository name", "儲存庫名稱"),
        ["forge.public"] = new("Make it public", "設為公開"), ["forge.public.help"] = new("Off by default. Public means anyone on the internet can read it.", "預設關閉。公開代表網絡上任何人都能閱讀。"),
        ["forge.route"] = new("Route", "方式"), ["forge.route.create"] = new("Create a new repository", "建立新儲存庫"), ["forge.route.link"] = new("Link an existing one", "連結現有的"), ["forge.route.fork"] = new("Make your own copy of another repository", "複製他人的儲存庫"), ["forge.route.copy"] = new("Copy and send (when a copy cannot be made)", "複製並送出(無法建立副本時)"),
        ["forge.upstream"] = new("Upstream repository (owner/name)", "上游儲存庫(擁有者/名稱)"),
        ["forge.review"] = new("Review and publish…", "檢視並發佈…"), ["forge.reviewTitle"] = new("Check before anything is sent", "傳送前請先檢查"),
        ["forge.commands"] = new("These exact commands will run, in order:", "會依序執行以下指令:"),
        ["forge.secrets"] = new("These files look like they hold credentials:", "這些檔案看來含有憑證:"), ["forge.secrets.ack"] = new("I have checked, send them anyway", "我已檢查,仍要送出"),
        ["forge.type"] = new("Type the repository name to confirm", "輸入儲存庫名稱以確認"), ["forge.publicAck"] = new("I understand it will be public", "我明白它將會公開"),
        ["forge.go"] = new("Publish", "發佈"), ["forge.cancel"] = new("Cancel", "取消"),
        ["forge.route.report"] = new("Route taken: {0}", "採用的方式:{0}"), ["forge.done"] = new("Published {0}.", "已發佈 {0}。"), ["forge.failed"] = new("Stopped at: {0}", "停在:{0}"),
        ["forge.superTitle"] = new("Make {0} public", "公開 {0}"), ["forge.superWarn"] = new("Anyone on the internet will be able to read this repository.", "網絡上任何人都能閱讀此儲存庫。"),
        ["forge.err.folder"] = new("Choose a folder that exists.", "請選擇存在的資料夾。"), ["forge.err.name"] = new("Use letters, digits, dots, dashes or underscores, up to 100 characters.", "請使用字母、數字、點、連字號或底線,最多 100 個字元。"),
        ["forge.err.owner"] = new("The owner is not a valid account or organisation name.", "擁有者不是有效的帳戶或組織名稱。"), ["forge.err.account"] = new("That account is not signed in.", "該帳戶未登入。"),
        ["forge.err.scope"] = new("That account's sign-in does not allow repositories. Sign in again.", "該帳戶的登入沒有儲存庫權限。請重新登入。"), ["forge.err.upstream"] = new("Enter the upstream as owner/name.", "請以 擁有者/名稱 輸入上游。"),
        ["forge.log"] = new("Result", "結果"),
    };
}
