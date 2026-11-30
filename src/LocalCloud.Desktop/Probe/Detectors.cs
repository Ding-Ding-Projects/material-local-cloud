using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using LocalCloud.Desktop.Shell;

namespace LocalCloud.Desktop.Probe;

internal sealed record Finding(string Kind, string Where, string Detail);

/// <summary>The layout detectors the probe runs on every captured state. Each one exists because a real defect once got past the ones before it.</summary>
internal static class Detectors
{
    /// <summary>AutomationId prefix the shell sets on its chrome areas, so a detector can tell chrome from page content.</summary>
    public const string ChromePrefix = "chrome.";

    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    public static bool IsShown(FrameworkElement e) => e.IsVisible && e.ActualWidth > 0 && e.ActualHeight > 0;

    private static bool IsAncestor(DependencyObject maybeAncestor, DependencyObject e)
    {
        for (var c = VisualTreeHelper.GetParent(e); c is not null; c = VisualTreeHelper.GetParent(c)) if (c == maybeAncestor) return true;
        return false;
    }

    private static string? ChromeArea(DependencyObject e)
    {
        for (DependencyObject? c = e; c is not null; c = VisualTreeHelper.GetParent(c))
            if (c is FrameworkElement f && AutomationProperties.GetAutomationId(f) is { } id && id.StartsWith(ChromePrefix, StringComparison.Ordinal)) return id;
        return null;
    }

    private static DependencyObject? Layer(Window window, DependencyObject e)
    {
        var root = window.Content as DependencyObject;
        DependencyObject? last = null;
        for (var c = e; c is not null; c = VisualTreeHelper.GetParent(c)) { if (VisualTreeHelper.GetParent(c) == root) return c; last = c; }
        return last;
    }

    private static Rect Bounds(Window window, FrameworkElement e) => e.TransformToAncestor(window).TransformBounds(new Rect(0, 0, e.ActualWidth, e.ActualHeight));

    // ---- sibling overlap --------------------------------------------------------------------------------------

    /// <summary>Visible text, buttons, inputs and scroll bars that cover each other. Layers (the dialog over the page) are separate.</summary>
    public static void Overlaps(Window window, string where, List<Finding> findings)
    {
        var items = new List<(FrameworkElement E, Rect R, DependencyObject? Layer)>();
        foreach (var e in Descendants<FrameworkElement>(window))
        {
            if (!IsShown(e) || e is Window) continue;
            var isText = e is TextBlock { Text.Length: > 0 } tb && !string.IsNullOrWhiteSpace(tb.Text);
            if (!(isText || e is Button or ToggleButton or TextBox or ScrollBar)) continue;
            if (e is ScrollBar sb && sb.Visibility != Visibility.Visible) continue;
            Rect r;
            try { r = Bounds(window, e); } catch (InvalidOperationException) { continue; }
            // Skip what a clip already hides: an element wholly outside the window is handled by the bounds detector.
            r = ClipToScrollers(window, e, r);
            if (r.IsEmpty || r.Width < 1 || r.Height < 1) continue;
            items.Add((e, r, Layer(window, e)));
        }
        for (var i = 0; i < items.Count; i++)
            for (var j = i + 1; j < items.Count; j++)
            {
                var (a, ra, la) = items[i]; var (b, rb, lb) = items[j];
                if (la != lb || IsAncestor(a, b) || IsAncestor(b, a)) continue;
                // A combo box draws its selection over its own toggle on purpose; nothing else may overlap.
                if (a is ToggleButton { TemplatedParent: ComboBox } || b is ToggleButton { TemplatedParent: ComboBox }) continue;
                var inter = Rect.Intersect(ra, rb);
                if (inter.IsEmpty || inter.Width < 3 || inter.Height < 3) continue;
                // A scroll bar over text, or two pieces of text and controls over each other, are both defects.
                if (a is ScrollBar && InsideOwnScroller(a, b) || b is ScrollBar && InsideOwnScroller(b, a)) continue;
                findings.Add(new("overlap", where, $"{Describe(a)} and {Describe(b)} share {inter.Width:0}x{inter.Height:0}px"));
            }
    }

