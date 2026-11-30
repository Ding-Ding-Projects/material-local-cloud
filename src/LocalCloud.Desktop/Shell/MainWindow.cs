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
using LocalCloud.Desktop.Features;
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
    private readonly FeatureHost _features = new();
    private readonly List<(DateTime At, string Kind, string Text)> _notifications = new();
    private readonly Grid _overlay = new() { Visibility = Visibility.Collapsed };
    private readonly StackPanel _toasts = new() { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 20, 44) };
    private readonly Border _railHost = new(), _titleHost = new(), _favHost = new(), _statusHost = new(), _inspectorHost = new(), _workspaceHost = new();
    private readonly ColumnDefinition _railColumn = new(), _inspectorColumn = new() { Width = new GridLength(0) };
    private IWorkspace _workspace;
    private FrameworkElement? _inspected;
    private bool _compactRail, _railCollapsed, _inspectorOpen, _ready;
    private Action? _overlayClosed;
    private readonly string _version;
    private readonly string _built;

    /// <summary>Probe seam: opens the two-key dialog on a slow action so each state can be captured.</summary>
    internal Task<bool> ShowSuperForProbe() => SuperConfirmation.ShowAsync(_context, new SuperRequest("Delete bucket invoice-archive", "This cannot be undone. Every object and every version is erased.", [("Bucket", "invoice-archive"), ("Objects", "128, 412 versions"), ("Size", "48,444,211 bytes")], async () => await Task.Delay(1800)));

    public IWorkspace Workspace => _workspace;
    public IReadOnlyList<PageInfo> Pages => _pages;
    public FeatureHost Features => _features;
    public EngineHost Engine => _engine;
    public string ActivePageId => _workspace.ActiveId ?? "";

    public MainWindow(Settings settings, bool probe, bool dock = false)
    {
        _settings = settings; _probe = probe;
        Loc.Register(ShellStrings.All);
        Loc.Register(Theme.Controls.ControlStrings.All);
        _engine = new EngineHost(settings);
        _pages = PageRegistry.Discover();
        Ui.Navigate = OpenPage;
        _context = new PageContext(settings, _engine, OpenPage, Notify, Inspect)
        {
            ApplyWording = HandleWording,
            ClearWording = ClearWording,
            Rebuild = () => RebuildAll(),
            ShowDialogAction = (card, closed, canClose) => ShowOverlay(card, closed, canClose),
            HideDialogAction = () => HideOverlay(true),
        };
        ShellHooks.Context = _context;
        foreach (var info in _pages) Loc.Register(PageRegistry.Create(info, _context).Strings);
        _features.ShellChanged = () => Dispatcher.BeginInvoke(() => { BuildTitle(); BuildStatus(); });
        _features.Start(_context, Notify, OpenPage, Inspect);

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
        WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 44, ResizeBorderThickness = new Thickness(6), GlassFrameThickness = new Thickness(0, 0, 0, 1), UseAeroCaptionButtons = false, CornerRadius = new CornerRadius(0) });
        Ui.Paint(this, BackgroundProperty, "Bg");

        _workspace = _probe && !dock ? new PlainWorkspace() : CreateDock();
        WireWorkspace();
        Content = BuildRoot();
        ApplySettings(first: true);
        PreviewKeyDown += OnKey;
        PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) OnDropFile(files[0]); };
        SizeChanged += (_, _) => { var compact = LogicalWidth < 1100; if (compact != _compactRail) { _compactRail = compact; BuildTitle(); BuildRail(); } };
        settings.Changed += key => { if (_ready && !key.StartsWith("workspace") && !key.StartsWith("onboarding") && !key.StartsWith("engine") && key != "onboarded" && key != "wording.loaded") Dispatcher.BeginInvoke(() => ApplySettings()); };
        Loc.Changed += () => Dispatcher.BeginInvoke(() => { RebuildAll(); PushDockTheme(); });
        settings.Changed += key => { if (key == "acc.button") Dispatcher.BeginInvoke(BuildStatus); };
        _engine.Changed += () => Dispatcher.BeginInvoke(() => { NoteEngine(); BuildTitle(); BuildFavourites(); BuildStatus(); foreach (var (p, _) in _instances.Values) p.Refresh(); });
        Loaded += (_, _) => { LocalCloud.Desktop.Features.FeatureRuntime.Attach(_context); _compactRail = LogicalWidth < 1100; BuildTitle(); BuildRail(); if (!_probe) _engine.Begin(); OpenInitialTabs(); _ready = true; };
        Closed += (_, _) => _engine.Dispose();
    }

    /// <summary>The width layout decisions use: the content's own width, which a display scale or a probe transform does not change.</summary>
    private double LogicalWidth => (Content as FrameworkElement)?.ActualWidth is > 0 and var w ? w : ActualWidth;

    /// <summary>The route a file dropped on the window takes: size check, validation, application, sound and celebration.</summary>
    private void OnDropFile(string path) => HandleWording(ReadSmall(path));

    internal void ProbeDropFile(string path) => OnDropFile(path);
    internal void ProbeClearWording() => ClearWording();
    /// <summary>Celebrations started, counted even when a probe skips the drawing.</summary>
    internal static int Celebrations { get; private set; }

    private EngineState _previousState = EngineState.Stopped;
    private DateTime _startedAt = DateTime.Now;

    /// <summary>
    /// The engine starting is an install of sorts: a success celebrates and a failure stays until dismissed, with the exact
    /// command and the engine's own message. With the takeover switched off, or in a probe, a notification says the same.
    /// </summary>
    private void NoteEngine()
    {
        var state = _engine.State;
        if (state == _previousState) return;
        var was = _previousState; _previousState = state;
        if (state == EngineState.Starting) _startedAt = DateTime.Now;
        var ok = was == EngineState.Starting && state == EngineState.Running;
        var failed = was == EngineState.Starting && state == EngineState.Failed;
        if (!(ok || failed)) return;
        if (_probe || !Motion.Get("takeover").On || Motion.Reduced)
        {
            Notify(ok ? Loc.T("engine.started") : Loc.T("engine.startFailed", _engine.Error ?? ""), ok ? "good" : "bad");
            return;
        }
        var command = $"{LocalCloud.Client.EngineProcess.FindExecutable() ?? "mlc-engine.exe"} --data \"{_engine.DataFolder}\" --port {_engine.Port} --iam {_engine.IamMode}";
        UpdateTakeover.Show(_context, new InstallOutcome(ok, Loc.T("home.w.engine"), _engine.DataFolder, ok ? 0 : 1, DateTime.Now - _startedAt, command, _engine.Error ?? (ok ? "" : "no output")));
        Sounds.Play(_settings, ok ? "success" : "invalid", _probe);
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
        MotionStore.Load(_settings);
        Motion.Speed = _settings.GetDouble("motion.speed", 1);
        Wording.Suspended = _settings.GetBool("school", false);
        Tokens.Apply(Application.Current.Resources, _settings.GetString("theme", "light"), _settings.GetString("accent", Tokens.DefaultAccent), _settings.GetBool("contrast", false));
        // Appearance settings sit over the theme: colour overrides, the two typefaces and the density.
        var look = LocalCloud.Desktop.Features.AppearanceModel.FromSettings(_settings);
        LocalCloud.Desktop.Pages.Appearance.AppearancePage.ApplyOverrides(look);
        Tokens.SetLook(look.SansFont, look.MonoFont, look.Density);
        FontFamily = Tokens.Sans;
        PushDockTheme();
        Loc.Configure(lang, _settings.GetInt("funny", 0), _settings.GetBool("emoji", true));
        if (first) return;
    }

    private void PushDockTheme()
    {
        if (_workspace is not DockWorkspace d) return;
        // The close button of every tab is drawn by the web layer, so its words are sent from here in the current language and wording.
        d.Dock.SetLabels(new Dictionary<string, string> { ["close"] = Loc.T("tabs.close", "{0}") });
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
        _workspace.ActiveChanged += _ => { if (_ready) { if (_overlay.Visibility == Visibility.Visible && _overlayCloseOnTab) HideOverlay(true); NoteRecent(_workspace.ActiveId); BuildRail(); BuildStatus(); if (_workspace.ActiveId is { } id && _instances.TryGetValue(id, out var x)) x.Page.Refresh(); } };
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
        page.NavChanged = BuildRail;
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

    private void BuildChrome() { BuildTitle(); BuildFavourites(); BuildRail(); BuildStatus(); BuildInspector(); }

    private Grid BuildRoot()
    {
        var root = new Grid();
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 34 });
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 28 });
        var middle = new Grid();
        middle.ColumnDefinitions.Add(_railColumn);
        middle.ColumnDefinitions.Add(new ColumnDefinition());
        middle.ColumnDefinitions.Add(_inspectorColumn);
        Grid.SetColumn(_workspaceHost, 1); Grid.SetColumn(_inspectorHost, 2);
        middle.Children.Add(_railHost); middle.Children.Add(_workspaceHost); middle.Children.Add(_inspectorHost);
        AutomationProperties.SetAutomationId(_railHost, "chrome.rail"); AutomationProperties.SetAutomationId(_titleHost, "chrome.title"); AutomationProperties.SetAutomationId(_favHost, "chrome.favourites"); AutomationProperties.SetAutomationId(_statusHost, "chrome.status");
        Ui.Paint(_railHost, Border.BackgroundProperty, "S1");
        Ui.Paint(_favHost, Border.BackgroundProperty, "S1");
        Ui.Paint(_railHost, Border.BorderBrushProperty, "Ln"); _railHost.BorderThickness = new Thickness(0, 0, 1, 0);
        Ui.Paint(_favHost, Border.BorderBrushProperty, "Ln"); _favHost.BorderThickness = new Thickness(0, 0, 0, 1);
        Ui.Paint(_inspectorHost, Border.BackgroundProperty, "S1");
        _inspectorHost.ClipToBounds = true; _inspectorHost.Visibility = Visibility.Collapsed;
        Grid.SetRow(_favHost, 1); Grid.SetRow(middle, 2); Grid.SetRow(_statusHost, 3);
        Ui.Paint(_titleHost, Border.BackgroundProperty, "Gb");
        Ui.Paint(_statusHost, Border.BackgroundProperty, "S0");
        body.Children.Add(_titleHost); body.Children.Add(_favHost); body.Children.Add(middle); body.Children.Add(_statusHost);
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

    private static void Literal(FrameworkElement e) => e.Tag = "literal";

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
        _inspectorHost.Visibility = _inspectorOpen ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Inspect(FrameworkElement? content)
    {
        _inspected = content;
        BuildInspector();
        if (content is not null && !_inspectorOpen) { ToggleInspector(); if (_inspectorHost.Child is FrameworkElement inner) Motion.Enter(inner, "sheet", 0, horizontal: true); }
    }

    // ---- keyboard -------------------------------------------------------------------------------------------

    private void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (_features.TryRunShortcut(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
        if (ctrl && (e.Key == Key.K || shift && e.Key == Key.F)) { ShowPalette(); e.Handled = true; }
        else if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 && e.SystemKey == Key.S) { ShowPalette(); e.Handled = true; }
        else if (ctrl && e.Key == Key.T) { ShowCatalog(); e.Handled = true; }
        else if (ctrl && e.Key == Key.W && _workspace.ActiveId is { } id) { RequestClose(id); e.Handled = true; }
        else if (e.Key == Key.Escape && _overlay.Visibility == Visibility.Visible) { HideOverlay(); e.Handled = true; }
    }

    // ---- notifications --------------------------------------------------------------------------------------

    public void Notify(string message, string kind = "info")
    {
        // Every shell notice goes into the notification history; the notification feature draws the toast and honours quiet hours.
        LocalCloud.Desktop.Features.NotificationHub.Post(message, kind, "shell");
        _notifications.Add((DateTime.Now, kind, message));
        if (_notifications.Count > 50) _notifications.RemoveAt(0);
        BuildStatus();
        if (LocalCloud.Desktop.Features.FeatureRuntime.Layer is not null) return;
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

    private void ShowOverlay(FrameworkElement card, Action? closed = null, Func<bool>? canClose = null)
    {
        _overlayCanClose = canClose;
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

    private Func<bool>? _overlayCanClose;
    private bool _overlayCloseOnTab = true;

    public void HideOverlay(bool force = false)
    {
        if (_overlay.Visibility != Visibility.Visible) return;
        if (!force && _overlayCanClose?.Invoke() == false) return;
        _overlayCanClose = null;
        _overlay.Visibility = Visibility.Collapsed; _overlay.Children.Clear();
        var c = _overlayClosed; _overlayClosed = null; c?.Invoke();
    }

    private void Confirm(string title, string body, string keep, string discard, Action onDiscard)
    {
        var card = Ui.Card(Ui.Column(12, Ui.Heading(title), Ui.Text(body), Ui.Row(Ui.Action(keep, () => HideOverlay(), "Tonal"), new Border { Width = 8 }, Ui.Action(discard, () => { HideOverlay(); onDiscard(); }))), "S2", 24);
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
        foreach (var f in _features.Commands()) list.Add(new(f.Id, f.Title, f.Shortcut ?? f.Detail, f.Icon, f.Run));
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
        var card = Ui.Card(new StackPanel { Children = { head, search.WithBuilder(title), new Border { Height = 8 }, Ui.Scroll(results) } }, "S2", 20);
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
        Celebrations++;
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
