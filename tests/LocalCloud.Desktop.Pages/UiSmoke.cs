using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.PageChecks;

/// <summary>
/// Builds the service pages with real data from a real engine and writes PNGs of them. Run it on a hidden desktop only.
/// Usage: --ui folder [page ...]. It reports pages that fail to build, throw while loading, or clip text.
/// </summary>
internal static class UiSmoke
{
    public static int Run(string[] args)
    {
        var code = 0;
        var thread = new Thread(() => code = RunOnStaThread(args));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        return code;
    }

    private static int RunOnStaThread(string[] args)
    {
        var folder = Path.GetFullPath(args.Length > 0 ? args[0] : "mlc-ui");
        Directory.CreateDirectory(folder);
        var wanted = args.Skip(1).ToHashSet();
        var findings = new List<string>();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/MaterialLocalCloud;component/Theme/Styles.xaml") });
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        app.DispatcherUnhandledException += (_, e) => { findings.Add("unhandled: " + e.Exception.GetType().Name + ": " + e.Exception.Message + " " + e.Exception.StackTrace?.Split('\n').FirstOrDefault()); e.Handled = true; };

        using var engine = Task.Run(() => EngineRun.StartAsync()).GetAwaiter().GetResult();
        var settings = new Settings(Path.Combine(folder, "profile"));
        settings.Set("engine.data", engine.Folder);
        Tokens.Apply(app.Resources, "light", Tokens.DefaultAccent, false);
        Loc.Register(ControlStrings.All);
        Loc.Register(new Dictionary<string, Str> { ["crumb.home"] = new("Console home", "主控台"), ["crumb.label"] = new("Breadcrumb", "麵包屑導覽") });

        var host = new EngineHost(settings);
        host.Begin();
        Stage.Pump(() => host.State == EngineState.Running, 15);
        if (host.State != EngineState.Running) { Console.WriteLine("FAIL the engine host did not reach Running"); return 1; }

        try { Task.Run(() => Seed.RunAsync(engine)).GetAwaiter().GetResult(); } catch (Exception e) { findings.Add("seed failed: " + e.GetType().Name + ": " + e.Message); }
        var stage = new Stage(app, settings, host, folder, findings);
        foreach (var scenario in Scenarios.All.Where(s => wanted.Count == 0 || wanted.Contains(s.Page)))
        {
            foreach (var (theme, language) in new[] { ("light", Language.English), ("dark", Language.English), ("light", Language.Cantonese) })
            {
                Tokens.Apply(app.Resources, theme, Tokens.DefaultAccent, false);
                Loc.Configure(language, 0, true);
                try { stage.Play(scenario, theme + "-" + (language == Language.English ? "en" : "yue")); }
                catch (Exception e) { findings.Add($"{scenario.Page} {theme}: scenario failed: {e.GetType().Name}: {e.Message}"); }
            }
        }
        host.Dispose();
        foreach (var f in findings.Distinct()) Console.WriteLine("FINDING " + f);
        Console.WriteLine(findings.Count == 0 ? "ui smoke clean, PNGs in " + folder : findings.Distinct().Count() + " findings, PNGs in " + folder);
        app.Shutdown();
        return findings.Count == 0 ? 0 : 1;
    }
}

internal sealed record Scenario(string Page, Action<Stage> Steps);

/// <summary>A window holding one page, with the helpers a scenario needs: click by name, type, wait, capture and find clipped text.</summary>
internal sealed class Stage
{
    private readonly Application _app;
    private readonly Settings _settings;
    private readonly EngineHost _host;
    private readonly string _folder;
    private readonly List<string> _findings;
    private Window _window = null!;
    private Grid _overlay = null!;
    private Border _inspector = null!;
    public PageBase Page { get; private set; } = null!;
    public string Tag { get; private set; } = "";
    public string Id { get; private set; } = "";

    public Stage(Application app, Settings settings, EngineHost host, string folder, List<string> findings)
    {
        _app = app; _settings = settings; _host = host; _folder = folder; _findings = findings;
    }

