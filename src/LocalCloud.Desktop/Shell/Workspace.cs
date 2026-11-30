using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Theme;
using LocalCloud.Workspace;

namespace LocalCloud.Desktop.Shell;

/// <summary>The tabbed area. Two implementations share it: dockview with native panes, and a plain tab strip.</summary>
public interface IWorkspace
{
    FrameworkElement View { get; }
    string? ActiveId { get; }
    IReadOnlyCollection<string> OpenIds { get; }
    event Action<string>? CloseRequested;
    event Action<string?>? ActiveChanged;
    event Action<string>? LayoutChanged;
    event Action<byte[]?>? FileDropped;
    void Open(string id, string title, FrameworkElement content);
    void Activate(string id);
    void Close(string id);
    void SetTitle(string id, string title);
    void RestoreLayout(string layout, Func<string, FrameworkElement?> factory);
    string? LayoutSnapshot { get; }
    string Kind { get; }
}

/// <summary>Dockview for tabs, splits and drag; native WPF content sits over the panel rectangles.</summary>
public sealed class DockWorkspace : IWorkspace
{
    private readonly DockHost _dock = new();
    private readonly HashSet<string> _open = new();
    private string? _snapshot;

    public DockWorkspace(string profileFolder, Action<bool, string?> started)
    {
        _dock.LayoutChanged += l => { _snapshot = l; LayoutChanged?.Invoke(l); };
        _dock.CloseRequested += id => CloseRequested?.Invoke(id);
        _dock.ActiveChanged += id => ActiveChanged?.Invoke(id);
        _dock.FileDropped += b => FileDropped?.Invoke(b);
        _dock.Loaded += async (_, _) =>
        {
            try { await _dock.StartAsync(profileFolder); started(true, null); }
            catch (Exception e) { started(false, e.Message); }
        };
    }

    public DockHost Dock => _dock;
    public FrameworkElement View => _dock;
    public string? ActiveId => _dock.ActiveId;
    public IReadOnlyCollection<string> OpenIds => _open;
    public string Kind => "dockview";
    public string? LayoutSnapshot => _snapshot;
    public event Action<string>? CloseRequested;
    public event Action<string?>? ActiveChanged;
    public event Action<string>? LayoutChanged;
    public event Action<byte[]?>? FileDropped;

    public void Open(string id, string title, FrameworkElement content) { _open.Add(id); _dock.Open(id, title, content); }
    public void Activate(string id) => _dock.Activate(id);
    public void Close(string id) { _open.Remove(id); _dock.Close(id); }
    public void SetTitle(string id, string title) => _dock.SetTitle(id, title);

    public void RestoreLayout(string layout, Func<string, FrameworkElement?> factory)
    {
        _dock.ContentFactory = factory;
        _dock.Restored += (ok, ids) => { if (ok) foreach (var id in ids) _open.Add(id); };
        _dock.Restore(layout);
    }
}

