using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.LogoStudio;

internal static class LogoStudioStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["lg.title"] = new("Logo studio", "標誌工作室"),
        ["lg.help"] = new("Pick a preset or your own picture, frame it, see it at real sizes and activate it. The picture is read on this computer and never sent anywhere.", "選擇預設或自己的圖片，調整構圖，查看實際尺寸再啟用。圖片只在這部電腦讀取，不會傳送到任何地方。", "Give the app a face."),
        ["lg.local"] = new("Pictures are checked and converted locally. A bad picture never replaces the logo you already have.", "圖片在本機檢查和轉換。有問題的圖片不會取代你現有的標誌。"),
        ["lg.presets"] = new("Presets", "預設"), ["lg.preset.cloud"] = new("Cloud", "雲"), ["lg.preset.stack"] = new("Stack", "層疊"), ["lg.preset.key"] = new("Key", "鑰匙"), ["lg.preset.hex"] = new("Hexagon", "六邊形"),
        ["lg.upload"] = new("Use my own picture", "使用我的圖片"), ["lg.pick"] = new("Choose a preset or a picture first.", "請先選擇預設或圖片。"), ["lg.source"] = new("Using: {0}", "使用中：{0}"),
        ["lg.fit"] = new("Fit", "貼合方式"), ["lg.contain"] = new("Whole picture", "完整顯示"), ["lg.cover"] = new("Fill the square", "填滿方形"), ["lg.zoom"] = new("Zoom", "縮放"), ["lg.focalX"] = new("Focus left to right", "焦點左右"), ["lg.focalY"] = new("Focus top to bottom", "焦點上下"),
        ["lg.safe"] = new("Safe margin", "安全邊距"), ["lg.background"] = new("Background colour", "背景顏色"), ["lg.preview"] = new("Preview at real sizes", "實際尺寸預覽"), ["lg.previewAt"] = new("Preview at {0} pixels", "{0} 像素預覽"),
        ["lg.badOption"] = new("That setting is not valid: {0}", "此設定無效：{0}"),
        ["lg.loss.small-source"] = new("The picture is small and will look soft at large sizes.", "圖片較小，放大時會偏模糊。"), ["lg.loss.cropped"] = new("The picture is not square, so the edges are cropped.", "圖片不是方形，邊緣會被裁切。"), ["lg.loss.zoomed"] = new("Zoom crops part of the picture.", "縮放會裁掉部分圖片。"), ["lg.loss.opaque-background"] = new("An opaque background replaces any transparency.", "不透明背景會取代透明部分。"),
        ["lg.apply"] = new("Activate this logo", "啟用此標誌"), ["lg.applied"] = new("Logo saved to {0}", "標誌已儲存至 {0}"), ["lg.applyFailed"] = new("The logo was not changed: {0}", "標誌沒有改變：{0}"), ["lg.reset"] = new("Reset to default", "還原預設"), ["lg.resetDone"] = new("Custom logo removed.", "已移除自訂標誌。"),
        ["lg.active"] = new("Active logo", "目前標誌"), ["lg.noActive"] = new("No custom logo is active.", "目前沒有自訂標誌。"),
        ["lg.invalid.empty"] = new("The file is empty.", "檔案是空的。"), ["lg.invalid.too-large"] = new("The picture is larger than 5 MB.", "圖片超過 5 MB。"), ["lg.invalid.unsupported"] = new("Only PNG, JPEG, BMP and GIF pictures are supported.", "只支援 PNG、JPEG、BMP 和 GIF 圖片。"),
        ["lg.invalid.mismatch"] = new("The file name says one type but the contents are another.", "檔名顯示的類型與內容不符。"), ["lg.invalid.mismatch-size"] = new("The picture header and the picture disagree.", "圖片標頭與內容不一致。"), ["lg.invalid.corrupt"] = new("The picture is damaged or unreadable.", "圖片已損毀或無法讀取。"),
        ["lg.invalid.too-many-pixels"] = new("The picture has too many pixels (limit 8192 per side and 24 million in all).", "圖片像素過多（每邊上限 8192，總數上限 2400 萬）。"), ["lg.invalid.animated"] = new("Animated pictures are not accepted.", "不接受動畫圖片。"),
    };
}
