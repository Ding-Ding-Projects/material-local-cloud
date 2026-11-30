using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Simulator;

internal static class SimulatorStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = KitStrings.With(new Dictionary<string, Str>
    {
        ["sim.title"] = new("Policy simulator", "政策模擬器"),
        ["sim.help"] = new("Try actions as a user, group or role and see how the engine would decide each one, with the policies that matched.", "以使用者、群組或角色身分試行操作,看看引擎會怎樣判斷,並顯示相符的政策。"),
        ["sim.noPrincipals"] = new("Create a user, group or role first.", "請先建立使用者、群組或角色。"),
        ["sim.principal"] = new("Identity", "身分"), ["sim.principalHint"] = new("The simulation uses the policies attached to this identity.", "模擬會使用附加在此身分上的政策。"),
        ["sim.actions"] = new("Actions", "操作"), ["sim.actionsHint"] = new("One per line, for example s3:GetObject", "每行一個,例如 s3:GetObject"),
        ["sim.resources"] = new("Resources", "資源"), ["sim.resourcesHint"] = new("One ARN per line. * means any resource.", "每行一個 ARN。* 表示任何資源。"),
        ["sim.whatIf"] = new("What if: add a policy", "假設:加入一個政策"), ["sim.whatIfHint"] = new("Optional. It is used for this run only and is never saved.", "可選。只在這次模擬使用,不會儲存。"),
        ["sim.kind.user"] = new("user", "用戶"), ["sim.kind.role"] = new("role", "角色"), ["sim.kind.group"] = new("group", "群組"),
        ["sim.extra"] = new("Extra policy", "額外政策"), ["sim.tplDeny"] = new("Deny everything in S3", "禁止 S3 所有操作"), ["sim.tplAllow"] = new("Allow everything", "允許所有操作"),
        ["sim.boundary"] = new("Permissions boundary", "權限界限"), ["sim.boundaryHint"] = new("Optional ceiling for this run.", "可選,這次模擬使用的上限。"),
        ["sim.run"] = new("Run simulation", "執行模擬"), ["sim.needAction"] = new("Enter at least one action.", "請至少輸入一個操作。"), ["sim.policyErrors"] = new("Fix the errors in the policy first.", "請先修正政策中的錯誤。"),
        ["sim.hint"] = new("Choose an identity and actions, then run the simulation.", "選擇身分和操作,然後執行模擬。"),
        ["sim.summary"] = new("{0} allowed, {1} not allowed", "{0} 個允許,{1} 個不允許"),
        ["sim.stage.request"] = new("Request", "請求"), ["sim.stage.deny"] = new("Explicit deny?", "有明確拒絕?"), ["sim.stage.allow"] = new("Allowed by a policy?", "有政策允許?"), ["sim.stage.result"] = new("Decision", "判斷"),
        ["sim.hit"] = new("Yes, matched", "有,已相符"), ["sim.noHit"] = new("No match", "沒有相符"), ["sim.skipped"] = new("Not reached", "未檢查"),
        ["sim.allowed"] = new("Allowed", "允許"), ["sim.allowedHelp"] = new("A policy allows it and nothing denies it.", "有政策允許,而且沒有政策拒絕。"),
        ["sim.explicit"] = new("Explicitly denied", "明確拒絕"), ["sim.explicitHelp"] = new("A deny always wins over an allow.", "拒絕永遠優先於允許。"),
        ["sim.implicit"] = new("Denied, nothing allows it", "拒絕,沒有政策允許"), ["sim.implicitHelp"] = new("Everything is denied until a policy allows it.", "在有政策允許之前,所有操作都會被拒絕。"),
    });
}
