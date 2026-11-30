using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme.Controls;

/// <summary>The title row of a page: title, optional count, an Info link and the page actions on the right.</summary>
public static class PageHeader
{
    public static FrameworkElement Create(string title, int? count = null, Action? info = null, params UIElement[] actions)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Ui.Title(title));
        if (count is { } n)
        {
            var c = Ui.Text("(" + n + ")", Tokens.Type.Headline, "Mut"); c.Margin = new Thickness(8, 0, 0, 0); c.Tag = "literal"; left.Children.Add(c);
        }
        if (info is not null)
        {
            var divider = Ui.Paint(new Border { Width = 1, Height = 18, Margin = new Thickness(12, 0, 8, 0) }, Border.BackgroundProperty, "Ln");
            left.Children.Add(divider);
            left.Children.Add(Ui.Link(Loc.T("ctl.info"), info));
        }
        grid.Children.Add(left);
        if (actions.Length > 0)
        {
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var a in actions) { if (a is FrameworkElement f) f.Margin = new Thickness(8, 0, 0, 0); right.Children.Add(a); }
            Grid.SetColumn(right, 1); grid.Children.Add(right);
        }
        return grid;
    }
}

/// <summary>A status as an icon and a word, so colour is never the only carrier of meaning.</summary>
public static class StatusIndicator
{
    public static FrameworkElement Create(string kind, string? text = null)
    {
        var (icon, brush, key) = kind switch
        {
            "good" => (0xe86f, "Good", "st.good"),
            "warn" => (0xe9e4, "Warn", "st.warn"),
            "bad" => (0xe5cd, "Bad", "st.bad"),
            "info" => (0xe5d5, "Info", "st.info"),
            _ => (0xe047, "Mut", "st.stopped"),
        };
        // Material Symbols subset: use a filled dot where the symbol set has no glyph, so the row stays aligned.
        var glyph = new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Ui.Paint(glyph, System.Windows.Shapes.Shape.FillProperty, brush);
        _ = icon;
        var label = Ui.Text(text ?? Loc.T(key), Tokens.Type.Body, brush, wrap: false);
        var row = Ui.Row(glyph, label);
        AutomationProperties.SetName(row, text ?? Loc.T(key));
        return row;
    }
}

/// <summary>A card with a header (title, description, actions) and a body.</summary>
public static class Container
{
    public static FrameworkElement Create(string title, UIElement body, string? description = null, params UIElement[] actions)
    {
        var head = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        head.ColumnDefinitions.Add(new ColumnDefinition()); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel(); titles.Children.Add(Ui.Heading(title));
        if (description is not null) titles.Children.Add(Ui.Muted(description));
        head.Children.Add(titles);
        if (actions.Length > 0)
        {
            var right = Ui.Row(actions); Grid.SetColumn(right, 1); head.Children.Add(right);
        }
        return Ui.Card(new StackPanel { Children = { head, body } });
    }
}

/// <summary>Label and value columns for a selected resource, like Objects, Size, Versioning.</summary>
public static class KeyValueSummary
{
    public static FrameworkElement Create(IEnumerable<(string Label, string Value, bool Literal)> pairs)
    {
        var list = pairs.ToList();
        var grid = new UniformGrid { Rows = 1, Columns = Math.Max(1, list.Count) };
        for (var i = 0; i < list.Count; i++)
        {
            var (label, value, literal) = list[i];
            var cell = new StackPanel { Margin = new Thickness(i == 0 ? 0 : 14, 0, 8, 0) };
            cell.Children.Add(Ui.Text(label, Tokens.Type.Label, "Mut", FontWeights.Medium, wrap: false));
            var v = Ui.Text(value, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: literal);
            if (literal) v.Tag = "literal";
            cell.Children.Add(v);
            var box = new Border { Child = cell, BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0) };
            Ui.Paint(box, Border.BorderBrushProperty, "Ln");
            grid.Children.Add(box);
        }
        return grid;
    }
}

