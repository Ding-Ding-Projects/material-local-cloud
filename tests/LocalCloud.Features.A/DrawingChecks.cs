using System.Xml.Linq;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class DrawingChecks
{
    private static Stroke Line(PenKind pen, double speed, double y = 10) => new() { Pen = pen, Width = 10, Colour = "#112233", Points = Enumerable.Range(0, 20).Select(i => new DrawPoint(i * speed * 10, y, i * 10)).ToList() };

    public static Task Run(Action<string, bool> check)
    {
        var slow = DrawingModel.Widths(Line(PenKind.Pen, 0.05)); var fast = DrawingModel.Widths(Line(PenKind.Pen, 2));
        check("drawing: pen, pencil and brush thin as the stroke speeds up", Pens.All.Where(Pens.Thins).All(p => DrawingModel.Widths(Line(p, 2))[5] < DrawingModel.Widths(Line(p, 0.05))[5]) && fast[5] < slow[5]);
        check("drawing: fineliner and highlighter keep a constant width", new[] { PenKind.Fineliner, PenKind.Highlighter }.All(p => DrawingModel.Widths(Line(p, 0.05))[5] == DrawingModel.Widths(Line(p, 2))[5]));
        var right = new Stroke { Pen = PenKind.FountainPen, Width = 10, Points = [new(0, 0, 0), new(10, 0, 10), new(20, 0, 20)] }; var diag = new Stroke { Pen = PenKind.FountainPen, Width = 10, Points = [new(0, 0, 0), new(10, -10, 10), new(20, -20, 20)] };
        check("drawing: fountain pen width depends on the direction", Math.Abs(DrawingModel.Widths(right)[1] - DrawingModel.Widths(diag)[1]) > 1);
        check("drawing: each pen draws a different width profile", Pens.All.Select(p => Math.Round(DrawingModel.Widths(Line(p, 0.3))[5], 3)).Distinct().Count() >= 5);
        check("drawing: every pen and the eraser has a distinct shortcut", Pens.Shortcuts.Values.Append(Pens.EraserShortcut).Distinct().Count() == 8 && Pens.Shortcuts.Count == 7);
        var locked = DrawingModel.LockDirection(new(0, 0, 0), new(100, 10, 5));
        check("drawing: Shift locks to the nearest of eight directions and keeps the length", Math.Abs(locked.Y) < 1e-9 && Math.Abs(locked.X - Math.Sqrt(100 * 100 + 10 * 10)) < 1e-9);
        var d = DrawingModel.LockDirection(new(0, 0, 0), new(50, 55, 5)); check("drawing: a near-diagonal snaps to exactly 45 degrees", Math.Abs(d.X - d.Y) < 1e-9);
        check("drawing: locking a zero-length drag is safe", DrawingModel.LockDirection(new(1, 1, 0), new(1, 1, 0)) == new DrawPoint(1, 1, 0));

        var m = new DrawingModel(400, 300); m.Add(Line(PenKind.Pen, 1)); m.Add(Line(PenKind.Marker, 1, 100));
        check("drawing: undo and redo", m.Strokes.Count == 2 && m.Undo() && m.Strokes.Count == 1 && m.Redo() && m.Strokes.Count == 2 && !m.Redo());
        m.Undo(); m.Add(Line(PenKind.Pencil, 1, 200)); check("drawing: a new stroke clears the redo history", !m.CanRedo);
        var before = m.Strokes.Count; var hit = m.Erase(50, 10, 15);
        check("drawing: erasing cuts part of a stroke into two and keeps the rest", hit == 1 && m.Strokes.Count == before + 1 && m.Strokes.All(s => s.Points.All(p => (p.X - 50) * (p.X - 50) + (p.Y - 10) * (p.Y - 10) > 225)));
        check("drawing: erasing is undoable", m.Undo() && m.Strokes.Count == before);
        check("drawing: erasing empty space changes nothing and records nothing", m.Erase(390, 290, 5) == 0 && m.Strokes.Count == before);
        var whole = new DrawingModel(100, 100); whole.Add(new Stroke { Points = [new(5, 5, 0), new(6, 6, 1)] });
        check("drawing: a stroke wholly inside the eraser disappears", whole.Erase(5, 5, 20) == 1 && whole.Strokes.Count == 0);
        m.Clear(); check("drawing: clear is undoable", m.Strokes.Count == 0 && m.Undo() && m.Strokes.Count == before);
        var big = new DrawingModel(10, 10); var n = 0; while (big.Add(Line(PenKind.Pen, 1))) { if (++n > DrawingModel.MaxStrokes + 5) break; }
        check("drawing: the stroke count is bounded", n == DrawingModel.MaxStrokes);
        var long1 = new Stroke { Points = Enumerable.Range(0, DrawingModel.MaxPointsPerStroke + 500).Select(i => new DrawPoint(i, i, i)).ToList() }; var cap = new DrawingModel(10, 10); cap.Add(long1);
        check("drawing: points per stroke are bounded", cap.Strokes[0].Points.Count == DrawingModel.MaxPointsPerStroke);

        var json = m.ToJson(); var back = DrawingModel.FromJson(json);
        check("drawing: saves and restores every stroke", back is not null && back.Strokes.Count == m.Strokes.Count && back.Strokes[0].Pen == m.Strokes[0].Pen && back.Strokes[0].Colour == "#112233" && back.Width == 400);
        check("drawing: a bad or hostile file is refused whole", DrawingModel.FromJson("nope") is null && DrawingModel.FromJson("{\"schema\":\"x\"}") is null && DrawingModel.FromJson(json.Replace("\"Pen\"", "\"Laser\"")) is null && DrawingModel.FromJson(json.Replace("#112233", "zzz")) is null && DrawingModel.FromJson(json.Replace("\"width\":400", "\"width\":9999999")) is null);

        var svg = m.ToSvg(); var doc = XDocument.Parse(svg); XNamespace ns = "http://www.w3.org/2000/svg";
        check("drawing: SVG is well formed with one path per stroke and the same size", doc.Root!.Name == ns + "svg" && doc.Descendants(ns + "path").Count() == m.Strokes.Count && doc.Root.Attribute("width")!.Value == "400");
        check("drawing: SVG shows exactly what is left after erasing", new Func<bool>(() => { var e = new DrawingModel(400, 300); e.Add(Line(PenKind.Pen, 1)); var full = XDocument.Parse(e.ToSvg()).Descendants(ns + "path").Count(); e.Erase(100, 10, 15); return XDocument.Parse(e.ToSvg()).Descendants(ns + "path").Count() == full + 1; })());
        check("drawing: highlighter is translucent in the export", XDocument.Parse(new Func<string>(() => { var h = new DrawingModel(10, 10); h.Add(Line(PenKind.Highlighter, 0.1)); return h.ToSvg(); })()).Descendants(ns + "path").First().Attribute("fill-opacity")!.Value == "0.35");
        // PNG export through the real renderer: size scales and the pixels carry the drawing
        System.Threading.Tasks.Task.Run(() =>
        {
            var sta = new Thread(() =>
            {
                var model = new DrawingModel(120, 80); model.Add(new Stroke { Pen = PenKind.Marker, Colour = "#FF0000", Width = 10, Points = [new(10, 40, 0), new(110, 40, 100)] });
                var canvas = new DrawingCanvas(model); var one = canvas.ToPng(1); var three = canvas.ToPng(3);
                var d1 = new System.Windows.Media.Imaging.PngBitmapDecoder(new MemoryStream(one), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                var d3 = new System.Windows.Media.Imaging.PngBitmapDecoder(new MemoryStream(three), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
                var px = new byte[4]; new System.Windows.Media.Imaging.CroppedBitmap(d1, new System.Windows.Int32Rect(60, 40, 1, 1)).CopyPixels(px, 4, 0);
                check("drawing: PNG export at 1x and 3x has the right size", d1.PixelWidth == 120 && d1.PixelHeight == 80 && d3.PixelWidth == 360 && d3.PixelHeight == 240);
                check("drawing: PNG export carries the stroke colour on a white board", px[2] > 200 && px[1] < 80 && px[0] < 80);
            });
            sta.SetApartmentState(ApartmentState.STA); sta.Start(); sta.Join();
        }).Wait();
        return Task.CompletedTask;
    }
}
