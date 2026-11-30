using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LocalCloud.Desktop.Features;

/// <summary>A surface that draws the model's strokes over an optional picture and turns mouse, touch and pen input into strokes.</summary>
public sealed class DrawingCanvas : FrameworkElement
{
    public DrawingModel Model { get; private set; }
    public BitmapSource? Background { get; set; }
    public PenKind Pen { get; set; } = PenKind.Pen;
    public bool Eraser { get; set; }
    public string Colour { get; set; } = "#D4246F";
    public double PenWidth { get; set; } = 4;
    public double EraserRadius { get; set; } = 12;
    public event Action? Changed;
    private Stroke? _live; private DrawPoint _start; private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

    public DrawingCanvas(DrawingModel model) { Model = model; Width = model.Width; Height = model.Height; Focusable = true; ClipToBounds = true; Cursor = Cursors.Cross; }

    public void Replace(DrawingModel model) { Model = model; Width = model.Width; Height = model.Height; InvalidateVisual(); Changed?.Invoke(); }
    public Stroke? Live => _live;

    private DrawPoint At(MouseEventArgs e) { var p = e.GetPosition(this); return new DrawPoint(p.X, p.Y, _clock.ElapsedMilliseconds); }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus(); CaptureMouse(); _start = At(e);
        if (Eraser) { if (Model.Erase(_start.X, _start.Y, EraserRadius) > 0) { InvalidateVisual(); Changed?.Invoke(); } _live = null; return; }
        _live = new Stroke { Pen = Pen, Colour = Colour, Width = PenWidth, Points = [_start] };
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        var p = At(e);
        if (Eraser) { if (Model.Erase(p.X, p.Y, EraserRadius) > 0) { InvalidateVisual(); Changed?.Invoke(); } return; }
        if (_live is null) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { _live.Points.Clear(); _live.Points.Add(_start); _live.Points.Add(DrawingModel.LockDirection(_start, p)); }
        else if (_live.Points.Count < DrawingModel.MaxPointsPerStroke) _live.Points.Add(p);
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (_live is null) return;
        if (_live.Points.Count == 1) _live.Points.Add(new DrawPoint(_live.Points[0].X + 0.1, _live.Points[0].Y, _live.Points[0].T + 1));
        Model.Add(_live); _live = null; InvalidateVisual(); Changed?.Invoke();
    }

    public static Geometry GeometryOf(Stroke s)
    {
        var outline = DrawingModel.Outline(s); var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(new Point(outline[0].X, outline[0].Y), true, true); c.PolyLineTo(outline.Skip(1).Select(p => new Point(p.X, p.Y)).ToList(), true, true); }
        g.Freeze(); return g;
    }

    public static void DrawStroke(DrawingContext dc, Stroke s)
    {
        if (s.Points.Count == 0) return; ColourModel.TryParse(s.Colour, out var c);
        var brush = new SolidColorBrush(Color.FromArgb((byte)(255 * Pens.Opacity(s.Pen)), (byte)c.R, (byte)c.G, (byte)c.B)); brush.Freeze();
        dc.DrawGeometry(brush, new Pen(brush, 0.5) { LineJoin = PenLineJoin.Round }, GeometryOf(s));
    }

    /// <summary>Draws the picture and every stroke, at the given scale, onto any drawing context. Screen and PNG export share this.</summary>
    public void Paint(DrawingContext dc)
    {
        if (Background is not null) dc.DrawImage(Background, new Rect(0, 0, Model.Width, Model.Height));
        foreach (var s in Model.Strokes) DrawStroke(dc, s);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Model.Width, Model.Height));
        Paint(dc); if (_live is not null) DrawStroke(dc, _live);
    }

    /// <summary>PNG bytes of exactly what the canvas shows, at a whole-number scale from 1 to 3.</summary>
    public byte[] ToPng(int scale)
    {
        scale = Math.Clamp(scale, 1, 3);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) { dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Model.Width, Model.Height)); Paint(dc); }
        visual.Transform = new ScaleTransform(scale, scale);
        var bmp = new RenderTargetBitmap((int)Math.Round(Model.Width * scale), (int)Math.Round(Model.Height * scale), 96, 96, PixelFormats.Pbgra32); bmp.Render(visual);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray();
    }
}
