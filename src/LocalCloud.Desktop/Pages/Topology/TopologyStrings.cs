using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Topology;

internal static class TopologyStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = KitStrings.With(new Dictionary<string, Str>
    {
        ["topo.title"] = new("Topology", "拓撲圖"), ["topo.group"] = new("Map", "地圖"), ["topo.nav.map"] = new("Resource map", "資源地圖"),
        ["topo.help"] = new("Every resource on this engine and how they connect. A ring flashes around a service's resources whenever it handles a request.", "此引擎上的所有資源和它們的連結。服務每處理一個請求,它的資源外圍就會閃一下光環。"),
        ["topo.empty"] = new("Nothing to draw yet. Create a queue, table, key, log group, bucket or identity.", "暫時沒有可畫的內容。請建立佇列、資料表、金鑰、記錄群組、儲存貯體或身分。"),
        ["topo.map"] = new("Map of resources", "資源地圖"), ["topo.show"] = new("Show services", "顯示服務"), ["topo.zoom"] = new("Zoom", "縮放"), ["topo.external"] = new("Outside this engine", "引擎以外"),
        ["topo.activity"] = new("Requests since this page opened: {0}", "此頁開啟後的請求:{0}"), ["topo.activity.none"] = new("No request seen yet. Send a call to the engine and watch the rings.", "尚未看到請求。向引擎傳送呼叫,觀察光環。"),
        ["topo.relations"] = new("Relations", "關係"), ["topo.relations.help"] = new("The same links as a list, for reading and filtering.", "同樣的連結以清單呈現,方便閱讀和篩選。"),
        ["topo.relations.filter"] = new("Filter relations", "篩選關係"), ["topo.relations.empty"] = new("No relation found between resources.", "找不到資源之間的關係。"),
        ["topo.col.from"] = new("From", "來源"), ["topo.col.kind"] = new("Relation", "關係"), ["topo.col.to"] = new("To", "目標"),
        ["topo.kind.redrive"] = new("sends failures to", "把失敗訊息送到"), ["topo.kind.encrypts"] = new("is encrypted by", "由此加密"), ["topo.kind.notifies"] = new("notifies", "通知"),
        ["topo.kind.subscribes"] = new("delivers events to", "把事件送到"), ["topo.kind.attached"] = new("has policy", "附加政策"), ["topo.kind.member"] = new("is a member of", "屬於群組"), ["topo.kind.profile"] = new("holds role", "包含角色"),
        ["topo.related"] = new("Relations", "關係"), ["topo.noRelated"] = new("This resource is not linked to another.", "此資源沒有連到其他資源。"), ["topo.open"] = new("Open {0}", "開啟 {0}"),
    });
}
