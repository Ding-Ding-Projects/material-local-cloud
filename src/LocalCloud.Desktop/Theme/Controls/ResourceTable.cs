using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme.Controls;

/// <summary>
/// One column. <see cref="Width"/> of 0 shares the leftover room. <see cref="Sort"/> overrides the text used for sorting
/// (for sizes and dates). <see cref="Cell"/> replaces the plain text cell, for example with a status indicator.
/// </summary>
public sealed record Column<T>(string Key, string Header, Func<T, string> Text, double Width = 0, bool Sortable = true, bool Mono = false, bool IsLink = false,
    Func<T, FrameworkElement>? Cell = null, bool Default = true, bool LiteralText = true, Func<T, IComparable>? Sort = null);

/// <summary>An action on the selected rows. <see cref="Single"/> needs exactly one row, otherwise one or more.</summary>
public sealed record BulkAction<T>(string Label, Action<IReadOnlyList<T>> Run, bool NeedsSelection = true, bool Single = false);

/// <summary>
/// A console table: filter, sort, paging, row selection with checkboxes, column preferences kept between runs, bulk actions,
/// refresh, and empty, loading and error states. Set the data with <see cref="SetItems"/>; it never reads from the engine itself.
/// </summary>
public sealed class ResourceTable<T> : Border
{
    private enum Phase { Loading, Ready, Error }

    private readonly IReadOnlyList<Column<T>> _cols;
    private readonly Func<T, string> _id;
    private readonly Settings? _settings;
    private readonly string _prefs, _name;
    private readonly SearchBox _search;
    private readonly StackPanel _toolbarTail = new() { Orientation = Orientation.Horizontal };
    private readonly Border _pagerHost = new();
    private readonly Border _body = new();
    private readonly TextBlock _count = Ui.Muted("");
    private List<T> _items = [];
    private Phase _phase = Phase.Loading;
    private string? _error, _sortKey, _active;
    private readonly HashSet<string> _shownIds = new();
    private bool _rendered, _resort;
    private bool _asc = true;
    private int _page, _size = 10;
    private readonly HashSet<string> _selected = [], _hidden = [];

    public List<BulkAction<T>> BulkActions { get; } = [];
    public string? EmptyText { get; set; }
    public (string Label, Action Run)? EmptyAction { get; set; }
    public Action? OnRefresh { get; set; }
    public event Action<T?>? ActiveChanged;
    public event Action<IReadOnlyList<T>>? SelectionChanged;

    public IReadOnlyList<T> Selected => _items.Where(i => _selected.Contains(_id(i))).ToList();
    public T? Active => _active is null ? default : _items.FirstOrDefault(i => _id(i) == _active);
    public IReadOnlyList<T> Items => _items;
    public int PageSize => _size;
    public int PageIndex => _page;
    public bool IsLoading => _phase == Phase.Loading;

