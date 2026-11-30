using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Colour;

internal static class ColourStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["col.title"] = new("Colour tools", "顏色工具"),
        ["col.help"] = new("Pick any colour (not a fixed list), translate it between hex, RGB, HSL, HSV, CMYK, OKLab and OKLCH, check its contrast and build palettes.", "選取任何顏色（不限於固定清單），在十六進位、RGB、HSL、HSV、CMYK、OKLab 與 OKLCH 之間轉換，檢查對比度並建立配色。", "Every colour there is, plus a ruler for how readable it is."),
        ["col.input"] = new("Colour", "顏色"), ["col.inputHint"] = new("Hex, a CSS name, rgb(), hsl(), hsv(), cmyk(), oklab() or oklch()", "十六進位、CSS 名稱、rgb()、hsl()、hsv()、cmyk()、oklab() 或 oklch()"),
        ["col.swatch"] = new("Colour preview", "顏色預覽"), ["col.red"] = new("Red", "紅"), ["col.green"] = new("Green", "綠"), ["col.blue"] = new("Blue", "藍"), ["col.alpha"] = new("Opacity", "不透明度"),
        ["col.bad"] = new("Not a colour this tool understands.", "此工具無法識別這個顏色。"), ["col.save"] = new("Save colour", "儲存顏色"), ["col.translate"] = new("Translate", "轉換"), ["col.copy"] = new("Copy", "複製"),
        ["col.contrast"] = new("Contrast", "對比度"), ["col.background"] = new("Background colour", "背景顏色"), ["col.fix"] = new("Make it readable", "調到可閱讀"), ["col.sample"] = new("Sample text", "樣本文字"),
        ["col.ratio"] = new("Ratio {0}:1", "對比 {0}:1"), ["col.pass"] = new("pass", "合格"), ["col.fail"] = new("fail", "不合格"), ["col.large"] = new("large text", "大字"),
        ["col.palette"] = new("Palette", "配色"), ["col.paletteKind"] = new("Palette type", "配色類型"), ["col.use"] = new("Use", "使用"), ["col.saved"] = new("Saved colours", "已儲存顏色"),
        ["col.none"] = new("No saved colours yet. There is no limit on how many you keep.", "尚未儲存顏色。可儲存的數量沒有上限。"), ["col.remove"] = new("Remove", "移除"), ["col.removeHint"] = new("Right-click a saved colour to remove it.", "對已儲存的顏色按右鍵即可移除。"),
    };
}
