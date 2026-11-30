using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme;

/// <summary>Small builders so pages stay short. Every colour is a dynamic resource, every control gets an accessible name.</summary>
public static class Ui
{
    public static T Paint<T>(T element, DependencyProperty property, string resource) where T : FrameworkElement
    {
        element.SetResourceReference(property, resource);
        return element;
    }

    public static TextBlock Text(string text, double size = Tokens.Type.Body, string brush = "Tx", FontWeight? weight = null, bool mono = false, bool wrap = true)
    {
        var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, FontFamily = mono ? Tokens.Mono : Tokens.Sans, VerticalAlignment = VerticalAlignment.Center };
        if (!wrap) t.TextTrimming = TextTrimming.CharacterEllipsis;
        return Paint(t, TextBlock.ForegroundProperty, brush);
    }

    public static TextBlock Title(string text) => Text(text, Tokens.Type.Headline, "Tx", FontWeights.SemiBold);
    public static TextBlock Heading(string text) { var t = Text(text, Tokens.Type.Title, "Tx", FontWeights.Medium); t.Margin = new Thickness(0, 6, 0, 6); return t; }
    public static TextBlock Muted(string text) => Text(text, Tokens.Type.Label, "Mut");

    /// <summary>A Material Symbols glyph. The code point is the symbol's, for example 0xe9b0 for home.</summary>
    public static TextBlock Icon(int codepoint, double size = 20, string brush = "Dim")
    {
        var t = new TextBlock { Text = char.ConvertFromUtf32(codepoint), FontSize = size, FontFamily = codepoint is >= 0x2000 and < 0xE000 ? new FontFamily("Segoe UI Symbol") : (FontFamily)Application.Current.FindResource("SymbolsFont"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Width = size + 2, TextAlignment = TextAlignment.Center };
        return Paint(t, TextBlock.ForegroundProperty, brush);
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static StackPanel Column(double gap, params UIElement[] children)
    {
        var p = new StackPanel();
        for (var i = 0; i < children.Length; i++)
        {
            if (children[i] is FrameworkElement f && i > 0) f.Margin = new Thickness(f.Margin.Left, f.Margin.Top + gap * Tokens.Density, f.Margin.Right, f.Margin.Bottom);
            p.Children.Add(children[i]);
        }
        return p;
    }

    public static Border Card(UIElement child, string fill = "S1", double padding = 16, string stroke = "Ln")
    {
        var b = new Border { Child = child, CornerRadius = Tokens.Md, Padding = new Thickness(padding * Tokens.Density), BorderThickness = new Thickness(1) };
        Paint(b, Border.BackgroundProperty, fill);
        return Paint(b, Border.BorderBrushProperty, stroke);
    }

    public static Button Action(string label, Action click, string style = "Filled", int? icon = null, string? name = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (icon is { } c) { var i = Icon(c, 18, style == "Filled" ? "OnAccent" : "Dim"); i.Margin = new Thickness(0, 0, 8, 0); content.Children.Add(i); }
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Style = (Style)Application.Current.FindResource(style) };
        AutomationProperties.SetName(b, name ?? label);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button IconButton(int codepoint, string name, Action click)
    {
        var b = new Button { Content = Icon(codepoint, 20, "Dim"), Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(0), Width = 36, Height = 36, ToolTip = name };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>An icon button for the dark global bar.</summary>
    public static Button BarIcon(int codepoint, string name, Action click)
    {
        var b = new Button { Content = Icon(codepoint, 20, "GbDim"), Style = (Style)Application.Current.FindResource("Bar"), Padding = new Thickness(0), Width = 36, Height = 36, ToolTip = name };
        AutomationProperties.SetName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Set by the shell: opens a page by id, so a breadcrumb or link can navigate.</summary>
    public static Action<string>? Navigate { get; set; }

    /// <summary>A link-coloured text button, as used in breadcrumbs and tables.</summary>
    public static Button Link(string text, Action click, string? name = null)
    {
        var t = Text(text, Tokens.Type.Body, "Link", wrap: false);
        t.TextDecorations = null;
        var b = new Button { Content = t, Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(2, 0, 2, 0), MinHeight = 24, MinWidth = 0 };
        AutomationProperties.SetName(b, name ?? text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>The breadcrumb trail above a page title. The last entry has no action.</summary>
    public static FrameworkElement Breadcrumbs(params (string Label, Action? Go)[] trail)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        for (var i = 0; i < trail.Length; i++)
        {
            if (i > 0) { var sep = Icon(0xe5cc, 16, "Mut"); row.Children.Add(sep); }
            var (label, go) = trail[i];
            if (go is null) row.Children.Add(Text(label, Tokens.Type.Label, "Mut", wrap: false));
            else row.Children.Add(Link(label, go));
        }
        AutomationProperties.SetName(row, Loc.T("crumb.label"));
        return row;
    }

    public static ToggleButton Switch(string label, bool on, Action<bool> changed)
    {
        var t = new ToggleButton { Content = Text(label), IsChecked = on, Style = (Style)Application.Current.FindResource("Switch") };
        AutomationProperties.SetName(t, label);
        t.Click += (_, _) =>
        {
            if (t.Template?.FindName("thumb", t) is FrameworkElement thumb) Motion.Glide(thumb, "switch", t.IsChecked == true ? -24 : 24);
            changed(t.IsChecked == true);
        };
        return t;
    }

    /// <summary>A row of mutually exclusive choices.</summary>
    public static FrameworkElement Segments(IReadOnlyList<(string Value, string Label)> options, string current, Action<string> picked, string name)
    {
        var panel = new WrapPanel();
        var buttons = new List<(ToggleButton B, string V)>();
        foreach (var (value, label) in options)
        {
            var b = new ToggleButton { Content = label, IsChecked = value == current, Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 6, 6) };
            // A label that is only its own value is a technical name (a format, an easing), not wording.
            if (string.Equals(label, value, StringComparison.OrdinalIgnoreCase)) b.Tag = "literal";
            AutomationProperties.SetName(b, name + ": " + label);
            b.Click += (_, _) =>
            {
                foreach (var (other, v) in buttons) other.IsChecked = v == value;
                picked(value);
            };
            buttons.Add((b, value));
            panel.Children.Add(b);
        }
        AutomationProperties.SetName(panel, name);
        return panel;
    }

    /// <summary>Faint text a text box shows while it is empty, so a blank box still says what belongs in it.</summary>
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(Ui), new PropertyMetadata(""));
    public static string GetPlaceholder(DependencyObject d) => (string)d.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject d, string value) => d.SetValue(PlaceholderProperty, value);

    public static TextBox Input(string text, string name, string? hint = null)
    {
        var t = new TextBox { Text = text, ToolTip = hint };
        SetPlaceholder(t, name);
        AutomationProperties.SetName(t, name);
        return t;
    }

    public static Border Pill(string text, string fill, string fore)
    {
        var t = Text(text, Tokens.Type.Caption, fore, FontWeights.Medium, wrap: false);
        var b = new Border { Child = t, CornerRadius = Tokens.Pill, Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Left };
        return Paint(b, Border.BackgroundProperty, fill);
    }

    public static ScrollViewer Scroll(UIElement content) => new() { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

    /// <summary>The standard page frame: a title, one line of help and the content, scrolling when it must.</summary>
    public static FrameworkElement PageFrame(string title, string help, UIElement body, int? count = null, Action? info = null, params UIElement[] actions)
    {
        var column = new StackPanel { Margin = new Thickness(24, 16, 24, 24), MaxWidth = 1100, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (title != Loc.T("home.title")) column.Children.Add(Breadcrumbs((Loc.T("crumb.home"), () => Navigate?.Invoke("home")), (title, null)));
        column.Children.Add(Controls.PageHeader.Create(title, count, info, actions));
        var h = Muted(help); h.Margin = new Thickness(0, -4, 0, 16);
        column.Children.Add(h);
        column.Children.Add(body);
        var s = Scroll(column);
        Motion.Enter(column, "page-entry");
        return Paint(new Border { Child = s }, Border.BackgroundProperty, "Bg");
    }

    public static void CopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); } catch (System.Runtime.InteropServices.COMException) { }
    }
}
