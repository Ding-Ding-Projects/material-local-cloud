using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Pages.Secrets;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Parameters;

internal static class ParametersStrings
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
        ["par.title"] = new("Parameters", "參數"), ["par.group.params"] = new("Parameters", "參數"), ["par.group.tools"] = new("Tools", "工具"),
        ["par.nav.params"] = new("Parameters", "參數"), ["par.nav.tree"] = new("Read by path", "按路徑讀取"),
        ["par.help"] = new("Configuration values and encrypted settings, grouped by path. Select a parameter for its value, versions, labels, policies and tags.", "按路徑分組的設定值和加密設定。選取參數可查看數值、版本、標籤、政策和標籤。"),
        ["par.filter"] = new("Filter parameters", "篩選參數"), ["par.empty"] = new("No parameters yet. Create one to keep a setting.", "暫時沒有參數。建立一個來保存設定。"),
        ["par.create"] = new("Create parameter", "建立參數"),
        ["par.col.name"] = new("Name", "名稱"), ["par.col.type"] = new("Type", "類型"), ["par.col.tier"] = new("Tier", "層級"), ["par.col.version"] = new("Version", "版本"), ["par.col.modified"] = new("Last modified", "最後修改"),
        ["par.col.key"] = new("Encryption key", "加密金鑰"), ["par.col.dataType"] = new("Data type", "資料類型"), ["par.col.pattern"] = new("Allowed pattern", "允許的樣式"), ["par.col.user"] = new("Modified by", "修改者"),
        ["par.act.reveal"] = new("Reveal value", "顯示數值"), ["par.act.delete"] = new("Delete", "刪除"), ["par.act.copyArn"] = new("Copy ARN", "複製 ARN"),
        ["par.tab.general"] = new("General", "一般"), ["par.tab.versions"] = new("Versions and labels", "版本與標籤"), ["par.tab.policies"] = new("Policies", "政策"), ["par.tab.tags"] = new("Tags", "標籤"),
        ["par.revealTitle"] = new("Reveal {0}", "顯示 {0}"), ["par.saved"] = new("{0} was updated.", "{0} 已更新。"), ["par.created"] = new("Parameter {0} was created.", "參數 {0} 已建立。"),
        ["par.edit"] = new("Edit value", "編輯數值"), ["par.newValue"] = new("New value", "新數值"), ["par.editHint"] = new("Saving makes a new version. Earlier versions stay in the history.", "儲存會產生新版本。舊版本會保留在歷史中。"),
        ["par.valueBad"] = new("Enter a value.", "請輸入數值。"), ["par.versionMade"] = new("Version {0} was saved.", "已儲存版本 {0}。"),
        ["par.confirm.delete"] = new("Delete parameter {0}", "刪除參數 {0}"), ["par.confirm.deleteWarn"] = new("The parameter and all of its versions and labels are erased. Applications that read it will fail.", "參數及其所有版本和標籤會被清除。讀取它的應用程式會失敗。"),
        ["par.deleted"] = new("Parameter {0} was deleted.", "參數 {0} 已刪除。"),
        // versions
        ["par.ver.help"] = new("Each save makes a version, up to 100. A label points at one version and can be used instead of a number.", "每次儲存都會產生版本,最多 100 個。標籤指向一個版本,可以取代編號使用。"),
        ["par.ver.none"] = new("No versions.", "沒有版本。"), ["par.ver.reveal"] = new("Reveal", "顯示"), ["par.ver.label"] = new("Add label", "加標籤"), ["par.ver.unlabel"] = new("Remove label", "移除標籤"),
        ["par.ver.labelName"] = new("Label", "標籤"), ["par.ver.labelHint"] = new("Letters, digits, . - _ ; not starting with a digit, aws or ssm; up to 10 per version.", "字母、數字和 . - _;不可以數字、aws 或 ssm 開頭;每個版本最多 10 個。"),
        ["par.ver.labelBad"] = new("That label is not allowed.", "此標籤不被接受。"), ["par.ver.labelled"] = new("Label {0} was added.", "已加上標籤 {0}。"), ["par.ver.unlabelled"] = new("Label {0} was removed.", "已移除標籤 {0}。"),
        ["par.ver.noLabels"] = new("This version has no labels.", "此版本沒有標籤。"), ["par.ver.latest"] = new("latest", "最新"), ["par.ver.line"] = new("Version {0}", "版本 {0}"),
        ["par.ver.revealTitle"] = new("Reveal version {0}", "顯示版本 {0}"),
        // policies
        ["par.pol.help"] = new("Policies run on Advanced parameters. An expiration policy deletes the parameter at the time you choose.", "政策只適用於進階參數。到期政策會在你指定的時間刪除參數。"),
        ["par.pol.none"] = new("This parameter has no policies.", "此參數沒有政策。"), ["par.pol.add"] = new("Set expiration", "設定到期"),
        ["par.pol.when"] = new("Expires at (UTC)", "到期時間(UTC)"), ["par.pol.whenHint"] = new("Format 2027-01-31T08:00:00Z. The parameter moves to the Advanced tier and gets a new version.", "格式 2027-01-31T08:00:00Z。參數會升級為進階層級並產生新版本。"),
        ["par.pol.whenBad"] = new("Enter a UTC time in the future, such as 2027-01-31T08:00:00Z.", "請輸入未來的 UTC 時間,例如 2027-01-31T08:00:00Z。"), ["par.pol.set"] = new("Expiration was set.", "已設定到期。"),
        // wizard
        ["par.w.details"] = new("Name and type", "名稱與類型"), ["par.w.value"] = new("Value", "數值"), ["par.w.review"] = new("Review", "檢查"),
        ["par.w.detailsInfo"] = new("Start the name with a slash to place the parameter in a hierarchy, such as /app/prod/color. A SecureString is encrypted before it is stored.", "名稱以斜線開頭可放入階層,例如 /app/prod/color。SecureString 會先加密才儲存。"),
        ["par.w.valueInfo"] = new("The value is limited to 4096 characters, or 8192 on the Advanced tier. An allowed pattern makes the engine refuse values that do not match.", "數值上限為 4096 個字元,進階層級為 8192。設定允許的樣式後,不符合的數值會被拒絕。"),
        ["par.w.nameBad"] = new("Use letters, digits and . - _ / ; a name with a slash starts with one, and a hierarchy has at most 15 levels. Names do not start with aws or ssm.", "請用字母、數字和 . - _ /;含斜線的名稱要以斜線開頭,階層最多 15 層。名稱不可以 aws 或 ssm 開頭。"),
        ["par.w.type"] = new("Type", "類型"), ["par.w.string"] = new("String", "字串"), ["par.w.list"] = new("String list", "字串清單"), ["par.w.secure"] = new("Secure string", "安全字串"),
        ["par.w.key"] = new("Encryption key (ID, ARN or alias)", "加密金鑰(編號、ARN 或別名)"), ["par.w.keyHint"] = new("Leave empty for the managed key.", "留空會使用受管金鑰。"),
        ["par.w.tier"] = new("Tier", "層級"), ["par.w.pattern"] = new("Allowed pattern (optional)", "允許的樣式(選填)"), ["par.w.patternHint"] = new("A regular expression without look-ahead or back-references.", "不含前瞻或反向參照的正規表示式。"),
        ["par.w.valueBad"] = new("Enter a value.", "請輸入數值。"),
        ["par.w.review.value"] = new("Value", "數值"), ["par.w.review.hidden"] = new("{0} characters, not shown", "{0} 個字元,不顯示"),
        // tree
        ["par.tree.help"] = new("List the parameters below a path, one level or the whole tree.", "列出某路徑底下的參數,一層或整棵樹。"),
        ["par.tree.path"] = new("Path", "路徑"), ["par.tree.recursive"] = new("Include every level below", "包含底下所有層級"), ["par.tree.decrypt"] = new("Decrypt secure strings", "解密安全字串"),
        ["par.tree.run"] = new("Read", "讀取"), ["par.tree.bad"] = new("Start the path with a slash, such as /app/prod.", "路徑要以斜線開頭,例如 /app/prod。"),
        ["par.tree.none"] = new("Nothing is stored below this path.", "此路徑底下沒有任何參數。"), ["par.tree.count"] = new("{0} parameter(s)", "{0} 個參數"),
    };
}