/// <summary>Underline tabs. Each tab builds its content the first time it is shown and keeps it.</summary>
public sealed class TabStrip : StackPanel
{
    private readonly List<(string Key, string Label, Func<FrameworkElement> Build)> _tabs = [];
    private readonly Dictionary<string, FrameworkElement> _built = [];
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    private readonly Border _body = new();
    public string? Selected { get; private set; }
    public event Action<string>? Changed;

    public TabStrip(IEnumerable<(string Key, string Label, Func<FrameworkElement> Build)> tabs, string? selected = null)
    {
        _tabs.AddRange(tabs);
        var rule = Ui.Paint(new Border { BorderThickness = new Thickness(0, 0, 0, 1), Child = _strip }, Border.BorderBrushProperty, "Ln");
        Children.Add(rule);
        Children.Add(_body);
        Select(selected ?? _tabs.FirstOrDefault().Key);
    }

    public void Select(string? key)
    {
        if (key is null) return;
        Selected = key;
        _strip.Children.Clear();
        foreach (var (k, label, _) in _tabs)
        {
            var on = k == key;
            var t = Ui.Text(label, Tokens.Type.Body, on ? "Link" : "Dim", on ? FontWeights.Bold : FontWeights.Medium, wrap: false);
            var underline = Ui.Paint(new Border { Height = 3, CornerRadius = new CornerRadius(2, 2, 0, 0), Margin = new Thickness(0, 6, 0, 0) }, Border.BackgroundProperty, on ? "Link" : "S1");
            var b = new Button { Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(14, 8, 14, 0), MinHeight = 40, Content = new StackPanel { Children = { t, underline } } };
            AutomationProperties.SetName(b, label);
            AutomationProperties.SetItemStatus(b, on ? "selected" : "");
            var captured = k; b.Click += (_, _) => { Select(captured); Changed?.Invoke(captured); };
            _strip.Children.Add(b);
        }
        var current = _tabs.First(x => x.Key == key);
        if (!_built.TryGetValue(key, out var content)) _built[key] = content = current.Build();
        _body.Child = content;
        Motion.Enter(content, "tab-change");
    }
}

/// <summary>Stacked, dismissible messages at the top of a page.</summary>
public sealed class Flashbar : StackPanel
{
    public void Add(string kind, string text, string? actionLabel = null, Action? action = null, bool dismissible = true)
    {
        var (fill, fore) = kind switch { "good" => ("GoodC", "Good"), "warn" => ("WarnC", "Warn"), "bad" => ("BadC", "Bad"), _ => ("InfoC", "Info") };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var t = Ui.Text(text, Tokens.Type.Body, "Tx"); t.Margin = new Thickness(0, 0, 12, 0);
        row.Children.Add(t);
        var card = Ui.Card(row, fill, 12, fore);
        card.Margin = new Thickness(0, 0, 0, 8); card.CornerRadius = Tokens.Sm;
        AutomationProperties.SetLiveSetting(card, AutomationLiveSetting.Polite);
        if (actionLabel is not null && action is not null) { var a = Ui.Action(actionLabel, action, "Outlined"); Grid.SetColumn(a, 1); row.Children.Add(a); }
        if (dismissible)
        {
            var x = Ui.IconButton(0xe5cd, Loc.T("flash.dismiss"), () => Children.Remove(card)); x.Width = 32; x.Height = 32; x.MinHeight = 32;
            Grid.SetColumn(x, 2); row.Children.Add(x);
        }
        Children.Add(card);
        Motion.Enter(card, "message-bar");
    }
}

/// <summary>Editable key and value pairs. Raises <see cref="Changed"/> after every edit.</summary>
public sealed class TagEditor : StackPanel
{
    private readonly List<(string Key, string Value)> _tags = [];
    public event Action? Changed;
    public IReadOnlyList<(string Key, string Value)> Tags => _tags.Where(t => t.Key.Trim().Length > 0).ToList();

    public TagEditor(IEnumerable<(string, string)>? initial = null)
    {
        if (initial is not null) _tags.AddRange(initial);
        Render();
    }

