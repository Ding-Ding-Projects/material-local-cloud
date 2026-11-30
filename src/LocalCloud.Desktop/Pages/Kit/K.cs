using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Kit;

/// <summary>A drop-down built on the theme's own menu, so it follows every theme. <see cref="Value"/> is the chosen option's value.</summary>
public sealed class Drop : Button
{
    private readonly IReadOnlyList<(string Value, string Label)> _options;
    private readonly TextBlock _text;
    private readonly string _name;
    private readonly bool _literal;
    public string Value { get; private set; }
    public event Action<string>? Changed;

    public Drop(IReadOnlyList<(string Value, string Label)> options, string current, string name, bool literal = false, double minWidth = 140)
    {
        _options = options; _name = name; _literal = literal;
        Value = options.Any(o => o.Value == current) ? current : options.FirstOrDefault().Value ?? "";
        _text = Ui.Text(LabelOf(Value), Tokens.Type.Body, "Tx", wrap: false);
        if (literal) _text.Tag = "literal";
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(_text);
        var arrow = Ui.Icon(0xe5cf, 18, "Dim"); Grid.SetColumn(arrow, 1); grid.Children.Add(arrow);
        Content = grid; Style = (Style)Application.Current.FindResource("Outlined"); MinWidth = minWidth; HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Name(); Click += (_, _) => Open();
    }

    private string LabelOf(string value) => _options.FirstOrDefault(o => o.Value == value).Label ?? value;
    private void Name() => AutomationProperties.SetName(this, _name + ": " + LabelOf(Value));

    public void Set(string value) { Value = value; _text.Text = LabelOf(value); Name(); }

    private void Open()
    {
        var menu = new MenuPanel();
        foreach (var (value, label) in _options)
        {
            var v = value;
            menu.Item(label, null, () => { Set(v); Changed?.Invoke(v); }, literal: _literal, selected: v == Value);
        }
        Popups.Show(this, menu, Math.Max(ActualWidth, 200));
    }
}

