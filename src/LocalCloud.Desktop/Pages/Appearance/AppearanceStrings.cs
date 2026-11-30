using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Appearance;

internal static class AppearanceStrings
{
    private static readonly (string Id, string En, string Yue)[] Elements =
    [
        ("Bg", "Page background", "頁面背景"), ("S0", "Surface 0 (lowest)", "表面 0（最低）"), ("S1", "Surface 1 (cards)", "表面 1（卡片）"), ("S2", "Surface 2 (fields)", "表面 2（欄位）"), ("S3", "Surface 3", "表面 3"), ("S4", "Surface 4 (highest)", "表面 4（最高）"),
        ("Tx", "Text", "文字"), ("Dim", "Secondary text", "次要文字"), ("Mut", "Muted text", "淡化文字"), ("Ln", "Outline", "外框"), ("Ln2", "Strong outline", "粗外框"),
        ("Accent", "Accent", "強調色"), ("OnAccent", "Text on accent", "強調色上的文字"), ("AccentContainer", "Accent container", "強調色容器"), ("OnAccentContainer", "Text on accent container", "強調色容器上的文字"),
        ("Good", "Success", "成功"), ("Warn", "Warning", "警告"), ("Bad", "Error", "錯誤"), ("Info", "Information", "資訊"), ("Link", "Link", "連結"), ("Sel", "Selection", "選取"), ("SelLn", "Selection outline", "選取外框"), ("OnSel", "Text on selection", "選取上的文字"), ("Gb", "Top bar", "頂部列"),
    ];

    public static IReadOnlyDictionary<string, Str> All { get; } = Build();

    private static Dictionary<string, Str> Build()
    {
        var d = new Dictionary<string, Str>
        {
            ["ap.title"] = new("Appearance editor", "外觀編輯器"),
            ["ap.help"] = new("Theme, accent, density, fonts and the colour of every theme element, with a live contrast check. Changes apply at once and are saved.", "主題、強調色、密度、字型，以及每個主題元素的顏色，並即時檢查對比度。變更立即生效並會保存。", "Repaint the whole house, then check you can still read the signs."),
            ["ap.base"] = new("Theme", "主題"), ["ap.theme"] = new("Theme mode", "主題模式"), ["ap.light"] = new("Light", "淺色"), ["ap.dark"] = new("Dark", "深色"), ["ap.system"] = new("Follow Windows", "跟隨 Windows"),
            ["ap.accent"] = new("Accent colour (hex)", "強調色（十六進位）"), ["ap.highContrast"] = new("High contrast", "高對比"), ["ap.densityLabel"] = new("Density", "密度"),
            ["ap.density.compact"] = new("Compact", "緊湊"), ["ap.density.comfortable"] = new("Comfortable", "舒適"), ["ap.density.spacious"] = new("Spacious", "寬鬆"),
            ["ap.fonts"] = new("Fonts", "字型"), ["ap.fontsNote"] = new("Font and density choices are saved. The window applies them when it adopts the appearance settings; until then they are stored only.", "字型和密度選擇會保存。視窗採用外觀設定後才會套用；在此之前只作儲存。"),
            ["ap.sans"] = new("Interface font", "介面字型"), ["ap.mono"] = new("Code font", "程式碼字型"), ["ap.badFont"] = new("A font name may use letters, digits, spaces, dots, dashes and commas (80 characters).", "字型名稱只可用字母、數字、空格、點、連字號和逗號（80 字以內）。"),
            ["ap.elements"] = new("Theme elements", "主題元素"), ["ap.elementsHelp"] = new("Type a hex colour (#RRGGBB) to recolour one element. Reset puts the theme colour back.", "輸入十六進位顏色（#RRGGBB）即可重新著色一個元素。重設會還原主題顏色。"),
            ["ap.bad"] = new("Not a valid colour.", "不是有效的顏色。"), ["ap.reset"] = new("Reset", "重設"), ["ap.resetAll"] = new("Reset appearance", "重設外觀"),
            ["ap.export"] = new("Export JSON", "匯出 JSON"), ["ap.import"] = new("Import JSON", "匯入 JSON"), ["ap.imported"] = new("Appearance imported.", "已匯入外觀。"), ["ap.refused"] = new("File refused ({0}); nothing was changed.", "檔案被拒絕（{0}），沒有任何改動。"),
            ["ap.contrast"] = new("Contrast check", "對比度檢查"), ["ap.pass"] = new("PASS", "合格"), ["ap.fail"] = new("FAIL", "不合格"),
        };
        foreach (var (id, en, yue) in Elements) d["ap.el." + id] = new Str(en, yue);
        return d;
    }
}