    /// <summary>
    /// An entrance animation that ends by snapping back to its start value leaves the element scaled or shifted for good, so cards
    /// no longer line up. After the page has settled no shown element may keep a scale other than 1 or an offset,.
    /// </summary>
    public static void ResidualTransforms(Window window, string where, List<Finding> findings)
    {
        foreach (var e in Descendants<FrameworkElement>(window))
        {
            if (!IsShown(e) || e.RenderTransform is null || e.RenderTransform == Transform.Identity) continue;
            var m = e.RenderTransform.Value;
            if (e.RenderTransform is MatrixTransform && m.IsIdentity) continue;
            if (Math.Abs(m.M11 - 1) > 0.001 || Math.Abs(m.M22 - 1) > 0.001 || Math.Abs(m.OffsetX) > 0.5 || Math.Abs(m.OffsetY) > 0.5)
            {
                // A transform set on purpose is held by a rotation or a deliberate zoom (the accessibility text size); only entrance leftovers count.
                if (e.RenderTransform is TransformGroup || e.RenderTransform is TranslateTransform || e.RenderTransform is ScaleTransform)
                    findings.Add(new("residual-transform", where, $"{e.GetType().Name} keeps scale {m.M11:0.00} offset {m.OffsetX:0},{m.OffsetY:0} after settling"));
            }
        }
    }

    /// <summary>An empty text box that shows nothing at all gives no clue what belongs in it.</summary>
    public static void BlankInputs(Window window, string where, List<Finding> findings)
    {
        foreach (var box in Descendants<TextBox>(window))
        {
            if (!IsShown(box) || !box.IsEnabled || box.Text.Length != 0 || box.IsReadOnly) continue;
            if (Descendants<LocalCloud.Desktop.Theme.SearchBox>(window).Any(sb => IsAncestor(sb, box))) continue;
            var ph = box.Template?.FindName("ph", box) as TextBlock;
            if (ph is null || ph.Visibility != Visibility.Visible || string.IsNullOrWhiteSpace(ph.Text)) findings.Add(new("blank-input", where, AutomationProperties.GetName(box)));
        }
    }

    /// <summary>A line that holds only a dash between the page help and the page body is a placeholder that was never filled in.</summary>
    public static void StrayDash(Window window, string where, List<Finding> findings)
    {
        foreach (var tb in Descendants<TextBlock>(window))
        {
            if (!IsShown(tb) || tb.Text.Trim() is not ("-" or "–" or "—")) continue;
            Rect r; try { r = Bounds(window, tb); } catch (InvalidOperationException) { continue; }
            if (r.Top > 120 && r.Top < 330 && r.Left > 240) findings.Add(new("stray-dash", where, $"a lone dash at {r.Left:0},{r.Top:0}"));
        }
    }

    /// <summary>An icon whose code point the shipped symbol font does not carry draws as an empty box.</summary>
    public static void MissingGlyphs(Window window, string where, List<Finding> findings)
    {
        foreach (var tb in Descendants<TextBlock>(window))
        {
            if (!IsShown(tb) || tb.Text.Length != 1 || tb.Text[0] < 0xE000 || !tb.FontFamily.Source.Contains("Symbols", StringComparison.OrdinalIgnoreCase)) continue;
            var face = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
            if (face.TryGetGlyphTypeface(out var glyphs) && !glyphs.CharacterToGlyphMap.ContainsKey(tb.Text[0]))
                findings.Add(new("missing-glyph", where, $"U+{(int)tb.Text[0]:X4} is not in the symbol font"));
        }
    }

    /// <summary>The left navigation lists more entries than a person can scan; tools belong behind the Services menu and the Tools page.</summary>
    public static void RailLength(Window window, string where, List<Finding> findings, int limit = 24)
    {
        var entries = Descendants<ToggleButton>(window).Count(t => IsShown(t) && ChromeArea(t) == "chrome.rail");
        if (entries > limit) findings.Add(new("rail-too-long", where, $"{entries} entries in the left navigation, limit {limit}"));
    }

