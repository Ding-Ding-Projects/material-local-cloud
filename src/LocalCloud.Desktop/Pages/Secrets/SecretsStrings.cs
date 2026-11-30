using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Secrets;

internal static class SecretsStrings
{
    public static IReadOnlyDictionary<string, Str> All => _all ??= Build();
    private static IReadOnlyDictionary<string, Str>? _all;

    private static IReadOnlyDictionary<string, Str> Build()
    {
        var all = new Dictionary<string, Str>(Own);
        foreach (var (k, v) in RevealDialog.Strings) all[k] = v;
        return KitStrings.With(all);
    }

    private static readonly Dictionary<string, Str> Own = new()
    {
        ["sec.title"] = new("Secrets", "機密"), ["sec.group.secrets"] = new("Secrets", "機密"), ["sec.group.tools"] = new("Tools", "工具"),
        ["sec.nav.secrets"] = new("Secrets", "機密"), ["sec.nav.tools"] = new("Password generator", "密碼產生器"),
        ["sec.help"] = new("Passwords, tokens and connection strings kept encrypted on this engine. Select a secret for its versions, rotation, policy and tags.", "以加密方式保存在此引擎的密碼、權杖和連線字串。選取機密可查看版本、輪換、政策和標籤。"),
        ["sec.filter"] = new("Filter secrets", "篩選機密"), ["sec.empty"] = new("No secrets yet. Create one to keep a password or a token.", "暫時沒有機密。建立一個來保存密碼或權杖。"),
        ["sec.create"] = new("Create secret", "建立機密"),
        ["sec.col.name"] = new("Name", "名稱"), ["sec.col.rotation"] = new("Rotation", "輪換"), ["sec.col.changed"] = new("Last changed", "最後變更"), ["sec.col.accessed"] = new("Last read", "最後讀取"),
        ["sec.col.state"] = new("State", "狀態"), ["sec.col.key"] = new("Encryption key", "加密金鑰"),
        ["sec.rot.on"] = new("On", "已開"), ["sec.rot.off"] = new("Off", "已關"),
        ["sec.act.reveal"] = new("Reveal value", "顯示數值"), ["sec.act.delete"] = new("Delete", "刪除"), ["sec.act.restore"] = new("Restore", "還原"), ["sec.act.copyArn"] = new("Copy ARN", "複製 ARN"),
        ["sec.tab.general"] = new("General", "一般"), ["sec.tab.versions"] = new("Versions", "版本"), ["sec.tab.rotation"] = new("Rotation", "輪換"), ["sec.tab.policy"] = new("Resource policy", "資源政策"), ["sec.tab.tags"] = new("Tags", "標籤"),
        ["sec.arn"] = new("Secret ARN", "機密 ARN"), ["sec.defaultKey"] = new("Managed key for this service", "此服務的受管金鑰"),
        ["sec.created"] = new("Secret {0} was created.", "機密 {0} 已建立。"), ["sec.saved"] = new("{0} was updated.", "{0} 已更新。"),
        ["sec.pendingNote"] = new("This secret is scheduled for deletion on {0}. It cannot be read until it is restored.", "此機密排定在 {0} 刪除。還原之前無法讀取。"),
        ["sec.restored"] = new("Secret {0} was restored.", "機密 {0} 已還原。"),
        ["sec.revealTitle"] = new("Reveal {0}", "顯示 {0}"),
        ["sec.edit"] = new("Edit details", "編輯詳情"), ["sec.editKey"] = new("Encryption key (ID, ARN or alias)", "加密金鑰(編號、ARN 或別名)"), ["sec.keyHint"] = new("Leave empty to keep the current key. A new key seals the versions in use again.", "留空會保留目前的金鑰。新金鑰會重新加密使用中的版本。"),
        ["sec.deleteTitle"] = new("Delete secret", "刪除機密"),
        ["sec.window"] = new("Recovery window (days)", "復原期(天)"), ["sec.windowHint"] = new("7 - 30. The secret can be restored until the window ends.", "7 至 30。復原期結束前都可以還原。"),
        ["sec.windowBad"] = new("Enter a whole number from 7 to 30.", "請輸入 7 至 30 的整數。"),
        ["sec.force"] = new("Delete at once, without a recovery window", "立即刪除,不設復原期"),
        ["sec.confirm.delete"] = new("Delete secret {0}", "刪除機密 {0}"),
        ["sec.confirm.deleteWarn"] = new("Applications that read this secret will fail from now on. It is erased after {0} days unless you restore it.", "讀取此機密的應用程式從現在起會失敗。除非還原,否則會在 {0} 天後清除。"),
        ["sec.confirm.forceWarn"] = new("The secret and all its versions are erased immediately. This cannot be undone.", "機密及所有版本會立即清除,無法復原。"),
        ["sec.deleted"] = new("Secret {0} is scheduled for deletion.", "機密 {0} 已排定刪除。"), ["sec.erased"] = new("Secret {0} was erased.", "機密 {0} 已清除。"),
        ["sec.deleting"] = new("Recovery window", "復原期"),
        // versions
        ["sec.ver.help"] = new("Every change to the value makes a version. AWSCURRENT is what readers get; AWSPREVIOUS is the one before it.", "每次修改數值都會產生一個版本。AWSCURRENT 是讀取者拿到的版本;AWSPREVIOUS 是上一個版本。"),
        ["sec.ver.add"] = new("Add version", "新增版本"), ["sec.ver.reveal"] = new("Reveal", "顯示"), ["sec.ver.current"] = new("Make current", "設為目前版本"),
        ["sec.ver.label"] = new("Add label", "加標籤"), ["sec.ver.unlabel"] = new("Remove label", "移除標籤"),
        ["sec.ver.none"] = new("No versions yet.", "暫時沒有版本。"), ["sec.ver.unlabelled"] = new("no label", "沒有標籤"),
        ["sec.ver.value"] = new("New value", "新數值"), ["sec.ver.added"] = new("A new version was added.", "已新增版本。"),
        ["sec.ver.labelName"] = new("Label", "標籤"), ["sec.ver.labelBad"] = new("Enter a label of 1 to 256 characters.", "請輸入 1 至 256 個字元的標籤。"),
        ["sec.ver.labelled"] = new("Label {0} was added.", "已加上標籤 {0}。"), ["sec.ver.unlabelled2"] = new("Label {0} was removed.", "已移除標籤 {0}。"),
        ["sec.ver.noCustom"] = new("This version has no label that can be removed.", "此版本沒有可移除的標籤。"),
        ["sec.ver.made"] = new("Version {0} is now current.", "版本 {0} 已成為目前版本。"),
        ["sec.ver.revealTitle"] = new("Reveal version {0}", "顯示版本 {0}"),
        // rotation
        ["sec.rot.help"] = new("A rotation function writes a new value on a schedule. The engine calls it with the four rotation steps.", "輪換函式會按排程寫入新數值。引擎會用四個輪換步驟呼叫它。"),
        ["sec.rot.function"] = new("Rotation function ARN", "輪換函式 ARN"), ["sec.rot.days"] = new("Rotate every (days)", "每隔幾天輪換"), ["sec.rot.daysHint"] = new("1 - 1000. Leave 0 to set the function without a schedule.", "1 至 1000。留 0 表示只設定函式、不排程。"),
        ["sec.rot.daysBad"] = new("Enter a whole number from 0 to 1000.", "請輸入 0 至 1000 的整數。"), ["sec.rot.functionBad"] = new("Enter the ARN of the rotation function.", "請輸入輪換函式的 ARN。"),
        ["sec.rot.save"] = new("Save rotation", "儲存輪換"), ["sec.rot.now"] = new("Rotate now", "立即輪換"), ["sec.rot.stop"] = new("Stop rotation", "停止輪換"),
        ["sec.rot.last"] = new("Last rotated", "最後輪換"), ["sec.rot.next"] = new("Next rotation", "下次輪換"), ["sec.rot.state"] = new("Rotation", "輪換"),
        ["sec.rot.saved"] = new("Rotation settings were saved.", "輪換設定已儲存。"), ["sec.rot.started"] = new("Rotation started. Refresh to see the new version.", "輪換已開始。重新整理即可看到新版本。"),
        ["sec.rot.stopped"] = new("Rotation was turned off.", "輪換已關閉。"),
        // policy
        ["sec.pol.help"] = new("A resource policy decides who may use this secret besides the identity policies.", "資源政策決定除了身分政策外還有誰可以使用此機密。"),
        ["sec.pol.save"] = new("Save policy", "儲存政策"), ["sec.pol.check"] = new("Check with the engine", "請引擎檢查"), ["sec.pol.remove"] = new("Remove policy", "移除政策"),
        ["sec.pol.block"] = new("Block policies that open the secret to everyone", "封鎖向所有人開放機密的政策"),
        ["sec.pol.errors"] = new("Fix the policy errors first.", "請先修正政策錯誤。"), ["sec.pol.passed"] = new("The engine found no problems.", "引擎沒有發現問題。"),
        ["sec.pol.saved"] = new("The policy was saved.", "政策已儲存。"), ["sec.pol.removed"] = new("The policy was removed.", "政策已移除。"),
        ["sec.pol.none"] = new("No policy yet", "尚未設定政策"),
        ["sec.pol.template"] = new("Allow one principal to read", "允許一個主體讀取"),
        ["sec.confirm.polRemove"] = new("Remove the resource policy", "移除資源政策"), ["sec.confirm.polRemoveWarn"] = new("Principals that were allowed by this policy lose access.", "由此政策允許的主體會失去存取權。"),
        // wizard
        ["sec.w.details"] = new("Name and key", "名稱與金鑰"), ["sec.w.value"] = new("Value", "數值"), ["sec.w.review"] = new("Review", "檢查"),
        ["sec.w.detailsInfo"] = new("The name is how applications ask for the secret. Without a key of your own the managed key is used.", "名稱是應用程式索取機密的方式。沒有自己的金鑰時會使用受管金鑰。"),
        ["sec.w.valueInfo"] = new("Enter the text to keep: a password, a token or JSON. It is encrypted before it is stored.", "輸入要保存的文字:密碼、權杖或 JSON。儲存前會先加密。"),
        ["sec.w.nameBad"] = new("Use 1 to 512 letters, digits and the characters / _ + = . @ -", "請用 1 至 512 個字母、數字和 / _ + = . @ - 字元。"),
        ["sec.w.valueBad"] = new("Enter a value.", "請輸入數值。"),
        ["sec.w.generate"] = new("Generate a password", "產生密碼"), ["sec.w.length"] = new("Length", "長度"),
        ["sec.w.review.value"] = new("Value", "數值"), ["sec.w.review.hidden"] = new("{0} characters, not shown", "{0} 個字元,不顯示"),
        // tools
        ["sec.tool.help"] = new("Make a strong random password with the engine. Nothing is stored.", "用引擎產生強隨機密碼。不會儲存任何內容。"),
        ["sec.tool.length"] = new("Length", "長度"), ["sec.tool.punct"] = new("Include punctuation", "包含標點符號"), ["sec.tool.run"] = new("Generate", "產生"),
        ["sec.tool.bad"] = new("Enter a length from 4 to 4096.", "請輸入 4 至 4096 的長度。"), ["sec.tool.output"] = new("Password", "密碼"),
    };
}
