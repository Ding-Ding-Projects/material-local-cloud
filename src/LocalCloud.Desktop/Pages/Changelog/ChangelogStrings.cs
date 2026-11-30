using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Changelog;

internal static class ChangelogStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["cl.title"] = new("Changelog", "更新紀錄"),
        ["cl.help"] = new("What changed, straight from the git history: original commit subjects, grouped under the tag that first contains them. Search with a pattern, filter by date, export as Markdown.", "直接取自 git 歷史的更新內容：原始提交標題，按首次包含它們的標籤分組。可用模式搜尋、按日期篩選並匯出為 Markdown。", "The honest diary of every change, copied from git and not tidied up."),
        ["cl.search"] = new("Search changes", "搜尋更新"), ["cl.searchHint"] = new("Subject, category, version, date or commit", "標題、類別、版本、日期或提交"),
        ["cl.from"] = new("From date", "開始日期"), ["cl.to"] = new("To date", "結束日期"), ["cl.fromGit"] = new("Read git history", "讀取 git 歷史"), ["cl.open"] = new("Open changelog file", "開啟更新紀錄檔"),
        ["cl.copyMd"] = new("Copy as Markdown", "複製為 Markdown"), ["cl.saveMd"] = new("Save Markdown", "儲存 Markdown"), ["cl.shown"] = new("Showing {0} of {1} changes", "顯示 {0} / {1} 項更新"),
        ["cl.none"] = new("No changelog is loaded. Read the git history of this checkout or open a changelog file.", "尚未載入更新紀錄。請讀取此檢出的 git 歷史或開啟更新紀錄檔。"),
        ["cl.noGit"] = new("Git history is not available here (no checkout or git not installed).", "此處無法使用 git 歷史（沒有檢出或未安裝 git）。"), ["cl.badRange"] = new("The date range is not valid. Use yyyy-mm-dd and a start not after the end.", "日期範圍無效。請使用 yyyy-mm-dd，且開始日期不可晚於結束日期。"),
        ["cl.copySha"] = new("Copy commit id", "複製提交編號"),
        ["cl.cat.added"] = new("Added", "新增"), ["cl.cat.changed"] = new("Changed", "變更"), ["cl.cat.fixed"] = new("Fixed", "修正"), ["cl.cat.removed"] = new("Removed", "移除"), ["cl.cat.documentation"] = new("Documentation", "文件"), ["cl.cat.other"] = new("Other", "其他"),
    };
}
