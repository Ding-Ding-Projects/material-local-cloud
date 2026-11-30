using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Kit;

/// <summary>Strings shared by the service pages. Each page merges them into its own dictionary with <see cref="With"/>.</summary>
public static class KitStrings
{
    public static IReadOnlyDictionary<string, Str> With(IReadOnlyDictionary<string, Str> own)
    {
        var all = new Dictionary<string, Str>(Common, StringComparer.Ordinal);
        foreach (var (k, v) in own) all[k] = v;
        return all;
    }

    private static readonly Dictionary<string, Str> Common = new()
    {
        ["kit.copy"] = new("Copy {0}", "複製{0}"),
        ["kit.copied"] = new("{0} copied", "已複製{0}"),
        ["kit.denied"] = new("The current identity is not allowed to do this.", "目前的身分沒有權限執行此操作。"),
        ["kit.notBuilt"] = new("The engine does not build this operation yet.", "引擎尚未支援此操作。"),
        ["kit.unreachable"] = new("The engine did not answer.", "引擎沒有回應。"),
        ["kit.stopped"] = new("Start the engine to use this page.", "請先啟動引擎才能使用此頁。"),
        ["kit.create"] = new("Create", "建立"), ["kit.delete"] = new("Delete", "刪除"), ["kit.edit"] = new("Edit", "編輯"),
        ["kit.save"] = new("Save", "儲存"), ["kit.add"] = new("Add", "新增"), ["kit.remove"] = new("Remove", "移除"),
        ["kit.refresh"] = new("Refresh", "重新整理"), ["kit.details"] = new("Details", "詳情"), ["kit.tags"] = new("Tags", "標籤"),
        ["kit.name"] = new("Name", "名稱"), ["kit.arn"] = new("ARN", "ARN"), ["kit.url"] = new("URL", "網址"),
        ["kit.created"] = new("Created", "建立時間"), ["kit.status"] = new("Status", "狀態"), ["kit.value"] = new("Value", "值"),
        ["kit.key"] = new("Key", "鍵"), ["kit.yes"] = new("Yes", "是"), ["kit.no"] = new("No", "否"),
        ["kit.on"] = new("On", "開"), ["kit.off"] = new("Off", "關"), ["kit.none"] = new("None", "無"),
        ["kit.description"] = new("Description", "說明"), ["kit.type"] = new("Type", "類型"),
        ["kit.validate"] = new("Validate", "驗證"), ["kit.format"] = new("Format", "整理格式"),
        ["kit.valid"] = new("No problems found.", "沒有發現問題。"),
        ["kit.review"] = new("Review and create", "檢查並建立"),
        ["kit.reviewHelp"] = new("Check the choices below, then create.", "檢查以下選項,然後建立。"),
        ["kit.error"] = new("Error", "錯誤"), ["kit.warning"] = new("Warning", "警告"),
        ["kit.template"] = new("Start from a template", "從範本開始"),
        ["kit.noTags"] = new("No tags yet.", "暫時沒有標籤。"),
        ["kit.saveTags"] = new("Save tags", "儲存標籤"),
        ["kit.tagsSaved"] = new("Tags saved.", "標籤已儲存。"),
        ["kit.page.next"] = new("Load more", "載入更多"),
        ["kit.export"] = new("Export", "匯出"),
        ["kit.noSelection"] = new("Select one item first.", "請先選取一個項目。"),
        ["pol.json"] = new("The policy is not valid JSON: {0}", "政策不是有效的 JSON:{0}"),
        ["pol.root"] = new("The policy must be a JSON object.", "政策必須是 JSON 物件。"),
        ["pol.version"] = new("Version should be 2012-10-17.", "Version 應為 2012-10-17。"),
        ["pol.noStatement"] = new("The policy has no Statement.", "政策沒有 Statement。"),
        ["pol.effect"] = new("Statement {0}: Effect must be Allow or Deny.", "第 {0} 條陳述:Effect 必須是 Allow 或 Deny。"),
        ["pol.action"] = new("Statement {0}: add Action or NotAction.", "第 {0} 條陳述:請加入 Action 或 NotAction。"),
        ["pol.resource"] = new("Statement {0}: add Resource or NotResource.", "第 {0} 條陳述:請加入 Resource 或 NotResource。"),
        ["pol.principal"] = new("Statement {0}: add a Principal.", "第 {0} 條陳述:請加入 Principal。"),
        ["pol.principalHere"] = new("Statement {0}: an identity policy does not take a Principal.", "第 {0} 條陳述:身分政策不可有 Principal。"),
        ["pol.condition"] = new("Statement {0}: Condition must be an object.", "第 {0} 條陳述:Condition 必須是物件。"),
        ["pol.sid"] = new("Statement {0}: the Sid {1} is used twice.", "第 {0} 條陳述:Sid {1} 重複使用。"),
        ["pol.trustAction"] = new("Statement {0}: a trust policy should allow sts:AssumeRole.", "第 {0} 條陳述:信任政策應允許 sts:AssumeRole。"),
        ["pol.wild"] = new("Statement {0}: Action * with Resource * allows everything.", "第 {0} 條陳述:Action * 加 Resource * 會允許所有操作。"),
        ["pol.size"] = new("The policy is larger than 10,240 characters.", "政策超過 10,240 個字元。"),
    };
}
