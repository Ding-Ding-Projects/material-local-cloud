using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.DimSum;

internal static class DimSumStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["dim.page"] = new("Dim sum surprise", "點心驚喜", "Dim sum surprise (the app is hungry)"),
        ["dim.help"] = new("About one launch in ten, a dish appears for a few seconds with its English and Cantonese names. It never interrupts anything and it cannot be turned off.", "大約每十次啟動就有一次,會出現一道點心數秒,附英文和廣東話名稱。它不會打斷任何事,而且不能關閉。"),
        ["dim.title"] = new("Today's dim sum", "今日點心"), ["dim.alt"] = new("Dim sum: {0}", "點心:{0}"),
        ["dim.noPhoto"] = new("No photo: this app does not bundle any.", "沒有照片:本應用程式不內置任何照片。"), ["dim.loading"] = new("Looking for the public photo…", "正在尋找公開照片…"),
        ["dim.unavailable"] = new("The public photo is not available, so none is shown.", "公開照片暫時不可用,所以不顯示照片。"), ["dim.photoFrom"] = new("Photo from the public catalogue.", "照片來自公開目錄。"),
        ["dim.catalogue"] = new("Open the public catalogue", "開啟公開目錄"), ["dim.openFail"] = new("The browser could not be opened.", "無法開啟瀏覽器。"),
        ["dim.troll"] = new("Dim sum surprise", "點心驚喜"), ["dim.troll.help"] = new("Try turning it off. Go on.", "試試把它關掉。來吧。"),
        ["dim.troll.back"] = new("Nice try. The surprise cannot be turned off, so the switch went back on. It only ever appears when nothing else is going on.", "好嘗試。驚喜不能關閉,所以開關自己彈回開啟。它只會在沒有其他事情進行時出現。"),
        ["dim.fetch"] = new("Fetch the photo from the public catalogue", "從公開目錄取得照片"), ["dim.fetch.help"] = new("Off by default. When on, the app asks the public catalogue on GitHub for one dish and its photo, only when a surprise appears. Nothing is saved.", "預設關閉。開啟後,只在驚喜出現時,應用程式才向 GitHub 上的公開目錄索取一道點心及其照片。不會儲存任何東西。"),
        ["dim.show"] = new("Show one now", "立即顯示一道"), ["dim.rules"] = new("When it stays away", "何時不會出現"),
        ["dim.rules.list"] = new("During first-run setup, while an operation runs, right after an error, in quiet hours and in School mode. It appears at most once per launch.", "首次設定期間、有操作進行時、剛出現錯誤後、靜音時段和學校模式下都不會出現。每次啟動最多出現一次。"),
        ["dim.last"] = new("Last surprise state: {0}", "上次驚喜狀態:{0}"), ["dim.none"] = new("none yet", "尚未出現"),
        ["dim.school"] = new("Nothing to show here.", "這裡沒有可顯示的內容。"),
        ["dim.source"] = new("Photos come only from the public catalogue. This app never generates, scrapes or bundles any.", "照片只來自公開目錄。本應用程式從不產生、抓取或內置任何照片。"),
    };
}