/// <summary>A tab strip over one content area. Used by the probe and as the fallback when the web layer cannot start.</summary>
public sealed class PlainWorkspace : IWorkspace
{
    private readonly Grid _root = new();
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal };
    private readonly Border _content = new();
    private readonly Dictionary<string, (ToggleButton Tab, FrameworkElement Content)> _tabs = new();
    private readonly Dictionary<string, Button> _closeButtons = new();
    private Button? _more;

    public PlainWorkspace()
    {
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition());
        var scroller = new ScrollViewer { Content = _strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(8, 6, 8, 2) };
        Ui.Paint(scroller, Control.BackgroundProperty, "S0");
        AutomationProperties.SetAutomationId(scroller, "chrome.tabs");
        var header = new Grid(); Grid.SetRow(header, 0);
        header.ColumnDefinitions.Add(new ColumnDefinition()); header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(scroller);
        Button? more = null; more = LocalCloud.Desktop.Theme.Ui.IconButton(0xe5d3, LocalCloud.Desktop.Services.Loc.T("tabs.overflow"), () => ShowAllTabs(more!));
        Grid.SetColumn(more, 1); more.Margin = new Thickness(0, 4, 8, 0); header.Children.Add(more);
        _more = more;
        void Relabel() { var name = LocalCloud.Desktop.Services.Loc.T("tabs.overflow"); System.Windows.Automation.AutomationProperties.SetName(_more, name); _more.ToolTip = name; }
        LocalCloud.Desktop.Services.Loc.Changed += Relabel; LocalCloud.Desktop.Services.Wording.Changed += Relabel;
        LocalCloud.Desktop.Theme.Ui.Paint(header, Panel.BackgroundProperty, "S0");
        _root.Children.Add(header);
        Grid.SetRow(_content, 1);
        _root.Children.Add(_content);
    }

    private void ShowAllTabs(Button anchor)
    {
        var menu = new MenuPanel();
        foreach (var (key, v) in _tabs) { var id = key; var title = v.Tab.Tag is TextBlock b ? b.Text : id; menu.Item(title, null, () => Activate(id), selected: id == ActiveId); }
        Popups.Show(anchor, menu, 280, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    public FrameworkElement View => _root;
    public string? ActiveId { get; private set; }
    public IReadOnlyCollection<string> OpenIds => _tabs.Keys;
    public string Kind => "plain";
    public string? LayoutSnapshot => null;
    public event Action<string>? CloseRequested;
    public event Action<string?>? ActiveChanged;
    public event Action<string>? LayoutChanged;
#pragma warning disable CS0067
    public event Action<byte[]?>? FileDropped;
#pragma warning restore CS0067

    public void Open(string id, string title, FrameworkElement content)
    {
        if (_tabs.TryGetValue(id, out var existing)) { _tabs[id] = (existing.Tab, content); if (ActiveId == id) _content.Child = content; return; }
        var tab = new ToggleButton { Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 4, 0), MinHeight = 36 };
        var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = Ui.Icon(0xe5cd, 16), Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(0), MinWidth = 28, MinHeight = 28, Margin = new Thickness(8, 0, -6, 0) };
        AutomationProperties.SetName(close, LocalCloud.Desktop.Services.Loc.T("tabs.close", title));
        close.Click += (_, _) => CloseRequested?.Invoke(id);
        _closeButtons[id] = close;
        tab.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { label, close } };
        AutomationProperties.SetName(tab, title);
        tab.Tag = label;
        tab.Click += (_, _) => Activate(id);
        _tabs[id] = (tab, content);
        _strip.Children.Add(tab);
        Activate(id);
        LayoutChanged?.Invoke(string.Join(",", _tabs.Keys));
    }

    public void Activate(string id)
    {
        if (!_tabs.TryGetValue(id, out var t)) return;
        foreach (var (key, v) in _tabs) v.Tab.IsChecked = key == id;
        ActiveId = id;
        t.Tab.BringIntoView();
        _content.Child = t.Content;
        ActiveChanged?.Invoke(id);
    }

    public void Close(string id)
    {
        if (!_tabs.Remove(id, out var t)) return;
        _closeButtons.Remove(id);
        _strip.Children.Remove(t.Tab);
        if (ActiveId == id)
        {
            ActiveId = null; _content.Child = null;
            var next = _tabs.Keys.LastOrDefault();
            if (next is not null) Activate(next); else ActiveChanged?.Invoke(null);
        }
        LayoutChanged?.Invoke(string.Join(",", _tabs.Keys));
    }

    public void SetTitle(string id, string title)
    {
        if (_tabs.TryGetValue(id, out var t) && t.Tab.Tag is TextBlock b) { b.Text = title; AutomationProperties.SetName(t.Tab, title); if (_closeButtons.TryGetValue(id, out var cb)) { AutomationProperties.SetName(cb, LocalCloud.Desktop.Services.Loc.T("tabs.close", title)); cb.ToolTip = null; } }
    }

    public void RestoreLayout(string layout, Func<string, FrameworkElement?> factory) { }
}
