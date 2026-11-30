using AppLanguage = LocalCloud.Desktop.Services.Language;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Shapes;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Shell;

public sealed record Command(string Id, string Title, string? Detail, int Icon, Action Run);

/// <summary>The window: custom title bar, rail of destinations, tabbed workspace, inspector and status bar.</summary>
public sealed partial class MainWindow : Window
{
    private readonly Settings _settings;
    private readonly bool _probe;
    private readonly EngineHost _engine;
    private readonly IReadOnlyList<PageInfo> _pages;
    private readonly Dictionary<string, (PageBase Page, Border Holder)> _instances = new();
    private readonly PageContext _context;
    private readonly List<(DateTime At, string Kind, string Text)> _notifications = new();
    private readonly Grid _overlay = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _toasts = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 20, 44) };
    private readonly Border _railHost = new(), _titleHost = new(), _statusHost = new(), _inspectorHost = new(), _workspaceHost = new();
    private readonly ColumnDefinition _railColumn = new(), _inspectorColumn = new() { Width = new GridLength(0) };
    private IWorkspace _workspace;
    private FrameworkElement? _inspected;
    private bool _compactRail, _inspectorOpen, _ready;
    private Action? _overlayClosed;
    private readonly string _version;
    private readonly string _built;

    public IWorkspace Workspace => _workspace;
    public IReadOnlyList<PageInfo> Pages => _pages;
    public EngineHost Engine => _engine;
    public string ActivePageId => _workspace.ActiveId ?? "";

    public MainWindow(Settings settings, bool probe)
    {
        _settings = settings; _probe = probe;
        Loc.Register(ShellStrings.All);
        _engine = new EngineHost(settings);
        _pages = PageRegistry.Discover();
        _context = new PageContext(settings, _engine, OpenPage, Notify, Inspect)
        {
            ApplyWording = HandleWording,
            ClearWording = ClearWording,
            Rebuild = () => RebuildAll(),
        };
        foreach (var info in _pages) Loc.Register(PageRegistry.Create(info, _context).Strings);

        var asm = Assembly.GetExecutingAssembly();
        _version = asm.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
        var stamp = asm.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildTimestamp")?.Value;
        _built = DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
            ? t.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) : "unknown";

        Title = "Material Local Cloud";
        MinWidth = 960; MinHeight = 640; Width = 1440; Height = 960;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = Tokens.Sans;
        UseLayoutRounding = true;
        AllowDrop = true;
        Icon = null;
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 48, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0) });
        Ui.Paint(this, BackgroundProperty, "Bg");

        _workspace = _probe ? new PlainWorkspace() : CreateDock();
        WireWorkspace();
        Content = BuildRoot();
        ApplySettings(first: true);
        PreviewKeyDown += OnKey;
        PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) HandleWording(ReadSmall(files[0])); };
        SizeChanged += (_, _) => { var compact = ActualWidth < 1100; if (compact != _compactRail) { _compactRail = compact; BuildRail(); } };
        settings.Changed += key => { if (_ready && !key.StartsWith("workspace") && !key.StartsWith("onboarding") && !key.StartsWith("engine") && key != "onboarded" && key != "wording.loaded") Dispatcher.BeginInvoke(() => ApplySettings()); };
        Loc.Changed += () => Dispatcher.BeginInvoke(() => RebuildAll());
        _engine.Changed += () => Dispatcher.BeginInvoke(() => { BuildTitle(); BuildStatus(); foreach (var (p, _) in _instances.Values) p.Refresh(); });
        Loaded += (_, _) => { _compactRail = ActualWidth < 1100; BuildRail(); if (!_probe) _engine.Begin(); OpenInitialTabs(); _ready = true; };
        Closed += (_, _) => _engine.Dispose();
    }

    private static byte[]? ReadSmall(string path)
    {
        try { var f = new FileInfo(path); return f.Length > Wording.MaxBytes ? null : File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- settings --------------------------------------------------------------------------------------------

    public void ApplySettings(bool first = false)
    {
        AppLanguage lang = _settings.GetString("lang", "en") switch { "yue" => AppLanguage.Cantonese, "both" => AppLanguage.Both, _ => AppLanguage.English };
        Motion.UserReduced = _settings.GetBool("motion.reduced", false);
        Motion.Master = _settings.GetBool("motion.master", true);
        Motion.Speed = _settings.GetDouble("motion.speed", 1);
        Wording.Suspended = _settings.GetBool("school", false);
        Tokens.Apply(Application.Current.Resources, _settings.GetString("theme", "dark"), _settings.GetString("accent", Tokens.DefaultAccent), _settings.GetBool("contrast", false));
        PushDockTheme();
        Loc.Configure(lang, _settings.GetInt("funny", 0), _settings.GetBool("emoji", true));
        if (first) return;
    }

    private void PushDockTheme()
    {
        if (_workspace is not DockWorkspace d) return;
        string Hex(string key) { var c = (Color)Application.Current.Resources[key + "Color"]; return $"#{c.R:X2}{c.G:X2}{c.B:X2}"; }
        d.Dock.SetTheme(new Dictionary<string, string> { ["surface"] = Hex("Bg"), ["tab"] = Hex("S0"), ["tab-active"] = Hex("S2"), ["on"] = Hex("Tx"), ["on-muted"] = Hex("Dim"), ["outline"] = Hex("Ln"), ["accent"] = Hex("Accent") });
    }

    // ---- workspace ------------------------------------------------------------------------------------------

    private DockWorkspace CreateDock() => new(System.IO.Path.Combine(_settings.Folder, "webview"), (ok, error) =>
    {
        if (ok) { PushDockTheme(); return; }
        Dispatcher.BeginInvoke(() => { Notify(Loc.T("fallback.plain", error ?? ""), "warn"); SwitchToPlain(); });
    });

    private void WireWorkspace()
    {
        _workspace.CloseRequested += RequestClose;
        _workspace.ActiveChanged += _ => { if (_ready) { BuildRail(); BuildStatus(); if (_workspace.ActiveId is { } id && _instances.TryGetValue(id, out var x)) x.Page.Refresh(); } };
        _workspace.LayoutChanged += l => { if (_workspace is DockWorkspace) _settings.Set("workspace.layout", l); };
        _workspace.FileDropped += b => Dispatcher.BeginInvoke(() => HandleWording(b));
        _workspaceHost.Child = _workspace.View;
    }

    private void SwitchToPlain()
    {
        var open = _workspace.OpenIds.ToList();
        var active = _workspace.ActiveId;
        _workspace = new PlainWorkspace();
        WireWorkspace();
        foreach (var id in open) if (_instances.TryGetValue(id, out var x)) _workspace.Open(id, TitleOf(id), x.Holder);
        if (active is not null) _workspace.Activate(active);
    }

    private string TitleOf(string id) => Loc.T(_pages.First(p => p.Meta.Id == id).Meta.TitleKey);

    private void OpenInitialTabs()
    {
        var offered = _settings.GetList("workspace.offered").ToHashSet();
        var closed = _settings.GetList("workspace.closed").ToHashSet();
        var layout = _settings.GetString("workspace.layout", "");
        if (_workspace is DockWorkspace d && layout.Length > 0)
        {
            d.RestoreLayout(layout, id => _pages.Any(p => p.Meta.Id == id) ? EnsureInstance(id).Holder : null);
        }
        // Every page opens by default the first time. After that only pages never offered before open, and a closed tab stays closed.
        foreach (var info in _pages)
        {
            var id = info.Meta.Id;
            if (offered.Contains(id)) { if (!closed.Contains(id) && layout.Length == 0) OpenTab(id, activate: false); continue; }
            if (info.Meta.OpenByDefault) OpenTab(id, activate: false);
            offered.Add(id);
        }
        _settings.Set("workspace.offered", offered);
        var first = _settings.IsFirstRun && _pages.Any(p => p.Meta.Id == "onboarding") ? "onboarding" : _pages.FirstOrDefault()?.Meta.Id;
        if (first is not null && _workspace.OpenIds.Contains(first)) _workspace.Activate(first);
        BuildRail();
    }

    private (PageBase Page, Border Holder) EnsureInstance(string id)
    {
        if (_instances.TryGetValue(id, out var existing)) return existing;
        var info = _pages.First(p => p.Meta.Id == id);
        var page = PageRegistry.Create(info, _context);
        var holder = new Border { Child = SafeBuild(page) };
        Ui.Paint(holder, Border.BackgroundProperty, "Bg");
        _instances[id] = (page, holder);
        return _instances[id];
    }

    private static FrameworkElement SafeBuild(PageBase page)
    {
        try { return page.Build(); }
        catch (Exception e)
        {
            return Ui.Card(Ui.Column(8, Ui.Heading(Loc.T("page.failed")), Ui.Text(e.Message, mono: true)), "BadC");
        }
    }

    private void OpenTab(string id, bool activate)
    {
        var (_, holder) = EnsureInstance(id);
        _workspace.Open(id, TitleOf(id), holder);
        if (activate) _workspace.Activate(id);
    }

    public void OpenPage(string id)
    {
        if (!_pages.Any(p => p.Meta.Id == id)) return;
        var closed = _settings.GetList("workspace.closed").ToList();
        if (closed.Remove(id)) _settings.Set("workspace.closed", closed);
        if (_workspace.OpenIds.Contains(id)) _workspace.Activate(id);
        else OpenTab(id, activate: true);
        BuildRail();
    }

    private void RequestClose(string id)
    {
        if (_instances.TryGetValue(id, out var x) && x.Page.HasUnsavedWork)
        {
            Confirm(Loc.T("confirm.title"), Loc.T("confirm.body", TitleOf(id)), Loc.T("confirm.keep"), Loc.T("confirm.discard"), () => { x.Page.Discard(); CloseTab(id); });
            return;
        }
        CloseTab(id);
    }

    private void CloseTab(string id)
    {
        _workspace.Close(id);
        _instances.Remove(id);
        var closed = _settings.GetList("workspace.closed").ToList();
        if (!closed.Contains(id)) closed.Add(id);
        _settings.Set("workspace.closed", closed);
        BuildRail();
    }

    public void OpenEveryTab()
    {
        _settings.Set("workspace.closed", Array.Empty<string>());
        foreach (var info in _pages) if (!_workspace.OpenIds.Contains(info.Meta.Id)) OpenTab(info.Meta.Id, activate: false);
        BuildRail();
    }

    public void ResetLayout()
    {
        _settings.Remove("workspace.layout");
        foreach (var id in _workspace.OpenIds.ToList()) _workspace.Close(id);
        _instances.Clear();
        _settings.Set("workspace.closed", Array.Empty<string>());
        OpenEveryTab();
    }

    // ---- rebuild --------------------------------------------------------------------------------------------

    public void RebuildAll()
    {
        if (!IsLoaded && !_ready) { BuildChrome(); return; }
        BuildChrome();
        foreach (var (id, x) in _instances)
        {
            x.Holder.Child = SafeBuild(x.Page);
            _workspace.SetTitle(id, TitleOf(id));
        }
        if (_inspected is null) BuildInspector();
        if (_overlay.Visibility == Visibility.Visible) { /* the open dialog was built in the previous language and closes on change */ HideOverlay(); }
    }

    private void BuildChrome() { BuildTitle(); BuildRail(); BuildStatus(); BuildInspector(); }

    private Grid BuildRoot()
    {
        var root = new Grid();
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        var middle = new Grid();
        middle.ColumnDefinitions.Add(_railColumn);
        middle.ColumnDefinitions.Add(new ColumnDefinition());
        middle.ColumnDefinitions.Add(_inspectorColumn);
        Grid.SetColumn(_workspaceHost, 1); Grid.SetColumn(_inspectorHost, 2);
        middle.Children.Add(_railHost); middle.Children.Add(_workspaceHost); middle.Children.Add(_inspectorHost);
        Ui.Paint(_railHost, Border.BackgroundProperty, "S0");
        Ui.Paint(_inspectorHost, Border.BackgroundProperty, "S1");
        Grid.SetRow(middle, 1); Grid.SetRow(_statusHost, 2);
        Ui.Paint(_titleHost, Border.BackgroundProperty, "S0");
        Ui.Paint(_statusHost, Border.BackgroundProperty, "S0");
        body.Children.Add(_titleHost); body.Children.Add(middle); body.Children.Add(_statusHost);
        root.Children.Add(body);
        _overlay.Children.Add(new Border());
        System.Windows.Controls.Panel.SetZIndex(_overlay, 50);
        System.Windows.Controls.Panel.SetZIndex(_toasts, 60);
        _toasts.IsHitTestVisible = true;
        root.Children.Add(_overlay);
        root.Children.Add(_toasts);
        BuildChrome();
        return root;
    }

    // ---- title bar ------------------------------------------------------------------------------------------

    private void BuildTitle()
    {
        var grid = new Grid { Margin = new Thickness(12, 0, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 140 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var mark = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(8), VerticalAlignment = VerticalAlignment.Center, Child = Ui.Icon(0xf15c, 18, "OnAccent") };
        Ui.Paint(mark, Border.BackgroundProperty, "Accent");
        var name = Ui.Text(Loc.T("app.name"), 14, "Tx", FontWeights.SemiBold, wrap: false);
        var sub = Ui.Text($"{_version} · {Loc.T("app.updated", _built)}", Tokens.Type.Caption, "Mut", wrap: false);
        var brand = Ui.Row(mark, new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Children = { name, sub } });
        grid.Children.Add(brand);
        WindowChrome.SetIsHitTestVisibleInChrome(brand, false);

        var search = new Button { Style = (Style)FindResource("Quiet"), Margin = new Thickness(24, 0, 24, 0), MaxWidth = 460, HorizontalAlignment = HorizontalAlignment.Stretch, Height = 36, Padding = new Thickness(14, 0, 14, 0) };
        var inner = new Grid();
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.ColumnDefinitions.Add(new ColumnDefinition());
        inner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inner.Children.Add(Ui.Icon(0xef7a, 18));
        var hint = Ui.Text(Loc.T("shell.search"), Tokens.Type.Body, "Mut", wrap: false); hint.Margin = new Thickness(10, 0, 12, 0); Grid.SetColumn(hint, 1); inner.Children.Add(hint);
        var key = Ui.Text("Ctrl K", Tokens.Type.Caption, "Mut", mono: true, wrap: false); Grid.SetColumn(key, 2); Literal(key); inner.Children.Add(key);
        search.Content = inner; AutomationProperties.SetName(search, Loc.T("shell.search"));
        Ui.Paint(search, BackgroundProperty, "S2");
        search.Click += (_, _) => ShowPalette();
        Grid.SetColumn(search, 1); grid.Children.Add(search);
        WindowChrome.SetIsHitTestVisibleInChrome(search, true);

        var engine = BuildEngineStrip();
        Grid.SetColumn(engine, 2); grid.Children.Add(engine);
        WindowChrome.SetIsHitTestVisibleInChrome(engine, true);

        var caption = Ui.Row(CaptionButton(0xe931, Loc.T("win.min"), () => WindowState = WindowState.Minimized), CaptionButton(0xe3c6, Loc.T("win.max"), () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized), CaptionButton(0xe5cd, Loc.T("win.close"), Close));
        Grid.SetColumn(caption, 3); grid.Children.Add(caption);
        _titleHost.Child = grid;
    }

    private static void Literal(FrameworkElement e) => e.Tag = "literal";

    private Button CaptionButton(int glyph, string name, Action click)
    {
        var b = Ui.IconButton(glyph, name, click);
        b.Width = 46; b.Height = 48; b.MinHeight = 48;
        WindowChrome.SetIsHitTestVisibleInChrome(b, true);
        return b;
    }

    private FrameworkElement BuildEngineStrip()
    {
        var s = _engine.State;
        var (text, fill, fore) = s switch
        {
            EngineState.Running => (Loc.T("engine.running"), "GoodC", "Good"),
            EngineState.Starting => (Loc.T("engine.starting"), "InfoC", "Info"),
            EngineState.Stopping => (Loc.T("engine.stopping"), "WarnC", "Warn"),
            EngineState.Failed => (Loc.T("engine.failed"), "BadC", "Bad"),
            _ => (Loc.T("engine.stopped"), "S3", "Dim"),
        };
        var pill = Ui.Pill(text, fill, fore); pill.Margin = new Thickness(0, 0, 6, 0); pill.VerticalAlignment = VerticalAlignment.Center;
        if (_engine.Error is { } err) pill.ToolTip = err;
        AutomationProperties.SetName(pill, text);
        var running = s == EngineState.Running;
        var busy = s is EngineState.Starting or EngineState.Stopping;
        var start = Ui.IconButton(0xe037, Loc.T("engine.start"), () => _ = _engine.StartAsync()); start.IsEnabled = !running && !busy;
        var stop = Ui.IconButton(0xe047, Loc.T("engine.stop"), () => _ = _engine.StopAsync()); stop.IsEnabled = running;
        var restart = Ui.IconButton(0xf053, Loc.T("engine.restart"), () => _ = _engine.RestartAsync()); restart.IsEnabled = running;
        return Ui.Row(pill, start, stop, restart);
    }

    // ---- rail -----------------------------------------------------------------------------------------------

    private void BuildRail()
    {
        _railColumn.Width = new GridLength(_compactRail ? 64 : 220);
        var panel = new StackPanel { Margin = new Thickness(8, 12, 8, 8) };
        foreach (var group in _pages.GroupBy(p => p.Meta.Group))
        {
            if (!_compactRail) { var h = Ui.Text(Loc.T("group." + group.Key), Tokens.Type.Caption, "Mut", FontWeights.Medium, wrap: false); h.Margin = new Thickness(12, 10, 0, 4); panel.Children.Add(h); }
            else panel.Children.Add(new Border { Height = 12 });
            foreach (var info in group)
            {
                var title = Loc.T(info.Meta.TitleKey);
                var open = _workspace.OpenIds.Contains(info.Meta.Id);
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                var icon = Ui.Icon(info.Meta.Icon, 20, open ? "Dim" : "Mut");
                content.Children.Add(icon);
                if (!_compactRail) { var l = new TextBlock { Text = title, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 140 }; content.Children.Add(l); }
                var b = new ToggleButton { Content = content, IsChecked = _workspace.ActiveId == info.Meta.Id, Style = (Style)FindResource("Choice"), Margin = new Thickness(0, 1, 0, 1), ToolTip = title, HorizontalContentAlignment = HorizontalAlignment.Left };
                if (_compactRail) b.Padding = new Thickness(0); if (_compactRail) b.Width = 48;
                AutomationProperties.SetName(b, title);
                var id = info.Meta.Id;
                b.Click += (_, _) => OpenPage(id);
                panel.Children.Add(b);
            }
        }
        var more = new ToggleButton { Style = (Style)FindResource("Choice"), Margin = new Thickness(0, 12, 0, 0), Padding = _compactRail ? new Thickness(0) : new Thickness(12, 0, 12, 0), ToolTip = Loc.T("tabs.new") };
        more.Content = Ui.Row(Ui.Icon(0xe145, 20, "Accent"), _compactRail ? new TextBlock { Width = 0 } : new TextBlock { Text = Loc.T("tabs.new"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (_compactRail) more.Width = 48;
        AutomationProperties.SetName(more, Loc.T("tabs.new"));
        more.Click += (_, _) => { more.IsChecked = false; ShowCatalog(); };
        panel.Children.Add(more);
        _railHost.Child = Ui.Scroll(panel);
    }

    // ---- status bar and inspector ---------------------------------------------------------------------------

    private void BuildStatus()
    {
        var c = _engine.Connection;
        var left = Ui.Row();
        void Add(string text, bool mono = false, bool literal = false) { var t = Ui.Text(text, Tokens.Type.Caption, "Mut", mono: mono, wrap: false); t.Margin = new Thickness(0, 0, 18, 0); if (literal) Literal(t); left.Children.Add(t); }
        Add(Loc.T("status.offline"));
        Add(Loc.T("status.account", c?.Account ?? "000000000000"));
        Add(Loc.T("status.region", c?.Region ?? "us-east-1"));
        Add(Loc.T("status.iam", _engine.Health?["iam"]?.ToString() ?? _engine.IamMode));
        var grid = new Grid { Margin = new Thickness(16, 0, 8, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        var bell = Ui.IconButton(0xe7f5, Loc.T("notif.title") + (_notifications.Count > 0 ? $" ({_notifications.Count})" : ""), ShowNotifications); bell.Height = 30; bell.MinHeight = 30;
        var insp = Ui.IconButton(0xe88e, Loc.T("inspector.toggle"), ToggleInspector); insp.Height = 30; insp.MinHeight = 30;
        var tail = Ui.Row(bell, insp); Grid.SetColumn(tail, 1); grid.Children.Add(tail);
        _statusHost.Child = grid;
    }

    private void BuildInspector()
    {
        var stack = new StackPanel { Margin = new Thickness(16) };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition()); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Ui.Heading(Loc.T("inspector.title")));
        var close = Ui.IconButton(0xe5cd, Loc.T("confirm.keep") == "" ? "Close" : Loc.T("tabs.close", Loc.T("inspector.title")), ToggleInspector); Grid.SetColumn(close, 1); head.Children.Add(close);
        stack.Children.Add(head);
        var body = _inspected ?? Ui.Muted(Loc.T("inspector.empty"));
        if (body.Parent is Panel p) p.Children.Remove(body); else if (body.Parent is Decorator dec) dec.Child = null;
        body.Margin = new Thickness(0, 12, 0, 0);
        stack.Children.Add(body);
        _inspectorHost.Child = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = Ui.Scroll(stack) };
        Ui.Paint((Border)_inspectorHost.Child, Border.BorderBrushProperty, "Ln");
    }

    private void ToggleInspector()
    {
        _inspectorOpen = !_inspectorOpen;
        _inspectorColumn.Width = new GridLength(_inspectorOpen ? 320 : 0);
    }

    public void Inspect(FrameworkElement? content)
    {
        _inspected = content;
        BuildInspector();
        if (content is not null && !_inspectorOpen) ToggleInspector();
    }

    // ---- keyboard -------------------------------------------------------------------------------------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (ctrl && (e.Key == Key.K || shift && e.Key == Key.F)) { ShowPalette(); e.Handled = true; }
        else if (ctrl && e.Key == Key.T) { ShowCatalog(); e.Handled = true; }
        else if (ctrl && e.Key == Key.W && _workspace.ActiveId is { } id) { RequestClose(id); e.Handled = true; }
        else if (e.Key == Key.Escape && _overlay.Visibility == Visibility.Visible) { HideOverlay(); e.Handled = true; }
    }

    // ---- notifications --------------------------------------------------------------------------------------

    public void Notify(string message, string kind = "info")
    {
        _notifications.Add((DateTime.Now, kind, message));
        if (_notifications.Count > 50) _notifications.RemoveAt(0);
        BuildStatus();
        var (fill, fore) = kind switch { "good" => ("GoodC", "Good"), "warn" => ("WarnC", "Warn"), "bad" => ("BadC", "Bad"), _ => ("S3", "Tx") };
        var text = Ui.Text(message, Tokens.Type.Body, fore); text.MaxWidth = 340;
        var toast = Ui.Card(text, fill, 14); toast.Margin = new Thickness(0, 8, 0, 0); toast.CornerRadius = Tokens.Sm;
        AutomationProperties.SetLiveSetting(toast, AutomationLiveSetting.Polite);
        _toasts.Children.Add(toast);
        Motion.Enter(toast, "toast");
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(_probe ? 60 : 5) };
        timer.Tick += (_, _) => { timer.Stop(); _toasts.Children.Remove(toast); };
        timer.Start();
    }

    // ---- overlays -------------------------------------------------------------------------------------------

    private void ShowOverlay(FrameworkElement card, Action? closed = null)
    {
        _overlay.Children.Clear();
        var scrim = new Border { Child = new Grid { Children = { card } } };
        Ui.Paint(scrim, Border.BackgroundProperty, "Scrim");
        scrim.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == scrim || e.OriginalSource is Grid) HideOverlay(); };
        card.HorizontalAlignment = HorizontalAlignment.Center; card.VerticalAlignment = VerticalAlignment.Top; card.Margin = new Thickness(16, 80, 16, 16);
        _overlay.Children.Add(scrim);
        _overlay.Visibility = Visibility.Visible;
        _overlayClosed = closed;
        Motion.Enter(card, "dialog");
    }

    public void HideOverlay()
    {
        if (_overlay.Visibility != Visibility.Visible) return;
        _overlay.Visibility = Visibility.Collapsed; _overlay.Children.Clear();
        var c = _overlayClosed; _overlayClosed = null; c?.Invoke();
    }

    private void Confirm(string title, string body, string keep, string discard, Action onDiscard)
    {
        var card = Ui.Card(Ui.Column(12, Ui.Heading(title), Ui.Text(body), Ui.Row(Ui.Action(keep, HideOverlay, "Tonal"), new Border { Width = 8 }, Ui.Action(discard, () => { HideOverlay(); onDiscard(); }))), "S2", 24);
        card.Width = 420; card.CornerRadius = Tokens.Lg;
        ShowOverlay(card);
    }

    // ---- palette and catalogue ------------------------------------------------------------------------------

    public IReadOnlyList<Command> Commands()
    {
        var list = new List<Command>();
        foreach (var info in _pages) { var id = info.Meta.Id; var t = Loc.T(info.Meta.TitleKey); list.Add(new(id, Loc.T("palette.go", t), null, info.Meta.Icon, () => OpenPage(id))); }
        list.Add(new("engine.start", Loc.T("engine.start"), null, 0xe037, () => _ = _engine.StartAsync()));
        list.Add(new("engine.stop", Loc.T("engine.stop"), null, 0xe047, () => _ = _engine.StopAsync()));
        list.Add(new("engine.restart", Loc.T("engine.restart"), null, 0xf053, () => _ = _engine.RestartAsync()));
        list.Add(new("theme", Loc.T("palette.theme"), null, 0xe51c, () => { _settings.Set("theme", Tokens.IsDark ? "light" : "dark"); ApplySettings(); }));
        list.Add(new("language", Loc.T("palette.language"), null, 0xe8e2, () => { _settings.Set("lang", Loc.Language switch { AppLanguage.English => "yue", AppLanguage.Cantonese => "both", _ => "en" }); ApplySettings(); }));
        list.Add(new("motion", Loc.T("palette.motion"), null, 0xea0b, () => { _settings.Set("motion.reduced", !Motion.UserReduced); ApplySettings(); }));
        list.Add(new("inspector", Loc.T("palette.inspector"), null, 0xe88e, ToggleInspector));
        list.Add(new("catalog", Loc.T("palette.catalog"), null, 0xe145, ShowCatalog));
        list.Add(new("openall", Loc.T("tabs.openAll"), null, 0xe145, OpenEveryTab));
        list.Add(new("layout", Loc.T("palette.layout"), null, 0xe9b0, ResetLayout));
        return list;
    }

    public void ShowPalette() => ShowList(Loc.T("palette.title"), Loc.T("shell.search"), Commands(), Loc.T("palette.empty"));

    public void ShowCatalog()
    {
        var items = _pages.Select(info =>
        {
            var id = info.Meta.Id; var open = _workspace.OpenIds.Contains(id);
            return new Command(id, Loc.T(info.Meta.TitleKey), open ? Loc.T("catalog.focus") : Loc.T("catalog.open"), info.Meta.Icon, () => OpenPage(id));
        }).ToList();
        ShowList(Loc.T("catalog.title"), Loc.T("catalog.search"), items, Loc.T("catalog.empty"));
    }

    private void ShowList(string title, string placeholder, IReadOnlyList<Command> all, string empty)
    {
        var search = new SearchBox(title, placeholder);
        var results = new StackPanel();
        var selected = 0;
        var shown = new List<Command>();
        void Render()
        {
            results.Children.Clear(); shown.Clear();
            foreach (var cmd in all.Where(c => search.Matches(c.Title + " " + c.Detail)).Take(12)) shown.Add(cmd);
            selected = Math.Clamp(selected, 0, Math.Max(0, shown.Count - 1));
            if (shown.Count == 0) results.Children.Add(new Border { Padding = new Thickness(12), Child = Ui.Muted(empty) });
            for (var i = 0; i < shown.Count; i++)
            {
                var cmd = shown[i]; var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(Ui.Icon(cmd.Icon, 20));
                var t = Ui.Text(cmd.Title, Tokens.Type.Body, "Tx", wrap: false); t.Margin = new Thickness(12, 0, 0, 0); Grid.SetColumn(t, 1); row.Children.Add(t);
                if (cmd.Detail is not null) { var d = Ui.Muted(cmd.Detail); Grid.SetColumn(d, 2); row.Children.Add(d); }
                var b = new ToggleButton { Content = row, Style = (Style)FindResource("Choice"), IsChecked = i == selected, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 1, 0, 1) };
                AutomationProperties.SetName(b, cmd.Title);
                b.Click += (_, _) => { HideOverlay(); cmd.Run(); };
                results.Children.Add(b);
            }
        }
        search.Changed += () => { selected = 0; Render(); };
        search.Box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down) { selected++; Render(); e.Handled = true; }
            else if (e.Key == Key.Up) { selected--; Render(); e.Handled = true; }
            else if (e.Key == Key.Enter && shown.Count > 0) { var c = shown[selected]; HideOverlay(); c.Run(); e.Handled = true; }
        };
        Render();
        var head = Ui.Heading(title); head.Margin = new Thickness(4, 0, 0, 10);
        var card = Ui.Card(new StackPanel { Children = { head, search, new Border { Height = 8 }, Ui.Scroll(results) } }, "S2", 20);
        card.Width = 560; card.MaxHeight = 560; card.CornerRadius = Tokens.Lg;
        ShowOverlay(card);
        search.Box.Focus();
    }

    private void ShowNotifications()
    {
        var list = new StackPanel();
        if (_notifications.Count == 0) list.Children.Add(Ui.Muted(Loc.T("notif.empty")));
        foreach (var (at, kind, text) in Enumerable.Reverse(_notifications))
        {
            var t = Ui.Text(text); var time = Ui.Muted(at.ToString("HH:mm:ss", CultureInfo.InvariantCulture)); Literal(time);
            list.Children.Add(new Border { Margin = new Thickness(0, 0, 0, 10), Child = new StackPanel { Children = { time, t } } });
        }
        var clear = Ui.Action(Loc.T("notif.clear"), () => { _notifications.Clear(); BuildStatus(); HideOverlay(); }, "Tonal");
        var card = Ui.Card(Ui.Column(12, Ui.Heading(Loc.T("notif.title")), Ui.Scroll(list), clear), "S2", 20);
        card.Width = 460; card.MaxHeight = 520; card.CornerRadius = Tokens.Lg;
        ShowOverlay(card);
    }

    // ---- personal wording -----------------------------------------------------------------------------------

    private void HandleWording(byte[]? bytes)
    {
        var result = bytes is null ? new WordingResult(false, 0, "too-large") : Wording.Load(bytes, _settings.Folder);
        if (!result.Ok)
        {
            Sounds.Play(_settings, "invalid", _probe);
            Notify(Loc.T("wording.refused", result.Error ?? "invalid"), "bad");
            return;
        }
        _settings.Set("wording.loaded", true);
        RebuildAll();
        Sounds.Play(_settings, "success", _probe);
        if (_settings.GetBool("school", false)) { Notify(Loc.T("wording.suspended"), "warn"); return; }
        Notify(Loc.T("wording.applied", result.Count), "good");
        Celebrate();
    }

    private void ClearWording()
    {
        Wording.Clear(_settings.Folder);
        _settings.Remove("wording.loaded");
        RebuildAll();
        Notify(Loc.T("wording.cleared"), "info");
    }

    public void Celebrate()
    {
        if (Motion.Reduced || _probe) return;
        var canvas = new Canvas { IsHitTestVisible = false };
        System.Windows.Controls.Panel.SetZIndex(canvas, 70);
        ((Grid)Content).Children.Add(canvas);
        var rng = new Random();
        Color[] colors = [Tokens.Parse(Tokens.Accent), Tokens.Parse("#6675E8"), Tokens.Parse("#1FA88A"), Tokens.Parse("#FFCE5C"), Tokens.Parse("#B8478E")];
        for (var i = 0; i < 36; i++)
        {
            var dot = new Ellipse { Width = 8 + rng.Next(6), Height = 8 + rng.Next(6), Fill = new SolidColorBrush(colors[i % colors.Length]) };
            var x = ActualWidth / 2 + rng.Next(-60, 60); var y = ActualHeight - 80;
            Canvas.SetLeft(dot, x); Canvas.SetTop(dot, y);
            canvas.Children.Add(dot);
            var d = TimeSpan.FromMilliseconds(900 + rng.Next(500));
            dot.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(x, x + rng.Next(-360, 360), d) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            dot.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(y, y - 260 - rng.Next(260), d) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, d));
        }
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.6) };
        timer.Tick += (_, _) => { timer.Stop(); ((Grid)Content).Children.Remove(canvas); };
        timer.Start();
    }
}