/// <summary>Small builders shared by the service pages. Nothing here talks to the engine.</summary>
public static class K
{
    public static string Time(DateTimeOffset? t) => t is { } v && v.Year > 1 ? v.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : "-";
    public static string Num(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    public static string Bytes(long n)
    {
        string[] unit = ["B", "KB", "MB", "GB", "TB"];
        double v = n; var i = 0;
        while (v >= 1024 && i < unit.Length - 1) { v /= 1024; i++; }
        return (i == 0 ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.0", CultureInfo.InvariantCulture)) + " " + unit[i];
    }

    public static string Pretty(string json)
    {
        try { return JsonNode.Parse(json)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? json; }
        catch (JsonException) { return json; }
    }

    public static string Compact(string json)
    {
        try { return JsonNode.Parse(json)?.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? json; }
        catch (JsonException) { return json; }
    }

    public static string Plural(int n, string one, string many) => n == 1 ? one : many;

    /// <summary>A label above an input, with an optional hint line.</summary>
    public static FrameworkElement Field(string label, UIElement input, string? hint = null)
    {
        var p = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        p.Children.Add(Ui.Text(label, Tokens.Type.Label, "Tx", FontWeights.Medium));
        if (hint is not null) p.Children.Add(Ui.Muted(hint));
        if (input is FrameworkElement f) f.Margin = new Thickness(0, 4, 0, 0);
        p.Children.Add(input);
        return p;
    }

    /// <summary>A multi-line monospace editor for JSON, policies and message bodies. Its content is data, so it is marked literal.</summary>
    public static TextBox Code(string text, string name, double height = 180, bool readOnly = false)
    {
        var t = Ui.Input(text, name);
        t.AcceptsReturn = true; t.AcceptsTab = true; t.TextWrapping = TextWrapping.NoWrap; t.IsReadOnly = readOnly;
        t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; t.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        t.FontFamily = Tokens.Mono; t.FontSize = Tokens.Type.Label; t.MinHeight = height; t.MaxHeight = Math.Max(height, 420); t.VerticalContentAlignment = VerticalAlignment.Top; t.Tag = "literal";
        t.Template = CodeTemplate;
        return t;
    }

    /// <summary>A text box template that keeps the text at the top of a tall box, which the theme's single-line template does not.</summary>
    private static readonly ControlTemplate CodeTemplate = BuildCodeTemplate();

    private static ControlTemplate BuildCodeTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, Tokens.Sm);
        border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var host = new FrameworkElementFactory(typeof(ScrollViewer)) { Name = "PART_ContentHost" };
        host.SetValue(ScrollViewer.FocusableProperty, false);
        // An empty box shows its name faintly, so a blank policy or code box still says what belongs in it.
        var hint = new FrameworkElementFactory(typeof(TextBlock)) { Name = "ph" };
        hint.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding { Path = new PropertyPath(Ui.PlaceholderProperty), RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        hint.SetValue(UIElement.IsHitTestVisibleProperty, false);
        hint.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Mut");
        hint.SetBinding(TextBlock.FontSizeProperty, new System.Windows.Data.Binding("FontSize") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        hint.SetBinding(TextBlock.FontFamilyProperty, new System.Windows.Data.Binding("FontFamily") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
        var root = new FrameworkElementFactory(typeof(Grid));
        root.AppendChild(host); root.AppendChild(hint);
        border.AppendChild(root);
        var template = new ControlTemplate(typeof(TextBox)) { VisualTree = border };
        var empty = new Trigger { Property = TextBox.TextProperty, Value = "" };
        empty.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "ph"));
        template.Triggers.Add(empty);
        return template;
    }

    public static TextBox Line(string text, string name, string? hint = null, bool literal = true)
    {
        var t = Ui.Input(text, name, hint);
        if (literal) t.Tag = "literal";
        return t;
    }

    public static CheckBox Check(string label, bool on, Action<bool>? changed = null)
    {
        var c = new CheckBox { Style = (Style)Application.Current.FindResource("Check"), Content = Ui.Text(label), IsChecked = on, Margin = new Thickness(0, 2, 0, 2) };
        AutomationProperties.SetName(c, label);
        c.Click += (_, _) => changed?.Invoke(c.IsChecked == true);
        return c;
    }

    /// <summary>The info side card of a wizard step: what the step asks and why.</summary>
    public static FrameworkElement InfoCard(string title, string text)
    {
        var card = Ui.Card(Ui.Column(4, Ui.Row(Ui.Icon(0xe88e, 18, "Info"), Ui.Text(title, Tokens.Type.Body, "Tx", FontWeights.Medium)), Ui.Muted(text)), "InfoC", 12, "Info");
        card.Margin = new Thickness(0, 0, 0, 14);
        return card;
    }

    /// <summary>Label and value rows for a selected resource. Values are data unless marked otherwise.</summary>
    public static FrameworkElement Props(IEnumerable<(string Label, string Value, bool Literal)> rows, int columns = 2)
    {
        var list = rows.ToList();
        var grid = new Grid();
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        var perColumn = (int)Math.Ceiling(list.Count / (double)columns);
        for (var r = 0; r < perColumn; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < list.Count; i++)
        {
            var (label, value, literal) = list[i];
            var cell = new StackPanel { Margin = new Thickness(0, 0, 16, 10) };
            cell.Children.Add(Ui.Text(label, Tokens.Type.Label, "Mut", FontWeights.Medium, wrap: false));
            var v = Ui.Text(string.IsNullOrEmpty(value) ? "-" : value, Tokens.Type.Body, "Tx", mono: literal);
            if (literal) v.Tag = "literal";
            cell.Children.Add(v);
            Grid.SetRow(cell, i % perColumn); Grid.SetColumn(cell, i / perColumn);
            grid.Children.Add(cell);
        }
        return grid;
    }

    /// <summary>An ARN or URL with a copy button beside it.</summary>
    public static FrameworkElement Copyable(string label, string value, PageContext? context = null)
    {
        var text = Ui.Text(string.IsNullOrEmpty(value) ? "-" : value, Tokens.Type.Label, "Tx", mono: true, wrap: false); text.Tag = "literal";
        var copy = Ui.IconButton(0xe14d, Loc.T("kit.copy", label), () => { Ui.CopyToClipboard(value); context?.Notify(Loc.T("kit.copied", label), "good"); });
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var l = Ui.Text(label, Tokens.Type.Label, "Mut", FontWeights.Medium, wrap: false); l.Margin = new Thickness(0, 0, 12, 0); l.Width = 70;
        grid.Children.Add(l); Grid.SetColumn(text, 1); grid.Children.Add(text); Grid.SetColumn(copy, 2); grid.Children.Add(copy);
        return grid;
    }

    /// <summary>A dot and a word for a state, mapped from the common state names.</summary>
    public static FrameworkElement State(string state)
    {
        var kind = state.ToLowerInvariant() switch
        {
            "active" or "enabled" or "available" or "allowed" or "good" or "ok" or "online" or "true" => "good",
            "creating" or "updating" or "pendingdeletion" or "pending" or "deleting" or "pendingimport" => "warn",
            "disabled" or "inactive" or "failed" or "implicitdeny" or "explicitdeny" or "denied" => "bad",
            _ => "stopped",
        };
        // The state word comes from the engine and is data, not a wording string.
        var indicator = StatusIndicator.Create(kind, state); indicator.Tag = "literal"; return indicator;
    }

    public static Border Divider() => Ui.Paint(new Border { Height = 1, Margin = new Thickness(0, 8, 0, 8) }, Border.BackgroundProperty, "Ln");

    public static FrameworkElement Stack(double gap, params UIElement[] children) => Ui.Column(gap, children);

    /// <summary>A card telling what is wrong or missing, with an optional action.</summary>
    public static FrameworkElement Notice(string kind, string text, string? actionLabel = null, Action? action = null)
    {
        var (fill, fore) = kind switch { "good" => ("GoodC", "Good"), "warn" => ("WarnC", "Warn"), "bad" => ("BadC", "Bad"), _ => ("InfoC", "Info") };
        var t = Ui.Text(text, Tokens.Type.Body, "Tx");
        var row = new StackPanel { Children = { t } };
        if (actionLabel is not null && action is not null) { var b = Ui.Action(actionLabel, action, "Outlined"); b.Margin = new Thickness(0, 8, 0, 0); b.HorizontalAlignment = HorizontalAlignment.Left; row.Children.Add(b); }
        var card = Ui.Card(row, fill, 12, fore);
        AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
        return card;
    }

    /// <summary>A wrapping row of buttons.</summary>
    public static WrapPanel Buttons(params UIElement[] buttons)
    {
        var p = new WrapPanel();
        foreach (var b in buttons) { if (b is FrameworkElement f) f.Margin = new Thickness(0, 0, 8, 8); p.Children.Add(b); }
        return p;
    }

    public static ProgressBar Bar(double value, double max, string name, string brush = "Accent")
    {
        var bar = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, max), Value = Math.Min(value, Math.Max(1, max)), Height = 6, MinWidth = 80 };
        AutomationProperties.SetName(bar, name);
        Ui.Paint(bar, ProgressBar.ForegroundProperty, brush); Ui.Paint(bar, ProgressBar.BackgroundProperty, "S3");
        return bar;
    }

    /// <summary>Counts as a small row of numbers with captions, for monitoring panels.</summary>
    public static FrameworkElement Tiles(IEnumerable<(string Caption, string Value)> tiles)
    {
        var grid = new UniformGrid { Rows = 1 };
        foreach (var (caption, value) in tiles)
        {
            var v = Ui.Text(value, Tokens.Type.Headline, "Tx", FontWeights.SemiBold, wrap: false); v.Tag = "literal";
            var tile = Ui.Card(Ui.Column(2, v, Ui.Muted(caption)), "S2", 12);
            tile.Margin = new Thickness(0, 0, 8, 0);
            grid.Children.Add(tile);
        }
        return grid;
    }
}
