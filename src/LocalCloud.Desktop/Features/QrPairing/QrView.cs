using System.Windows;
using System.Windows.Media;

namespace LocalCloud.Desktop.Features;

/// <summary>Draws a QR matrix dark on light with the quiet zone, at any size. Always true black on white so it stays scannable in both themes.</summary>
public sealed class QrView : FrameworkElement
{
    private readonly bool[,]? _matrix;

    public QrView(string text, double size = 180)
    {
        try { _matrix = QrCode.Encode(text); } catch (ArgumentException) { _matrix = null; }
        Width = Height = size;
        HorizontalAlignment = HorizontalAlignment.Left;
    }

    public bool[,]? Matrix => _matrix;

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, Width, Height));
        if (_matrix is null) return;
        var n = _matrix.GetLength(0);
        var cell = Width / (n + QrCode.QuietZone * 2);
        for (var r = 0; r < n; r++)
            for (var c = 0; c < n; c++)
                if (_matrix[r, c]) dc.DrawRectangle(Brushes.Black, null, new Rect((c + QrCode.QuietZone) * cell, (r + QrCode.QuietZone) * cell, Math.Ceiling(cell * 100) / 100, Math.Ceiling(cell * 100) / 100));
    }
}
