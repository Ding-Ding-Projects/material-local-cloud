using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Desktop.Features;

public enum PenKind { Pencil, Pen, Fineliner, Marker, Highlighter, Brush, FountainPen }

public readonly record struct DrawPoint(double X, double Y, double T);

/// <summary>One drawn stroke: the pen, colour, nominal width and the sampled points with their times in milliseconds.</summary>
public sealed class Stroke
{
    public PenKind Pen { get; init; }
    public string Colour { get; init; } = "#000000";
    public double Width { get; init; } = 4;
    public List<DrawPoint> Points { get; init; } = [];
}

/// <summary>The width a pen draws at one point of a stroke.</summary>
public static class Pens
{
    public static readonly IReadOnlyList<PenKind> All = Enum.GetValues<PenKind>();
    public static readonly IReadOnlyDictionary<PenKind, char> Shortcuts = new Dictionary<PenKind, char> { [PenKind.Pencil] = 'P', [PenKind.Pen] = 'N', [PenKind.Fineliner] = 'F', [PenKind.Marker] = 'M', [PenKind.Highlighter] = 'H', [PenKind.Brush] = 'B', [PenKind.FountainPen] = 'U' };
    public static char EraserShortcut => 'E';
    public static bool Thins(PenKind p) => p is PenKind.Pencil or PenKind.Pen or PenKind.Brush;

    /// <summary>Speed in pixels per millisecond and direction in radians (0 is right, counter-clockwise on screen y-up).</summary>
    public static double WidthAt(PenKind pen, double nominal, double speed, double direction) => pen switch
    {
        PenKind.Pencil => nominal * Math.Clamp(1.0 - speed * 0.35, 0.45, 1),
        PenKind.Pen => nominal * Math.Clamp(1.1 - speed * 0.5, 0.35, 1.1),
        PenKind.Brush => nominal * 1.6 * Math.Clamp(1.0 - speed * 0.55, 0.3, 1),
        PenKind.Fineliner => nominal * 0.6,
        PenKind.Marker => nominal * 2.0,
        PenKind.Highlighter => nominal * 4.0,
        PenKind.FountainPen => nominal * (0.45 + 0.55 * Math.Abs(Math.Sin(direction - Math.PI / 4))),
        _ => nominal,
    };

    public static double Opacity(PenKind pen) => pen == PenKind.Highlighter ? 0.35 : pen == PenKind.Marker ? 0.9 : 1;
}

/// <summary>Drawing rules with no drawing in them: locking, erasing, history, persistence and SVG export.</summary>
public sealed class DrawingModel
{
    public const int MaxStrokes = 5000;
    public const int MaxPointsPerStroke = 20000;
    public const int HistoryLimit = 200;
    public double Width { get; }
    public double Height { get; }
    private readonly List<Stroke> _strokes = [];
    private readonly Stack<List<Stroke>> _undo = new(); private readonly Stack<List<Stroke>> _redo = new();

    public DrawingModel(double width, double height) { Width = width; Height = height; }
    public IReadOnlyList<Stroke> Strokes => _strokes;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    private static List<Stroke> Clone(IEnumerable<Stroke> s) => s.Select(x => new Stroke { Pen = x.Pen, Colour = x.Colour, Width = x.Width, Points = [.. x.Points] }).ToList();
    private void Remember() { _undo.Push(Clone(_strokes)); if (_undo.Count > HistoryLimit) { var keep = _undo.Reverse().Skip(1).ToList(); _undo.Clear(); foreach (var k in keep) _undo.Push(k); } _redo.Clear(); }

    public bool Add(Stroke stroke)
    {
        if (stroke.Points.Count == 0 || _strokes.Count >= MaxStrokes) return false;
        if (stroke.Points.Count > MaxPointsPerStroke) stroke.Points.RemoveRange(MaxPointsPerStroke, stroke.Points.Count - MaxPointsPerStroke);
        Remember(); _strokes.Add(stroke); return true;
    }

    public bool Undo() { if (_undo.Count == 0) return false; _redo.Push(Clone(_strokes)); _strokes.Clear(); _strokes.AddRange(_undo.Pop()); return true; }
    public bool Redo() { if (_redo.Count == 0) return false; _undo.Push(Clone(_strokes)); _strokes.Clear(); _strokes.AddRange(_redo.Pop()); return true; }
    public void Clear() { if (_strokes.Count == 0) return; Remember(); _strokes.Clear(); }

    /// <summary>Snaps the end of a straight stroke to the nearest of eight directions from its start, keeping the length.</summary>
    public static DrawPoint LockDirection(DrawPoint start, DrawPoint end)
    {
        var dx = end.X - start.X; var dy = end.Y - start.Y; var len = Math.Sqrt(dx * dx + dy * dy); if (len == 0) return end;
        var step = Math.PI / 4; var angle = Math.Round(Math.Atan2(dy, dx) / step) * step;
        return new DrawPoint(start.X + Math.Cos(angle) * len, start.Y + Math.Sin(angle) * len, end.T);
    }

    /// <summary>Removes the part of every stroke inside the circle. A stroke cut in the middle becomes two strokes; one wholly inside disappears.</summary>
    public int Erase(double cx, double cy, double radius)
    {
        var affected = 0; var result = new List<Stroke>(); var r2 = radius * radius;
        foreach (var s in _strokes)
        {
            var run = new List<DrawPoint>(); var cut = false; var pieces = new List<List<DrawPoint>>();
            foreach (var p in s.Points)
            {
                var inside = (p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy) <= r2;
                if (inside) { cut = true; if (run.Count > 0) { pieces.Add(run); run = []; } } else run.Add(p);
            }
            if (run.Count > 0) pieces.Add(run);
            if (!cut) { result.Add(s); continue; }
            affected++;
            foreach (var piece in pieces) result.Add(new Stroke { Pen = s.Pen, Colour = s.Colour, Width = s.Width, Points = piece });
        }
        if (affected == 0) return 0;
        Remember(); _strokes.Clear(); _strokes.AddRange(result); return affected;
    }

