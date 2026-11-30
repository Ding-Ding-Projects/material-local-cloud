using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Accessibility;

internal static class AccessibilityStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["acc.page"] = new("Accessibility", "無障礙", "Accessibility (make it fit you)"),
        ["acc.help"] = new("Text size, line spacing, a friendlier font, colour filters, a strong focus ring and high contrast. Changes show at once and are kept.", "文字大小、行距、較易讀的字型、色彩濾鏡、明顯的焦點框和高對比。變更即時生效並會保留。"),
        ["acc.menu"] = new("Accessibility menu", "無障礙選單"), ["acc.cmd.menu"] = new("Open the accessibility menu", "開啟無障礙選單"), ["acc.cmd.contrast"] = new("Toggle high contrast", "切換高對比"),
        ["acc.close"] = new("Close", "關閉"),
        ["acc.text"] = new("Text", "文字"), ["acc.sample"] = new("The quick brown fox jumps over the lazy dog. 呢段文字會跟住你揀嘅大小同行距改變。", "The quick brown fox jumps over the lazy dog. 這段文字會跟著你選的大小和行距改變。"),
        ["acc.size"] = new("Text size", "文字大小"), ["acc.size.default"] = new("{0} (default)", "{0}(預設)"),
        ["acc.size.help"] = new("Scales the whole window, so text and the space around it grow together. 12 to 22 points, 13 is the default.", "整個視窗等比放大,文字和周圍空間一起變大。12 至 22 點,預設 13。"),
        ["acc.line"] = new("Line spacing", "行距"), ["acc.line.help"] = new("More space between lines of text. 1 is the normal spacing.", "文字行與行之間更多空間。1 是正常行距。"),
        ["acc.dyslexia"] = new("Dyslexia-friendly text", "易讀字型"),
        ["acc.dyslexia.help"] = new("Uses a wide, clear font and at least 1.5 times line spacing. Code and technical text keep their own font.", "使用寬闊清晰的字型,行距至少 1.5 倍。程式碼和技術文字保留原本字型。"),
        ["acc.colour"] = new("Colour", "顏色"), ["acc.contrast"] = new("High contrast", "高對比"),
        ["acc.contrast.help"] = new("Pure black and white text and borders with a bold accent.", "純黑白文字和邊框,配以鮮明的強調色。"),
        ["acc.filterLabel"] = new("Colour filter", "色彩濾鏡"), ["acc.filter.help"] = new("Changes the colours of the app itself to suit a type of colour vision, or to grayscale or inverted. Pictures such as QR codes keep their own colours.", "改變應用程式本身的顏色以配合某種色覺,或轉為灰階或反相。QR 碼等圖片保留原色。"),
        ["acc.filter.none"] = new("None", "無"), ["acc.filter.grayscale"] = new("Grayscale", "灰階"), ["acc.filter.protanopia"] = new("Protanopia", "紅色盲"), ["acc.filter.deuteranopia"] = new("Deuteranopia", "綠色盲"), ["acc.filter.tritanopia"] = new("Tritanopia", "藍色盲"), ["acc.filter.invert"] = new("Invert", "反相"),
        ["acc.focusTitle"] = new("Keyboard focus", "鍵盤焦點"), ["acc.focus"] = new("Strong focus ring", "明顯焦點框"),
        ["acc.focus.help"] = new("Draws a thick ring in the accent colour around whatever has keyboard focus.", "在鍵盤焦點所在處畫上一圈粗的強調色框。"),
        ["acc.focusWidth"] = new("Ring thickness", "焦點框粗細"), ["acc.focusWidth.help"] = new("In pixels: 2, 3, 4 or 6.", "以像素計:2、3、4 或 6。"),
        ["acc.more"] = new("More", "更多"), ["acc.motion"] = new("Reduce motion", "減少動態"), ["acc.motion.help"] = new("Stops animations. Windows reduced motion is always respected as well.", "停止動畫。Windows 的減少動態設定也會一併遵守。"),
        ["acc.button"] = new("Show the accessibility button", "顯示無障礙按鈕"), ["acc.button.help"] = new("A round button at the right edge that opens this menu. Ctrl+Alt+A opens it too.", "右側邊緣的圓形按鈕,可開啟此選單。Ctrl+Alt+A 也可開啟。"),
        ["acc.reset"] = new("Reset accessibility settings", "重設無障礙設定"), ["acc.resetDone"] = new("Accessibility settings were reset.", "無障礙設定已重設。"),
    };
}
