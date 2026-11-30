using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme.Controls;

/// <summary>Strings for the shared console controls. Registered once by the shell.</summary>
public static class ControlStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["ctl.info"] = new("Info", "資訊"),
        ["tbl.columns"] = new("Table preferences", "表格偏好設定"),
        ["tbl.visibleColumns"] = new("Visible columns", "顯示的欄位"),
        ["tbl.pageSize"] = new("Rows per page", "每頁列數"),
        ["tbl.selectAll"] = new("Select all rows on this page", "選取此頁所有列"),
        ["tbl.selectRow"] = new("Select {0}", "選取 {0}"),
        ["tbl.refresh"] = new("Refresh", "重新整理"),
        ["tbl.actions"] = new("Actions", "動作"),
        ["tbl.prev"] = new("Previous page", "上一頁"),
        ["tbl.next"] = new("Next page", "下一頁"),
        ["tbl.page"] = new("Page {0}", "第 {0} 頁"),
        ["tbl.empty"] = new("Nothing here yet.", "暫時沒有項目。"),
        ["tbl.noMatch"] = new("No item matches the filter.", "沒有符合篩選的項目。"),
        ["tbl.loading"] = new("Loading", "載入中"),
        ["tbl.error"] = new("This list could not be loaded.", "無法載入此清單。"),
        ["tbl.retry"] = new("Try again", "再試一次"),
        ["tbl.selected"] = new("{0} selected", "已選取 {0} 項"),
        ["tbl.sortBy"] = new("Sort by {0}", "按 {0} 排序"),
        ["tbl.reset"] = new("Reset to default", "還原預設"),
        ["wiz.back"] = new("Back", "上一步"),
        ["wiz.next"] = new("Next", "下一步"),
        ["wiz.cancel"] = new("Cancel", "取消"),
        ["wiz.step"] = new("Step {0} of {1}", "第 {0} 步,共 {1} 步"),
        ["wiz.working"] = new("Working", "處理中"),
        ["flash.dismiss"] = new("Dismiss message", "關閉訊息"),
        ["tag.key"] = new("Key", "鍵"), ["tag.value"] = new("Value", "值"),
        ["tag.add"] = new("Add tag", "新增標籤"), ["tag.remove"] = new("Remove tag {0}", "移除標籤 {0}"),
        ["tag.none"] = new("No tags.", "沒有標籤。"),
        ["st.good"] = new("Available", "可用"), ["st.warn"] = new("Needs attention", "需要留意"), ["st.bad"] = new("Failed", "失敗"),
        ["st.info"] = new("In progress", "進行中"), ["st.stopped"] = new("Stopped", "已停止"),
        ["split.close"] = new("Close the details panel", "關閉詳情面板"),
        ["split.resize"] = new("Resize the details panel", "調整詳情面板大小"),
        ["super.title"] = new("Confirm with two keys", "用兩把鑰匙確認"),
        ["super.keyA"] = new("Key A", "鑰匙 A"), ["super.keyB"] = new("Key B", "鑰匙 B"),
        ["super.turned"] = new("Turned", "已轉動"), ["super.turn"] = new("Turn this key", "轉動這把鑰匙"),
        ["super.emergency"] = new("Emergency exit", "緊急退出"),
        ["super.startOver"] = new("Start over", "重新開始"),
        ["super.keysCount"] = new("{0} of 2 keys turned, in any order", "已轉動 {0} / 2 把鑰匙,次序不限"),
        ["super.hintLocked"] = new("Turn both keys to unlock the slider", "轉動兩把鑰匙以解鎖滑桿"),
        ["super.hintReady"] = new("Drag the slider all the way to the end", "把滑桿拖到盡頭"),
        ["super.hintRelease"] = new("Release to confirm", "放開即確認"),
        ["super.running"] = new("Working on it", "處理中"),
        ["super.done"] = new("Done", "完成"),
        ["super.failed"] = new("It did not work", "未能完成"),
        ["super.close"] = new("Close", "關閉"),
        ["super.sliderName"] = new("Confirmation slider", "確認滑桿"),
        ["super.sliderHelp"] = new("Press Right arrow or End to move the slider; Space or Enter confirms at the end.", "按向右鍵或 End 移動滑桿;到盡頭後按空白鍵或 Enter 確認。"),
    };
}