    public string ToJson() => new JsonObject
    {
        ["schema"] = "material-local-cloud/drawing", ["version"] = 1, ["width"] = Width, ["height"] = Height,
        ["strokes"] = new JsonArray(_strokes.Select(s => (JsonNode)new JsonObject { ["pen"] = s.Pen.ToString(), ["colour"] = s.Colour, ["width"] = s.Width, ["points"] = new JsonArray(s.Points.Select(p => (JsonNode)new JsonArray(Math.Round(p.X, 2), Math.Round(p.Y, 2), Math.Round(p.T))).ToArray()) }).ToArray()),
    }.ToJsonString();

    public static DrawingModel? FromJson(string json)
    {
        if (json.Length > 32 * 1024 * 1024) return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || o["schema"]?.GetValue<string>() != "material-local-cloud/drawing" || o["version"]?.GetValue<int>() != 1) return null;
            var w = o["width"]!.GetValue<double>(); var h = o["height"]!.GetValue<double>(); if (w is <= 0 or > 20000 || h is <= 0 or > 20000) return null;
            var m = new DrawingModel(w, h);
            foreach (var n in (JsonArray)o["strokes"]!)
            {
                if (m._strokes.Count >= MaxStrokes) return null;
                var s = (JsonObject)n!; if (!Enum.TryParse<PenKind>(s["pen"]!.GetValue<string>(), out var pen) || !Enum.IsDefined(pen)) return null;
                var colour = s["colour"]!.GetValue<string>(); if (!ColourModel.TryParse(colour, out _)) return null;
                var width = s["width"]!.GetValue<double>(); if (width is <= 0 or > 200) return null;
                var points = new List<DrawPoint>(); foreach (var pn in (JsonArray)s["points"]!) { var a = (JsonArray)pn!; points.Add(new(a[0]!.GetValue<double>(), a[1]!.GetValue<double>(), a[2]!.GetValue<double>())); if (points.Count > MaxPointsPerStroke) return null; }
                m._strokes.Add(new Stroke { Pen = pen, Colour = colour, Width = width, Points = points });
            }
            return m;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException or InvalidCastException) { return null; }
    }

    /// <summary>Speed (px per ms) and direction at point i of a stroke.</summary>
    public static (double Speed, double Direction) Motion(IReadOnlyList<DrawPoint> p, int i)
    {
        if (p.Count < 2) return (0, 0);
        var a = p[Math.Max(i - 1, 0)]; var b = p[Math.Min(i + 1, p.Count - 1)];
        var dx = b.X - a.X; var dy = b.Y - a.Y; var dt = Math.Max(b.T - a.T, 1);
        return (Math.Sqrt(dx * dx + dy * dy) / dt, Math.Atan2(-dy, dx));
    }

    /// <summary>The width at each point of a stroke, for drawing and for export.</summary>
    public static double[] Widths(Stroke s) => Enumerable.Range(0, s.Points.Count).Select(i => { var (sp, dir) = Motion(s.Points, i); return Math.Max(0.5, Pens.WidthAt(s.Pen, s.Width, sp, dir)); }).ToArray();

    /// <summary>Outline of a stroke as a polygon (left side then right side), so SVG and screen show the same shape.</summary>
    public static List<(double X, double Y)> Outline(Stroke s)
    {
        var w = Widths(s); var left = new List<(double, double)>(); var right = new List<(double, double)>();
        for (var i = 0; i < s.Points.Count; i++)
        {
            var a = s.Points[Math.Max(i - 1, 0)]; var b = s.Points[Math.Min(i + 1, s.Points.Count - 1)];
            var dx = b.X - a.X; var dy = b.Y - a.Y; var len = Math.Sqrt(dx * dx + dy * dy); if (len == 0) { dx = 1; dy = 0; len = 1; }
            var nx = -dy / len * w[i] / 2; var ny = dx / len * w[i] / 2;
            left.Add((s.Points[i].X + nx, s.Points[i].Y + ny)); right.Add((s.Points[i].X - nx, s.Points[i].Y - ny));
        }
        right.Reverse(); left.AddRange(right); return left;
    }

    public string ToSvg()
    {
        var inv = CultureInfo.InvariantCulture; var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"").Append(Width.ToString("0.##", inv)).Append("\" height=\"").Append(Height.ToString("0.##", inv)).Append("\" viewBox=\"0 0 ").Append(Width.ToString("0.##", inv)).Append(' ').Append(Height.ToString("0.##", inv)).Append("\">\n");
        foreach (var s in _strokes)
        {
            ColourModel.TryParse(s.Colour, out var c); var pts = Outline(s);
            sb.Append("<path fill=\"").Append(c.Hex()).Append("\" fill-opacity=\"").Append(Pens.Opacity(s.Pen).ToString("0.##", inv)).Append("\" stroke=\"").Append(c.Hex()).Append("\" stroke-opacity=\"").Append(Pens.Opacity(s.Pen).ToString("0.##", inv)).Append("\" stroke-linejoin=\"round\" stroke-width=\"0.5\" d=\"M");
            sb.Append(string.Join(" L", pts.Select(p => p.X.ToString("0.##", inv) + " " + p.Y.ToString("0.##", inv)))).Append(" Z\"/>\n");
        }
        return sb.Append("</svg>\n").ToString();
    }
}