    public ResourceTable(string name, IReadOnlyList<Column<T>> columns, Func<T, string> id, Settings? settings, string prefsKey, string filterPlaceholder)
    {
        _name = name; _cols = columns; _id = id; _settings = settings; _prefs = "table." + prefsKey;
        foreach (var k in settings?.GetList(_prefs + ".hidden") ?? []) _hidden.Add(k);
        if (settings is not null && !settings.GetList(_prefs + ".hidden").Any()) foreach (var c in columns.Where(c => !c.Default)) _hidden.Add(c.Key);
        _size = settings?.GetInt(_prefs + ".size", 10) ?? 10;
        _search = new SearchBox(filterPlaceholder, filterPlaceholder);
        _search.Changed += () => { _page = 0; Render(); };
        var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 160 });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolbar.Children.Add(_search.WithBuilder(_prefs));
        _pagerHost.Margin = new Thickness(12, 0, 0, 0); Grid.SetColumn(_pagerHost, 1); toolbar.Children.Add(_pagerHost);
        var prefs = Ui.IconButton(0xe429, Loc.T("tbl.columns"), () => ShowPreferences(_prefsButton!)); _prefsButton = prefs;
        Grid.SetColumn(prefs, 2); toolbar.Children.Add(prefs);
        var card = Ui.Card(_body, "S1", 0); card.CornerRadius = Tokens.Sm;
        // The filter row folds away; the choice is saved, and a filter that is still active is named while the row is folded.
        var open = settings?.GetBool(_prefs + ".filtersOpen", true) ?? true;
        var activeNote = Ui.Muted(""); activeNote.Margin = new Thickness(8, 0, 0, 0); activeNote.VerticalAlignment = VerticalAlignment.Center;
        Button? fold = null;
        void ApplyFold()
        {
            toolbar.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            var label = Loc.T(open ? "tbl.filters.hide" : "tbl.filters.show");
            if (fold is not null) { fold.Content = Ui.Row(Ui.Icon(open ? 0xe5ce : 0xe5cf, 18, "Dim"), Ui.Text(label, Tokens.Type.Label, "Tx", wrap: false)); System.Windows.Automation.AutomationProperties.SetName(fold, label); System.Windows.Automation.AutomationProperties.SetItemStatus(fold, open ? "expanded" : "collapsed"); }
            activeNote.Text = !open && _search.Text.Length > 0 ? Loc.T("tbl.filters.active", _search.Text) : "";
            activeNote.Visibility = activeNote.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        fold = Ui.Action("", () => { open = !open; settings?.Set(_prefs + ".filtersOpen", open); ApplyFold(); }, "Quiet");
        _search.Changed += ApplyFold;
        ApplyFold();
        var foldRow = Ui.Row(fold, activeNote); foldRow.Margin = new Thickness(0, 0, 0, 4);
        Child = new StackPanel { Children = { foldRow, toolbar, _count, card } };
        _count.Margin = new Thickness(0, 0, 0, 6);
        Render();
    }

    private Button? _prefsButton;

    // ---- data -----------------------------------------------------------------------------------------------

    public void SetItems(IEnumerable<T> items)
    {
        _items = items.ToList(); _phase = Phase.Ready; _error = null;
        var ids = _items.Select(_id).ToHashSet();
        _selected.RemoveWhere(s => !ids.Contains(s));
        if (_active is not null && !ids.Contains(_active)) { _active = null; ActiveChanged?.Invoke(default); }
        Render(); SelectionChanged?.Invoke(Selected);
    }

    public void SetLoading() { _phase = Phase.Loading; Render(); }
    public void SetError(string message) { _phase = Phase.Error; _error = message; Render(); }

    /// <summary>Selects one row as the active one, as if it had been clicked.</summary>
    public void Activate(string? id)
    {
        _active = id; Render(); ActiveChanged?.Invoke(Active);
    }

    /// <summary>The "Actions" menu button for the page header. Entries enable and disable with the selection.</summary>
    public Button ActionsButton()
    {
        Button? button = null;
        button = Ui.Action(Loc.T("tbl.actions") + "  ▾", () =>
        {
            var menu = new MenuPanel();
            var sel = Selected;
            foreach (var a in BulkActions)
            {
                var enabled = !a.NeedsSelection || (a.Single ? sel.Count == 1 : sel.Count >= 1);
                var run = a;
                menu.Item(a.Label, null, () => run.Run(Selected), enabled);
            }
            Popups.Show(button!, menu, 220);
        }, "Outlined", name: Loc.T("tbl.actions"));
        return button;
    }

    /// <summary>The round Refresh button that calls <see cref="OnRefresh"/>.</summary>
    public Button RefreshButton()
    {
        var b = Ui.IconButton(0xe5d5, Loc.T("tbl.refresh"), () => { SetLoading(); OnRefresh?.Invoke(); });
        return b;
    }

    // ---- view -----------------------------------------------------------------------------------------------

    private IEnumerable<Column<T>> Visible => _cols.Where(c => !_hidden.Contains(c.Key));

    private List<T> Filtered()
    {
        var shown = _items.Where(i => _search.Matches(string.Join(' ', _cols.Select(c => c.Text(i))))).ToList();
        if (_sortKey is not null && _cols.FirstOrDefault(c => c.Key == _sortKey) is { } col)
        {
            Func<T, IComparable> key = col.Sort ?? (i => col.Text(i).ToLowerInvariant());
            shown = (_asc ? shown.OrderBy(key) : shown.OrderByDescending(key)).ToList();
        }
        return shown;
    }

    private void ApplyColumns(Grid grid, bool leadingCheck)
    {
        if (leadingCheck) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        foreach (var c in Visible) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c.Width <= 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(c.Width), MinWidth = c.Width <= 0 ? 80 : 0 });
    }

    private void Render()
    {
        var filtered = Filtered();
        var pages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)_size));
        _page = Math.Clamp(_page, 0, pages - 1);
        var pageItems = filtered.Skip(_page * _size).Take(_size).ToList();
        _count.Text = _selected.Count > 0 ? Loc.T("tbl.selected", _selected.Count) : "";
        _count.Visibility = _selected.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RenderPager(pages);

        var stack = new StackPanel();
        stack.Children.Add(Header(pageItems));
        stack.Children.Add(Ui.Paint(new Border { Height = 1 }, Border.BackgroundProperty, "Ln"));
        switch (_phase)
        {
            case Phase.Loading:
                stack.Children.Add(State(Loc.T("tbl.loading"), null, null, loading: true));
                break;
            case Phase.Error:
                stack.Children.Add(State(Loc.T("tbl.error") + (_error is null ? "" : "  " + _error), Loc.T("tbl.retry"), () => { SetLoading(); OnRefresh?.Invoke(); }, error: true));
                break;
            default:
                if (_items.Count == 0) stack.Children.Add(State(EmptyText ?? Loc.T("tbl.empty"), EmptyAction?.Label, EmptyAction?.Run));
                else if (filtered.Count == 0) stack.Children.Add(State(Loc.T("tbl.noMatch"), null, null));
                else for (var i = 0; i < pageItems.Count; i++) stack.Children.Add(RowFor(pageItems[i], i));
                break;
        }
        _body.Child = stack;
        if (_items.Count > 0) _rendered = true;
        _resort = false;
        AutomationProperties.SetName(_body, _name);
    }

    private FrameworkElement Header(List<T> pageItems)
    {
        var grid = new Grid { Height = 40 };
        ApplyColumns(grid, true);
        var all = new CheckBox { Style = (Style)Application.Current.FindResource("Check"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsThreeState = true };
        var ids = pageItems.Select(_id).ToList();
        var count = ids.Count(_selected.Contains);
        all.IsChecked = ids.Count > 0 && count == ids.Count ? true : count == 0 ? false : null;
        AutomationProperties.SetName(all, Loc.T("tbl.selectAll"));
        all.Click += (_, _) =>
        {
            var select = count != ids.Count;
            foreach (var id in ids) { if (select) _selected.Add(id); else _selected.Remove(id); }
            Render(); SelectionChanged?.Invoke(Selected);
        };
        grid.Children.Add(all);
        var col = 1;
        foreach (var c in Visible)
        {
            var label = Ui.Text(c.Header, Tokens.Type.Label, "Tx", FontWeights.Bold, wrap: false);
            FrameworkElement content = label;
            if (_sortKey == c.Key) content = Ui.Row(label, Ui.Icon(_asc ? 0xe5d8 : 0xe5db, 16, "Dim"));
            var key = c.Key;
            var b = new Button { Content = content, Style = (Style)Application.Current.FindResource("Quiet"), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 0, 8, 0), MinHeight = 36, IsEnabled = c.Sortable };
            AutomationProperties.SetName(b, c.Sortable ? Loc.T("tbl.sortBy", c.Header) : c.Header);
            b.Click += (_, _) => { if (_sortKey == key) _asc = !_asc; else { _sortKey = key; _asc = true; } _resort = true; Render(); };
            Grid.SetColumn(b, col++); grid.Children.Add(b);
        }
        return grid;
    }

    private FrameworkElement RowFor(T item, int index)
    {
        var id = _id(item);
        var grid = new Grid { MinHeight = 38 };
        ApplyColumns(grid, true);
        var check = new CheckBox { Style = (Style)Application.Current.FindResource("Check"), IsChecked = _selected.Contains(id), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(check, Loc.T("tbl.selectRow", Visible.First().Text(item))); check.Tag = "literal-name";
        check.Click += (_, _) => { if (check.IsChecked == true) _selected.Add(id); else _selected.Remove(id); Render(); SelectionChanged?.Invoke(Selected); };
        grid.Children.Add(check);
        var col = 1;
        foreach (var c in Visible)
        {
            FrameworkElement cell;
            if (c.Cell is not null) cell = c.Cell(item);
            else
            {
                var t = Ui.Text(c.Text(item), Tokens.Type.Body, c.IsLink ? "Link" : "Tx", c.IsLink ? FontWeights.Medium : FontWeights.Normal, mono: c.Mono, wrap: false);
                if (c.LiteralText) t.Tag = "literal";
                cell = t;
            }
            cell.Margin = new Thickness(8, 0, 8, 0); cell.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cell, col++); grid.Children.Add(cell);
        }
        var row = new ToggleButton { Content = grid, Style = (Style)Application.Current.FindResource("Row"), IsChecked = _active == id || _selected.Contains(id), HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0), MinHeight = 38 * Tokens.Density };
        AutomationProperties.SetName(row, string.Join(", ", Visible.Select(c => c.Text(item))));
        row.Tag = "literal-name"; // the name is the row's own data joined, not a wording string
        row.Click += (_, _) => { _active = id; Render(); ActiveChanged?.Invoke(item); if (_body.Child is Panel p) { var chosen = p.Children.OfType<ToggleButton>().FirstOrDefault(b => b.IsChecked == true); if (chosen is not null) Motion.Flash(chosen, "table-row"); } };
        var isNew = _shownIds.Add(id);
        if (!_rendered || _resort) Motion.Enter(row, _resort ? "table-row" : "list-stagger", Math.Min(index, 12));
        else if (isNew) Motion.Enter(row, "table-row", Math.Min(index, 12));
        return row;
    }

    private FrameworkElement State(string text, string? actionLabel, Action? action, bool loading = false, bool error = false)
    {
        var panel = new StackPanel { Margin = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Center };
        var t = Ui.Text(text, Tokens.Type.Body, error ? "Bad" : "Mut"); t.HorizontalAlignment = HorizontalAlignment.Center; t.TextAlignment = TextAlignment.Center;
        panel.Children.Add(t);
        if (loading)
        {
            var bar = new ProgressBar { IsIndeterminate = true, Height = 4, Width = 180, Margin = new Thickness(0, 12, 0, 0) };
            AutomationProperties.SetName(bar, text);
            Ui.Paint(bar, ProgressBar.ForegroundProperty, "Accent"); Ui.Paint(bar, ProgressBar.BackgroundProperty, "S3");
            panel.Children.Add(bar);
        }
        if (actionLabel is not null && action is not null)
        {
            var b = Ui.Action(actionLabel, action, error ? "Outlined" : "Filled"); b.HorizontalAlignment = HorizontalAlignment.Center; b.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(b);
        }
        AutomationProperties.SetLiveSetting(panel, error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        return panel;
    }

    private void RenderPager(int pages)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var prev = Ui.IconButton(0xe5cb, Loc.T("tbl.prev"), () => { _page--; _resort = true; Render(); }); prev.IsEnabled = _page > 0;
        row.Children.Add(prev);
        var first = Math.Max(0, Math.Min(_page - 2, pages - 5)); var last = Math.Min(pages - 1, first + 4);
        for (var p = first; p <= last; p++)
        {
            var index = p;
            var digit = Ui.Text((p + 1).ToString(CultureInfo.InvariantCulture), Tokens.Type.Body, "Tx", wrap: false); digit.HorizontalAlignment = HorizontalAlignment.Center; digit.Tag = "literal";
            var b = new ToggleButton { Content = digit, IsChecked = p == _page, Style = (Style)Application.Current.FindResource("Row"), MinWidth = 36, Width = 36, Height = 32, MinHeight = 32, Padding = new Thickness(2, 0, 2, 0), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 2, 0) };
            AutomationProperties.SetName(b, Loc.T("tbl.page", p + 1));
            b.Click += (_, _) => { _page = index; _resort = true; Render(); };
            row.Children.Add(b);
        }
        var next = Ui.IconButton(0xe5cc, Loc.T("tbl.next"), () => { _page++; _resort = true; Render(); }); next.IsEnabled = _page < pages - 1;
        row.Children.Add(next);
        _pagerHost.Child = row;
    }

    private void ShowPreferences(FrameworkElement anchor)
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Ui.Heading(Loc.T("tbl.columns")));
        panel.Children.Add(new Border { Height = 8 });
        panel.Children.Add(Ui.Muted(Loc.T("tbl.visibleColumns")));
        foreach (var c in _cols)
        {
            var key = c.Key;
            var check = new CheckBox { Style = (Style)Application.Current.FindResource("Check"), Content = Ui.Text(c.Header), IsChecked = !_hidden.Contains(key), Margin = new Thickness(0, 6, 0, 0) };
            AutomationProperties.SetName(check, c.Header);
            check.Click += (_, _) =>
            {
                if (check.IsChecked == true) _hidden.Remove(key); else if (Visible.Count() > 1) _hidden.Add(key); else check.IsChecked = true;
                _settings?.Set(_prefs + ".hidden", _hidden.Count == 0 ? ["-"] : _hidden.ToList());
                Render();
            };
            panel.Children.Add(check);
        }
        panel.Children.Add(new Border { Height = 12 });
        panel.Children.Add(Ui.Muted(Loc.T("tbl.pageSize")));
        var sizes = Ui.Segments([("10", "10"), ("20", "20"), ("50", "50")], _size.ToString(CultureInfo.InvariantCulture), v =>
        {
            _size = int.Parse(v, CultureInfo.InvariantCulture); _page = 0; _settings?.Set(_prefs + ".size", _size); Render();
        }, Loc.T("tbl.pageSize"));
        panel.Children.Add(sizes);
        Popups.Show(anchor, panel, 260, PlacementMode.Bottom, 520);
    }
}