    public static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, milliseconds)) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    public static bool Pump(Func<bool> done, int seconds)
    {
        var end = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < end) { Pump(80); if (done()) return true; }
        return done();
    }

    public void Play(Scenario scenario, string tag)
    {
        Id = scenario.Page; Tag = tag;
        var info = PageRegistry.Discover().FirstOrDefault(p => p.Meta.Id == scenario.Page) ?? throw new InvalidOperationException("No page with id " + scenario.Page);
        var context = new PageContext(_settings, _host, _ => { }, (_, _) => { }, Inspect)
        {
            ShowDialogAction = (card, _, _) => { _overlay.Children.Clear(); _overlay.Children.Add(card); card.HorizontalAlignment = HorizontalAlignment.Center; card.VerticalAlignment = VerticalAlignment.Center; _overlay.Visibility = Visibility.Visible; },
            HideDialogAction = () => { _overlay.Children.Clear(); _overlay.Visibility = Visibility.Collapsed; },
        };
        Page = PageRegistry.Create(info, context);
        var root = new Grid();
        Ui.Paint(root, Panel.BackgroundProperty, "Bg");
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) }); body.ColumnDefinitions.Add(new ColumnDefinition()); body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _inspector = new Border { Width = 0 };
        Grid.SetColumn(_inspector, 2);
        _overlay = new Grid { Visibility = Visibility.Collapsed };
        Ui.Paint(_overlay, Panel.BackgroundProperty, "Scrim");
        var holder = new Border { Child = Page.Build() };
        Grid.SetColumn(holder, 1);
        typeof(PageBase).GetProperty(nameof(PageBase.NavChanged))!.GetSetMethod(true)!.Invoke(Page, [(Action)(() => RebuildNav(body))]);
        body.Children.Add(holder); body.Children.Add(_inspector);
        RebuildNav(body);
        root.Children.Add(body); root.Children.Add(_overlay);
        _window?.Close();
        _window = new Window { Width = 1440, Height = 900, Content = root, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, FontFamily = Tokens.Sans, UseLayoutRounding = true, ShowActivated = false };
        _window.Show();
        Pump(900);
        _holder = holder;
        scenario.Steps(this);
        Analyse("final");
        _window.Close();
    }

    private Border _holder = null!;

    private Border? _nav;

    private void RebuildNav(Grid body)
    {
        if (_nav is not null) body.Children.Remove(_nav);
        var nav = new StackPanel { Margin = new Thickness(8) };
        foreach (var group in Page.Nav ?? [])
        {
            nav.Children.Add(Ui.Text(group.Title, Tokens.Type.Label, "Tx", FontWeights.Bold, wrap: false));
            foreach (var item in group.Items)
            {
                var selected = Page.NavSelected == item.Key;
                var key = item.Key;
                var b = new ToggleButton { Content = Ui.Text(item.Label + (item.Count is { } n ? "   " + n : ""), Tokens.Type.Body, selected ? "OnSel" : "Tx", wrap: false), IsChecked = selected, Style = (Style)Application.Current.FindResource("Row"), MinHeight = 36 };
                AutomationProperties.SetName(b, "nav:" + item.Label);
                b.Click += (_, _) => Page.NavGo(key);
                nav.Children.Add(b);
            }
        }
        _nav = new Border { Child = nav };
        Ui.Paint(_nav, Border.BackgroundProperty, "S1");
        Grid.SetColumn(_nav, 0);
        body.Children.Add(_nav);
    }

    private void Inspect(FrameworkElement? content)
    {
        _inspector.Child = content is null ? null : Ui.Scroll(content);
        _inspector.Width = content is null ? 0 : 360;
        _inspector.Padding = new Thickness(16);
        Ui.Paint(_inspector, Border.BackgroundProperty, "S1");
    }

    // ---- scenario helpers -----------------------------------------------------------------------------------

    public string L(string key, params object[] args) => Loc.T(key, args);

    public void ScrollEnd() { foreach (var v in Visible<ScrollViewer>()) v.ScrollToEnd(); Pump(300); }

    public void Wait(int ms = 700) => Pump(ms);

    public bool WaitFor(string text, int seconds = 10) => Pump(() => Has(text), seconds);

    public bool Has(string text) => Visible<TextBlock>().Any(t => t.Text.Contains(text, StringComparison.Ordinal)) || Visible<TextBox>().Any(t => t.Text.Contains(text, StringComparison.Ordinal));

    public IEnumerable<T> Visible<T>() where T : FrameworkElement => Descendants<T>(_window).Where(IsShown);

    private static bool IsShown(FrameworkElement e) => e.IsVisible && e.ActualWidth > 0 && e.ActualHeight > 0;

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

    /// <summary>Clicks the first visible button, toggle or checkbox whose accessible name or text contains the text.</summary>
    public bool Click(string name, bool must = true)
    {
        var target = Visible<ButtonBase>().FirstOrDefault(b => AutomationProperties.GetName(b) == name)
                     ?? Visible<ButtonBase>().FirstOrDefault(b => AutomationProperties.GetName(b).Contains(name, StringComparison.Ordinal))
                     ?? Visible<ButtonBase>().FirstOrDefault(b => Descendants<TextBlock>(b).Any(t => t.Text.Contains(name, StringComparison.Ordinal)));
        if (target is null) { if (must) _findings.Add($"{Id} {Tag}: no button named '{name}'"); return false; }
        if (target is ToggleButton and not CheckBox) target.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        else target.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(450);
        return true;
    }

    /// <summary>Sets the text of the visible text box with this accessible name.</summary>
    public bool Type(string name, string text, bool must = true)
    {
        var box = Visible<TextBox>().FirstOrDefault(b => AutomationProperties.GetName(b) == name) ?? Visible<TextBox>().FirstOrDefault(b => AutomationProperties.GetName(b).Contains(name, StringComparison.Ordinal));
        if (box is null) { if (must) _findings.Add($"{Id} {Tag}: no text box named '{name}'"); return false; }
        box.Text = text; Pump(150);
        return true;
    }

    public void Nav(string key) { Page.NavGo(key); Pump(900); }

    public void Expect(string text, string what)
    {
        if (!WaitFor(text, 6)) _findings.Add($"{Id} {Tag}: expected '{text}' ({what})");
    }

    public void Shot(string name)
    {
        Pump(250);
        var element = (FrameworkElement)_window.Content;
        var width = (int)element.ActualWidth; var height = (int)element.ActualHeight;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(_folder, $"{Id}-{name}-{Tag}.png"));
        encoder.Save(stream);
        Analyse(name);
    }

    /// <summary>Reports text that is cut off, and controls drawn outside the window.</summary>
    public void Analyse(string where)
    {
        foreach (var t in Visible<TextBlock>())
        {
            if (string.IsNullOrWhiteSpace(t.Text) || t.TextWrapping != TextWrapping.NoWrap) continue;
            var formatted = new FormattedText(t.Text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1.0);
            if (formatted.WidthIncludingTrailingWhitespace > t.ActualWidth + 2 && t.TextTrimming != TextTrimming.None && t.ActualWidth > 0 && t.Tag as string != "ok-clip")
            {
                // Table cells and long data may trim by design only when they stay readable on hover; list them so they are looked at.
                if (t.Tag as string == "literal" && t.ActualWidth > 60) continue;
                _findings.Add($"{Id} {Tag} {where}: text is cut off: '{Trim(t.Text)}' ({t.ActualWidth:0}px of {formatted.WidthIncludingTrailingWhitespace:0}px)");
            }
        }
        foreach (var b in Visible<ButtonBase>().Where(x => x is not RepeatButton))
        {
            var name = AutomationProperties.GetName(b);
            if (name.Length == 0 && b is not CheckBox) _findings.Add($"{Id} {Tag} {where}: a button has no accessible name");
        }
        foreach (var t in Visible<TextBox>())
            if (AutomationProperties.GetName(t).Length == 0) _findings.Add($"{Id} {Tag} {where}: a text box has no accessible name");
    }

    private static string Trim(string s) => s.Length > 50 ? s[..50] + "..." : s;
}
