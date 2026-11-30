using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Pages.Drawing;

internal static class DrawingStrings
{
    public static IReadOnlyDictionary<string, Str> All { get; } = new Dictionary<string, Str>
    {
        ["dr.title"] = new("Drawing", "繪圖"),
        ["dr.help"] = new("Draw on a blank board or on a picture with seven pens and an eraser. Hold Shift for a straight line in eight directions. Export exactly what you see as SVG or PNG.", "在空白畫板或圖片上用七種筆和橡皮擦繪圖。按住 Shift 可畫八個方向的直線。可將所見內容匯出為 SVG 或 PNG。", "Scribble responsibly."),
        ["dr.local"] = new("Drawings stay on this computer and are saved as you draw.", "繪圖只留在這部電腦，並會隨繪畫自動儲存。"),
        ["dr.pen.Pencil"] = new("Pencil", "鉛筆"), ["dr.pen.Pen"] = new("Pen", "原子筆"), ["dr.pen.Fineliner"] = new("Fineliner", "針筆"), ["dr.pen.Marker"] = new("Marker", "麥克筆"), ["dr.pen.Highlighter"] = new("Highlighter", "螢光筆"), ["dr.pen.Brush"] = new("Brush", "毛筆"), ["dr.pen.FountainPen"] = new("Fountain pen", "鋼筆"),
        ["dr.eraser"] = new("Eraser", "橡皮擦"), ["dr.colour"] = new("Colour", "顏色"), ["dr.size"] = new("Size", "大小"), ["dr.undo"] = new("Undo", "復原"), ["dr.redo"] = new("Redo", "重做"), ["dr.minimise"] = new("Minimise", "縮小"), ["dr.back"] = new("Back", "返回"),
        ["dr.hex"] = new("Hex colour", "十六進位顏色"), ["dr.penSize"] = new("Pen size", "筆的大小"), ["dr.eraserSize"] = new("Eraser size", "橡皮擦大小"), ["dr.expand"] = new("Show the toolbar", "顯示工具列"),
        ["dr.clear"] = new("Clear", "清除"), ["dr.clearTitle"] = new("Clear the drawing", "清除繪圖"), ["dr.clearWarn"] = new("This removes every stroke of the saved drawing.", "這會移除已儲存繪圖的所有筆劃。"), ["dr.strokes"] = new("Strokes", "筆劃"), ["dr.cleared"] = new("The drawing was cleared.", "繪圖已清除。"), ["dr.kept"] = new("Nothing was cleared.", "沒有清除任何東西。"),
        ["dr.open"] = new("Draw on a picture", "在圖片上繪圖"), ["dr.tooBig"] = new("That picture is larger than 32 MB.", "該圖片超過 32 MB。"), ["dr.pictureOpen"] = new("Picture loaded. Your earlier strokes were replaced by a new board.", "已載入圖片。先前的筆劃已由新畫板取代。"), ["dr.badImage"] = new("That file could not be read as a picture.", "無法將該檔案當作圖片讀取。"),
        ["dr.svg"] = new("Export SVG", "匯出 SVG"), ["dr.png"] = new("Export PNG {0}x", "匯出 PNG {0} 倍"),
    };
}