    private void Render()
    {
        Children.Clear();
        if (_tags.Count == 0) Children.Add(Ui.Muted(Loc.T("tag.none")));
        for (var i = 0; i < _tags.Count; i++)
        {
            var index = i;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var key = Ui.Input(_tags[i].Key, Loc.T("tag.key")); var value = Ui.Input(_tags[i].Value, Loc.T("tag.value"));
            value.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(value, 1);
            key.TextChanged += (_, _) => { _tags[index] = (key.Text, _tags[index].Value); Changed?.Invoke(); };
            value.TextChanged += (_, _) => { _tags[index] = (_tags[index].Key, value.Text); Changed?.Invoke(); };
            var remove = Ui.IconButton(0xe5cd, Loc.T("tag.remove", _tags[i].Key), () => { _tags.RemoveAt(index); Render(); Changed?.Invoke(); });
            Grid.SetColumn(remove, 2);
            row.Children.Add(key); row.Children.Add(value); row.Children.Add(remove);
            Children.Add(row);
        }
        var add = Ui.Action(Loc.T("tag.add"), () => { _tags.Add(("", "")); Render(); Changed?.Invoke(); }, "Outlined", 0xe145);
        add.HorizontalAlignment = HorizontalAlignment.Left;
        Children.Add(add);
    }
}

/// <summary>A list or main area with a resizable details panel below it. Dragging the handle resizes it.</summary>
public sealed class SplitPanel : Grid
{
    private readonly RowDefinition _top = new() { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 };
    private readonly RowDefinition _gap = new() { Height = new GridLength(0) };
    private readonly RowDefinition _bottom = new() { Height = new GridLength(0), MinHeight = 0 };
    private readonly Border _bottomHost = new();
    private readonly GridSplitter _splitter;
    public bool IsOpen { get; private set; }
    public event Action? Closed;

    public SplitPanel(UIElement top)
    {
        RowDefinitions.Add(_top); RowDefinitions.Add(_gap); RowDefinitions.Add(_bottom);
        SetRow((FrameworkElement)top, 0); Children.Add(top);
        var pill = Ui.Paint(new Border { Width = 56, Height = 8, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center }, Border.BorderBrushProperty, "Ln2");
        _splitter = new GridSplitter { Height = 14, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center, ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = System.Windows.Media.Brushes.Transparent, Visibility = Visibility.Collapsed, Cursor = Cursors.SizeNS, Focusable = true };
        _splitter.Template = new ControlTemplate(typeof(GridSplitter)) { VisualTree = new FrameworkElementFactory(typeof(Border)) };
        _splitter.ToolTip = Loc.T("split.resize");
        AutomationProperties.SetName(_splitter, Loc.T("split.resize"));
        SetRow(_splitter, 1); Children.Add(_splitter);
        _splitterPill = pill; SetRow(pill, 1); pill.IsHitTestVisible = false; pill.Visibility = Visibility.Collapsed; Children.Add(pill);
        var panel = Ui.Paint(_bottomHost, Border.BackgroundProperty, "S1");
        SetRow(panel, 2); Children.Add(panel);
    }

    private readonly Border _splitterPill;

    /// <summary>Shows details in the lower panel. Pass a header-less element; the panel adds the close button.</summary>
    public void Open(FrameworkElement details, double height = 280)
    {
        var grid = new Grid();
        grid.Children.Add(details);
        var close = Ui.IconButton(0xe5cd, Loc.T("split.close"), Close); close.HorizontalAlignment = HorizontalAlignment.Right; close.VerticalAlignment = VerticalAlignment.Top; close.Margin = new Thickness(0, 4, 4, 0);
        grid.Children.Add(close);
        _bottomHost.Child = grid;
        if (!IsOpen) { _bottom.Height = new GridLength(height); _bottom.MinHeight = 120; _gap.Height = new GridLength(14); }
        _splitter.Visibility = Visibility.Visible; _splitterPill.Visibility = Visibility.Visible;
        IsOpen = true;
        Motion.Enter(details, "split-panel");
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _bottomHost.Child = null; _bottom.MinHeight = 0; _bottom.Height = new GridLength(0); _gap.Height = new GridLength(0);
        _splitter.Visibility = Visibility.Collapsed; _splitterPill.Visibility = Visibility.Collapsed;
        Closed?.Invoke();
    }
}