    /// <summary>
    /// A control or text that floats on a layer above the window (not the main layer) and covers the page's own text or controls.
    /// Call it only when no dialog is open; a dialog is meant to cover the page.
    /// </summary>
    public static void FloatingCover(Window window, string where, List<Finding> findings)
    {
        if (window.Content is not DependencyObject root) return;
        var layers = new List<DependencyObject>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) layers.Add(VisualTreeHelper.GetChild(root, i));
        if (layers.Count < 2) return;
        var main = layers.OrderByDescending(l => Descendants<FrameworkElement>(l).Count()).First();
        var floating = new List<(FrameworkElement E, Rect R)>();
        var pageItems = new List<(FrameworkElement E, Rect R)>();
        foreach (var e in Descendants<FrameworkElement>(window))
        {
            if (!IsShown(e) || e is Window) continue;
            var isText = e is TextBlock { Text.Length: > 0 } tb && !string.IsNullOrWhiteSpace(tb.Text);
            if (!(isText || e is Button or ToggleButton or TextBox)) continue;
            Rect r; try { r = ClipToScrollers(window, e, Bounds(window, e)); } catch (InvalidOperationException) { continue; }
            if (r.IsEmpty || r.Width < 1 || r.Height < 1) continue;
            var layer = Layer(window, e);
            if (layer == main) pageItems.Add((e, r)); else if (e is Button) floating.Add((e, r));
        }
        foreach (var (f, rf) in floating)
            foreach (var (p, rp) in pageItems)
            {
                var inter = Rect.Intersect(rf, rp);
                if (!inter.IsEmpty && inter.Width >= 3 && inter.Height >= 3) findings.Add(new("floating-cover", where, $"{Describe(f)} floats over {Describe(p)}"));
            }
    }

    /// <summary>The part of the rectangle a person can see: scroll viewers and zero-width hosts cut what lies outside them.</summary>
    private static Rect ClipToScrollers(Window window, FrameworkElement e, Rect r)
    {
        for (var c = VisualTreeHelper.GetParent(e); c is not null && !r.IsEmpty; c = VisualTreeHelper.GetParent(c))
        {
            if (c is ScrollViewer sv && sv.ActualWidth > 0) { var vb = Bounds(window, sv); r = Rect.Intersect(r, vb); }
            else if (c is FrameworkElement { ClipToBounds: true } f && f.ActualWidth >= 0) r = Rect.Intersect(r, Bounds(window, f));
        }
        return r;
    }

    private static bool InsideOwnScroller(FrameworkElement bar, FrameworkElement other)
    {
        for (var c = VisualTreeHelper.GetParent(bar); c is not null; c = VisualTreeHelper.GetParent(c))
            if (c is ScrollViewer sv) return IsAncestor(sv, other) && ChromeArea(sv) is null;
        return false;
    }

    private static string Describe(FrameworkElement e) => e switch
    {
        TextBlock t => "text '" + (t.Text.Length > 24 ? t.Text[..24] : t.Text) + "'",
        _ => e.GetType().Name + (AutomationProperties.GetName(e) is { Length: > 0 } n ? " '" + (n.Length > 24 ? n[..24] : n) + "'" : ""),
    };

    // ---- cut text ---------------------------------------------------------------------------------------------

    /// <summary>Text in a chrome area (favourites, status, title, tabs) that is cut by an ellipsis, and a tab strip that shows a scroll bar.</summary>
    public static void ChromeCut(Window window, string where, List<Finding> findings)
    {
        foreach (var tb in Descendants<TextBlock>(window))
        {
            if (!IsShown(tb) || string.IsNullOrWhiteSpace(tb.Text) || ChromeArea(tb) is not { } area) continue;
            if (tb.TextTrimming == TextTrimming.None && tb.TextWrapping == TextWrapping.NoWrap) continue; // handled by clipped-text
            var ft = new FormattedText(tb.Text, CultureInfo.CurrentCulture, tb.FlowDirection, new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, 1.0);
            if (tb.TextWrapping == TextWrapping.NoWrap && ft.WidthIncludingTrailingWhitespace > tb.ActualWidth + 1.5) findings.Add(new("cut-text", where, area + ": " + tb.Text));
        }
        foreach (var bar in Descendants<ScrollBar>(window))
            // The navigation rail is a long list and scrolls vertically; every other chrome area, and a sideways bar anywhere, is a defect.
            if (bar.Visibility == Visibility.Visible && bar.ActualWidth > 0 && ChromeArea(bar) is { } area && !(area == "chrome.rail" && bar.Orientation == Orientation.Vertical)) findings.Add(new("chrome-scrollbar", where, area));
        // The chrome rows must also hold their content: a row whose children are wider than the window is cut by the window edge.
        foreach (var e in Descendants<FrameworkElement>(window))
        {
            if (!IsShown(e) || e is not (Border or Grid) || AutomationProperties.GetAutomationId(e) is not { } id || !id.StartsWith(ChromePrefix, StringComparison.Ordinal)) continue;
            if (id == "chrome.tabs") continue;
            e.UpdateLayout();
            if (e is Border { Child: FrameworkElement child } && child.DesiredSize.Width > e.ActualWidth + 1.5) findings.Add(new("chrome-wider-than-window", where, $"{id}: needs {child.DesiredSize.Width:0}px, has {e.ActualWidth:0}px"));
        }
    }

    // ---- contrast ---------------------------------------------------------------------------------------------

    private static Color Over(Color top, Color under, double opacity)
    {
        var a = top.A / 255.0 * opacity;
        return Color.FromRgb((byte)(top.R * a + under.R * (1 - a)), (byte)(top.G * a + under.G * (1 - a)), (byte)(top.B * a + under.B * (1 - a)));
    }

    private static Brush? BackgroundOf(DependencyObject d) => d switch
    {
        Border b => b.Background,
        System.Windows.Controls.Panel p => p.Background,
        // A control whose background comes from the framework default is painted by its own template, not by that value.
        Control c => DependencyPropertyHelper.GetValueSource(c, Control.BackgroundProperty).BaseValueSource is BaseValueSource.Default or BaseValueSource.DefaultStyle or BaseValueSource.DefaultStyleTrigger ? null : c.Background,
        Shape s => s.Fill,
        _ => null,
    };

    /// <summary>The colour behind an element: opaque layers composited from the first opaque ancestor down to the element.</summary>
    private static Color? BackdropOf(DependencyObject e, Color fallback)
    {
        var layers = new List<(Color C, double Opacity)>();
        Brush? lastBrush = null;
        for (var c = VisualTreeHelper.GetParent(e); c is not null; c = VisualTreeHelper.GetParent(c))
        {
            var opacity = c is UIElement u ? u.Opacity : 1;
            if (BackgroundOf(c) is { } br)
            {
                if (br is not SolidColorBrush sb) { if (br is GradientBrush or ImageBrush or DrawingBrush) return null; continue; }
                // A template that binds the control background repaints the same brush on a child; count it once.
                if (lastBrush is not null && ReferenceEquals(lastBrush, br)) continue;
                lastBrush = br;
                layers.Add((sb.Color, opacity * sb.Opacity));
                if (sb.Color.A == 255 && opacity * sb.Opacity > 0.99) break;
            }
        }
        var result = fallback;
        for (var i = layers.Count - 1; i >= 0; i--) result = Over(layers[i].C, result, layers[i].Opacity);
        return result;
    }

    /// <summary>Visible, enabled text whose colour against its backdrop is below 4.5:1 (3:1 for large text and icon glyphs).</summary>
    public static void Contrast(Window window, string where, List<Finding> findings)
    {
        var fallback = window.Background is SolidColorBrush w ? w.Color : Colors.White;
        foreach (var tb in Descendants<TextBlock>(window))
        {
            if (!IsShown(tb) || string.IsNullOrWhiteSpace(tb.Text) || !tb.IsEnabled || tb.Foreground is not SolidColorBrush fg || tb.Opacity < 0.5) continue;
            var back = BackdropOf(tb, fallback);
            if (back is null) continue;
            var text = Over(fg.Color, back.Value, tb.Opacity * fg.Opacity);
            var large = tb.FontSize >= 24 || (tb.FontSize >= 18.66 && tb.FontWeight >= FontWeights.Bold);
            var icon = tb.FontFamily.Source.Contains("Symbols", StringComparison.OrdinalIgnoreCase) || tb.Text.Length == 1 && tb.Text[0] >= 0xE000;
            var need = large || icon ? 3.0 : 4.5;
            var ratio = Theme.Tokens.Contrast(text, back.Value);
            if (ratio < need) findings.Add(new("low-contrast", where, $"{ratio:0.0}:1 (needs {need:0.0}) {text} on {back.Value} '{(tb.Text.Length > 30 ? tb.Text[..30] : tb.Text)}'"));
        }
    }

    // ---- inputs, duplicate labels ----------------------------------------------------------------------------

    /// <summary>A text box whose text is wider than the box, and a button whose label is wider than the button, are cut.</summary>
    public static void CutControls(Window window, string where, List<Finding> findings)
    {
        foreach (var box in Descendants<TextBox>(window))
        {
            if (!IsShown(box) || box.Text.Length == 0 || box.TextWrapping != TextWrapping.NoWrap || box.AcceptsReturn) continue;
            var ft = new FormattedText(box.Text, CultureInfo.CurrentCulture, box.FlowDirection, new Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch), box.FontSize, Brushes.Black, 1.0);
            // The text host inside the template is what really clips the text; its width is the room, whatever the template pads.
            var room = box.Template?.FindName("PART_ContentHost", box) is FrameworkElement host && host.ActualWidth > 0 ? host.ActualWidth : box.ActualWidth - box.Padding.Left - box.Padding.Right - box.BorderThickness.Left - box.BorderThickness.Right;
            // The text view inside the box says it directly: content wider than the viewport is cut or scrolled out of sight.
            var scrolled = box.Template?.FindName("PART_ContentHost", box) is ScrollViewer sv && sv.ViewportWidth > 0 && sv.ExtentWidth > sv.ViewportWidth + 0.5;
            if (ft.WidthIncludingTrailingWhitespace > room + 1 || scrolled) findings.Add(new("cut-input", where, AutomationProperties.GetName(box) + ": " + box.Text));
        }
        foreach (var b in Descendants<ToggleButton>(window))
        {
            if (!IsShown(b) || b.Content is not string s || s.Length == 0) continue;
            var ft = new FormattedText(s, CultureInfo.CurrentCulture, b.FlowDirection, new Typeface(b.FontFamily, b.FontStyle, b.FontWeight, b.FontStretch), b.FontSize, Brushes.Black, 1.0);
            if (ft.WidthIncludingTrailingWhitespace > b.ActualWidth - b.Padding.Left - b.Padding.Right + 1) findings.Add(new("cut-button", where, s));
        }
    }

    /// <summary>Two destinations with the same visible name in the current language cannot be told apart.</summary>
    public static void DuplicateLabels(MainWindow window, string where, List<Finding> findings)
    {
        // The rail as drawn: two entries with the same name are the same defect whatever page each opens.
        var rail = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in Descendants<ToggleButton>(window))
        {
            if (!IsShown(t) || ChromeArea(t) != "chrome.rail" || AutomationProperties.GetName(t) is not { Length: > 0 } name) continue;
            rail[name] = rail.GetValueOrDefault(name) + 1;
        }
        foreach (var (name, count) in rail.Where(r => r.Value > 1)) findings.Add(new("duplicate-rail-entry", where, $"'{name}' appears {count} times in the navigation"));
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in window.Pages)
        {
            var title = Services.Loc.T(p.Meta.TitleKey);
            if (seen.TryGetValue(title, out var other)) findings.Add(new("duplicate-label", where, $"'{title}' names both {other} and {p.Meta.Id}"));
            else seen[title] = p.Meta.Id;
        }
    }
}
