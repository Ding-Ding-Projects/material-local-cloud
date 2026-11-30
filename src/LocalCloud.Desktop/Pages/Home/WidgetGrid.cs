using System.Windows;
using System.Windows.Controls;

namespace LocalCloud.Desktop.Pages.Home;

/// <summary>
/// Places widgets in order on a six-column grid, each taking its span and wrapping to the next row when it does not fit.
/// Below 760 px every widget takes the full width, so nothing is ever cut and nothing is hidden.
/// </summary>
public sealed class WidgetGrid : Panel
{
    public static readonly DependencyProperty SpanProperty = DependencyProperty.RegisterAttached("Span", typeof(int), typeof(WidgetGrid), new FrameworkPropertyMetadata(2, FrameworkPropertyMetadataOptions.AffectsParentMeasure));
    public static int GetSpan(DependencyObject d) => (int)d.GetValue(SpanProperty);
    public static void SetSpan(DependencyObject d, int value) => d.SetValue(SpanProperty, value);
    public double Gap { get; set; } = 16;

    private int Columns(double width) => width < 760 ? 1 : 6;

    private IEnumerable<(UIElement E, int Col, int Span, int Row)> Place(double width)
    {
        var cols = Columns(width); var col = 0; var row = 0;
        var rows = new List<List<(UIElement E, int Span)>> { new() };
        foreach (UIElement e in InternalChildren)
        {
            if (e.Visibility == Visibility.Collapsed) continue;
            var span = cols == 1 ? 1 : Math.Clamp(GetSpan(e), 1, cols);
            if (col + span > cols) { col = 0; row++; rows.Add(new()); }
            rows[row].Add((e, span));
            col += span;
        }
        // A row that does not use every column hands the rest to its last widget, so every row is filled edge to edge.
        for (var r = 0; r < rows.Count; r++)
        {
            var used = rows[r].Sum(x => x.Span); var c = 0;
            for (var i = 0; i < rows[r].Count; i++)
            {
                var span = rows[r][i].Span + (i == rows[r].Count - 1 ? cols - used : 0);
                yield return (rows[r][i].E, c, span, r);
                c += span;
            }
        }
    }

    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsInfinity(available.Width) ? 1000 : available.Width;
        var cols = Columns(width);
        var colWidth = (width - Gap * (cols - 1)) / cols;
        var heights = new Dictionary<int, double>();
        foreach (var (e, _, span, row) in Place(width))
        {
            e.Measure(new Size(colWidth * span + Gap * (span - 1), double.PositiveInfinity));
            heights[row] = Math.Max(heights.GetValueOrDefault(row), e.DesiredSize.Height);
        }
        return new Size(width, heights.Values.Sum() + Gap * Math.Max(0, heights.Count - 1));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cols = Columns(finalSize.Width);
        var colWidth = (finalSize.Width - Gap * (cols - 1)) / cols;
        var placed = Place(finalSize.Width).ToList();
        var rowHeight = placed.GroupBy(p => p.Row).ToDictionary(g => g.Key, g => g.Max(p => p.E.DesiredSize.Height));
        foreach (var (e, col, span, row) in placed)
        {
            var y = Enumerable.Range(0, row).Sum(r => rowHeight[r] + Gap);
            e.Arrange(new Rect(col * (colWidth + Gap), y, colWidth * span + Gap * (span - 1), rowHeight[row]));
        }
        return finalSize;
    }
}
