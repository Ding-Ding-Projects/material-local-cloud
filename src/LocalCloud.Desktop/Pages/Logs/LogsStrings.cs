using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Logs;

internal static class LogsStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = KitStrings.With(new Dictionary<string, Str>
    {
        ["logs.title"] = new("CloudWatch Logs", "CloudWatch Logs"), ["logs.group.logs"] = new("Logs", "記錄"), ["logs.group.insights"] = new("Analyze", "分析"),
        ["logs.nav.groups"] = new("Log groups", "記錄群組"), ["logs.nav.events"] = new("Log events", "記錄事件"), ["logs.nav.insights"] = new("Insights", "Insights 查詢"),
        ["logs.groups.help"] = new("Log groups on this engine. Select one for its streams, filters, tags and retention.", "此引擎上的記錄群組。選取一個可查看串流、篩選器、標籤和保留期。"),
        ["logs.filter"] = new("Filter log groups", "篩選記錄群組"), ["logs.empty"] = new("No log groups yet. Create one, or let your programs write to a new group.", "暫時沒有記錄群組。建立一個,或讓你的程式寫入新群組。"),
        ["logs.create"] = new("Create log group", "建立記錄群組"),
        ["logs.create.info"] = new("A log group holds streams of events that share retention, encryption and filters.", "記錄群組包含多個事件串流,它們共用保留期、加密和篩選器。"),
        ["logs.create.nameHint"] = new("Letters, digits and . - _ / #", "英文字母、數字和 . - _ / #"), ["logs.create.nameBad"] = new("The name needs 1 to 512 letters, digits or . - _ / #", "名稱需要 1 至 512 個英文字母、數字或 . - _ / #"),
        ["logs.create.used"] = new("A log group with this name already exists.", "已有同名記錄群組。"), ["logs.create.kmsHint"] = new("Optional. A KMS key id or ARN.", "可選。KMS 金鑰編號或 ARN。"),
        ["logs.col.name"] = new("Name", "名稱"), ["logs.col.retention"] = new("Retention", "保留期"), ["logs.col.bytes"] = new("Stored", "已儲存"), ["logs.col.kms"] = new("KMS key", "KMS 金鑰"),
        ["logs.days"] = new("{0} days", "{0} 天"), ["logs.never"] = new("Never expire", "永不過期"),
        ["logs.act.events"] = new("View events", "查看事件"), ["logs.act.retention"] = new("Set retention", "設定保留期"), ["logs.act.copyArn"] = new("Copy ARN", "複製 ARN"),
        ["logs.created"] = new("Log group {0} was created.", "記錄群組 {0} 已建立。"), ["logs.deleted"] = new("Log group {0} was deleted.", "記錄群組 {0} 已刪除。"), ["logs.saved"] = new("{0} was updated.", "{0} 已更新。"),
        ["logs.confirm.delete"] = new("Delete log group {0}", "刪除記錄群組 {0}"), ["logs.confirm.deleteWarn"] = new("The group, its streams and every event are erased. This cannot be undone.", "群組、串流和所有事件都會被清除,無法復原。"),
        ["logs.confirm.stream"] = new("Delete stream {0}", "刪除串流 {0}"), ["logs.confirm.streamWarn"] = new("The stream and its events are erased.", "串流和其中的事件會被清除。"),
        ["logs.confirm.filter"] = new("Delete filter {0}", "刪除篩選器 {0}"), ["logs.confirm.filterWarn"] = new("The filter stops working at once.", "篩選器會立即停止運作。"),
        ["logs.retention.help"] = new("Events older than this are deleted by the engine.", "比這更舊的事件會由引擎刪除。"),
        ["logs.tab.details"] = new("Details", "詳情"), ["logs.tab.streams"] = new("Streams", "串流"), ["logs.tab.metric"] = new("Metric filters", "指標篩選器"), ["logs.tab.subscription"] = new("Subscription filters", "訂閱篩選器"),
        ["logs.stream"] = new("Stream name", "串流名稱"), ["logs.message"] = new("Message", "訊息"), ["logs.streams.none"] = new("This group has no stream.", "此群組沒有串流。"),
        ["logs.streams.delete"] = new("Delete stream {0}", "刪除串流 {0}"), ["logs.streams.deleted"] = new("Stream {0} was deleted.", "串流 {0} 已刪除。"), ["logs.streams.view"] = new("View events of {0}", "查看 {0} 的事件"),
        ["logs.writeTitle"] = new("Write a test event", "寫入測試事件"), ["logs.write"] = new("Write", "寫入"), ["logs.writeHint"] = new("Creates the stream if it is new.", "串流不存在時會自動建立。"),
        ["logs.writeBad"] = new("Enter a stream name and a message.", "請輸入串流名稱和訊息。"), ["logs.written"] = new("The event was written.", "事件已寫入。"),
        ["logs.filter.name"] = new("Filter name", "篩選器名稱"), ["logs.filter.pattern"] = new("Filter pattern", "篩選模式"), ["logs.filter.delete"] = new("Delete filter {0}", "刪除篩選器 {0}"), ["logs.filter.deleted"] = new("Filter {0} was deleted.", "篩選器 {0} 已刪除。"),
        ["logs.examples"] = new("Examples", "範例"),
        ["logs.metric.help"] = new("A metric filter counts matching events as a metric.", "指標篩選器會把符合的事件計算成指標。"), ["logs.metric.none"] = new("No metric filter.", "沒有指標篩選器。"),
        ["logs.metric.create"] = new("Create metric filter", "建立指標篩選器"), ["logs.metric.name"] = new("Metric name", "指標名稱"), ["logs.metric.namespace"] = new("Metric namespace", "指標命名空間"),
        ["logs.metric.value"] = new("Metric value", "指標值"), ["logs.metric.valueHint"] = new("1 counts each event, or use a field such as $.latency", "1 代表每個事件計一次,或使用欄位如 $.latency"),
        ["logs.metric.bad"] = new("Enter a filter name, a metric name and a namespace.", "請輸入篩選器名稱、指標名稱和命名空間。"),
        ["logs.test"] = new("Test pattern", "測試模式"), ["logs.test.sample"] = new("Sample lines, one per line", "範例行,每行一則"), ["logs.test.result"] = new("{0} line(s) match.", "有 {0} 行相符。"),
        ["logs.sub.help"] = new("A subscription filter sends matching events to another service.", "訂閱篩選器會把符合的事件送到另一項服務。"), ["logs.sub.none"] = new("No subscription filter.", "沒有訂閱篩選器。"),
        ["logs.sub.create"] = new("Create subscription filter", "建立訂閱篩選器"), ["logs.sub.destination"] = new("Destination ARN", "目的地 ARN"), ["logs.sub.destinationHint"] = new("For example a function or a stream ARN.", "例如函式或串流的 ARN。"),
        ["logs.sub.role"] = new("Role ARN (optional)", "角色 ARN(可選)"), ["logs.sub.patternHint"] = new("Empty sends every event.", "留空會送出所有事件。"), ["logs.sub.bad"] = new("Enter a filter name and a destination ARN that starts with arn:", "請輸入篩選器名稱和以 arn: 開頭的目的地 ARN。"),
        ["logs.events.help"] = new("Read events from a group, filter them with a pattern and follow new ones as they arrive.", "讀取群組中的事件、用模式篩選,並即時追蹤新事件。"),
        ["logs.events.noGroups"] = new("Create a log group first.", "請先建立記錄群組。"), ["logs.events.group"] = new("Log group", "記錄群組"), ["logs.events.stream"] = new("Stream (blank for all)", "串流(留空代表全部)"),
        ["logs.events.range"] = new("Time range", "時間範圍"), ["logs.events.patternHint"] = new("A word, ?word ?other, \"a phrase\" or a JSON condition such as { $.level = \"error\" }", "文字、?字詞 ?其他、\"片語\" 或 JSON 條件,例如 { $.level = \"error\" }"),
        ["logs.events.run"] = new("Search", "搜尋"), ["logs.events.follow"] = new("Follow new events", "追蹤新事件"), ["logs.events.viewer"] = new("Events", "事件"), ["logs.events.count"] = new("{0} events", "{0} 個事件"),
        ["logs.exported"] = new("Saved {0}.", "已儲存 {0}。"),
        ["logs.range.5m"] = new("Last 5 minutes", "最近 5 分鐘"), ["logs.range.15m"] = new("Last 15 minutes", "最近 15 分鐘"), ["logs.range.1h"] = new("Last hour", "最近 1 小時"), ["logs.range.1d"] = new("Last day", "最近 1 天"), ["logs.range.7d"] = new("Last 7 days", "最近 7 天"), ["logs.range.30d"] = new("Last 30 days", "最近 30 天"),
        ["logs.insights.help"] = new("Run a query over one or more log groups and see the rows and a chart.", "對一個或多個記錄群組執行查詢,查看資料列和圖表。"),
        ["logs.insights.groups"] = new("Log groups", "記錄群組"), ["logs.insights.query"] = new("Query", "查詢"), ["logs.insights.queryHint"] = new("fields, filter, sort, limit, stats and parse commands joined with |", "用 | 連接 fields、filter、sort、limit、stats 和 parse 指令"),
        ["logs.insights.run"] = new("Run query", "執行查詢"), ["logs.insights.needGroup"] = new("Choose at least one log group.", "請至少選擇一個記錄群組。"), ["logs.insights.status"] = new("The query ended as {0}.", "查詢結束狀態:{0}。"),
        ["logs.insights.hint"] = new("Write a query and run it.", "撰寫查詢並執行。"), ["logs.insights.results"] = new("Results", "結果"), ["logs.insights.filter"] = new("Filter results", "篩選結果"), ["logs.insights.none"] = new("The query returned no rows.", "查詢沒有傳回資料列。"),
        ["logs.insights.summary"] = new("{0} rows, {1} records matched, {2} scanned", "{0} 列,符合 {1} 筆記錄,掃描 {2} 筆"), ["logs.insights.chart"] = new("Chart", "圖表"),
        ["logs.q.latest"] = new("Latest events", "最新事件"), ["logs.q.perStream"] = new("Events per stream", "每個串流的事件數"), ["logs.q.errors"] = new("Errors only", "只看錯誤"),
    });
}
