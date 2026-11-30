using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// Walks every page in every language, theme and size, writes PNGs of the real window and a JSON report of layout findings,
/// the personal-wording seam check and the motion mapping check. Exits nonzero when anything is found.
/// </summary>
internal static class LayoutProbe
{
    public static int Run(Application app, Settings settings, string folder, string? wordingFile)
    {
        Directory.CreateDirectory(folder);
        // Async page code called between pump frames must resume on the window's thread, as it does in a person's run.
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var shots = Path.Combine(folder, "shots"); Directory.CreateDirectory(shots);
        var findings = new List<Finding>();
        var checks = new List<object>();
        // The probe never uses the real engine folder or the default engine port.
        settings.Set("engine.data", Path.Combine(folder, "engine")); settings.Set("engine.port", FreePort());
        if (LaunchOptions.ProbeDock) return DockProbe.Run(app, settings, folder, wordingFile);
        if (LaunchOptions.NoMotion) Motion.Master = false;
        var window = new MainWindow(settings, true) { Left = 0, Top = 0 };
        app.MainWindow = window;
        window.Show();
        Pump();

        var pages = window.Pages.Select(p => p.Meta.Id).Where(id => LaunchOptions.Pages.Count == 0 || LaunchOptions.Pages.Contains(id, StringComparer.OrdinalIgnoreCase)).ToList();
        string[] langs = ["en", "yue", "both"]; langs = langs.Where(l => LaunchOptions.Langs.Count == 0 || LaunchOptions.Langs.Contains(l)).ToArray();
        string[] themes = ["light", "dark"]; themes = themes.Where(t => LaunchOptions.Themes.Count == 0 || LaunchOptions.Themes.Contains(t)).ToArray();
        (int W, int H)[] sizes = [(1440, 960), (960, 720)];
        if (LaunchOptions.Sizes.Count > 0) sizes = sizes.Where(z => LaunchOptions.Sizes.Contains($"{z.W}x{z.H}")).ToArray();
        // A focused run names its stages; with no list every stage runs.
        bool Stage(string name) => LaunchOptions.Stages.Count == 0 && LaunchOptions.Pages.Count == 0 || LaunchOptions.Stages.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (LaunchOptions.ProbeSeed)
        {
            var error = ProbeSeed.Run(window.Engine, n => findings.Add(new("seed-failed", "engine", n)));
            if (error is not null) findings.Add(new("seed-failed", "engine", error));
            window.RebuildAll(); Pump();
        }
        var shot = 0;
        foreach (var (w, h) in sizes)
        foreach (var theme in themes)
        foreach (var lang in langs)
        {
            window.Width = w; window.Height = h; window.WindowState = WindowState.Normal;
            settings.Set("lang", lang); settings.Set("theme", theme);
            window.ApplySettings(); Pump();
            Detectors.DuplicateLabels(window, $"nav/{lang}", findings);
            foreach (var id in pages)
            {
                window.OpenPage(id); Settle();
                var where = $"{id}/{lang}/{theme}/{w}x{h}";
                Analyse(window, where, findings);
                Detectors.FloatingCover(window, where, findings);
                Detectors.RailLength(window, where, findings);
                Detectors.ResidualTransforms(window, where, findings);
                if (shot++ % 1 == 0) Save(window, Path.Combine(shots, $"{id}-{lang}-{theme}-{w}x{h}.png"));
            }
        }

        // Motion mapping: every element kind has a mapping, and reduced motion zeroes every duration.
        var motion = new List<object>();
        if (Stage("motion")) foreach (var kind in Motion.KindIds)
        {
            var k = Motion.Get(kind);
            Motion.UserReduced = false; Motion.Master = true;
            var normal = Motion.Time(k).TimeSpan;
            Motion.UserReduced = true;
            var reduced = Motion.Time(k).TimeSpan;
            Motion.UserReduced = false;
            if (normal <= TimeSpan.Zero) findings.Add(new("motion-unmapped", kind, "no duration when motion is on"));
            if (reduced != TimeSpan.Zero) findings.Add(new("motion-ignores-reduced", kind, "duration is not zero with reduced motion"));
            motion.Add(new { kind, normalMs = normal.TotalMilliseconds, reducedMs = reduced.TotalMilliseconds });
        }
        if (Stage("motion")) foreach (var kind in Motion.KindIds) if (Motion.Map.All(m => m.Kind != kind)) findings.Add(new("motion-no-surface", kind, "no surface is listed for this kind"));
        checks.Add(new { name = "motion", kinds = motion });

        // Personal wording seam: with a synthetic file loaded, no visible non-literal English text may still hold a replaceable phrase.
        if (wordingFile is not null && Stage("wording"))
        {
            var bytes = wordingFile == "auto" ? WordingProbe.Auto(folder) : File.ReadAllBytes(wordingFile);
            var load = Wording.Load(bytes, null);
            if (!load.Ok) findings.Add(new("wording-load", wordingFile, load.Error ?? "refused"));
            window.RebuildAll();
            window.Width = 1440; window.Height = 960;
            settings.Set("lang", "en"); settings.Set("theme", "light"); window.ApplySettings(); Pump();
            var skipped = 0; var seen = 0;
            foreach (var id in pages)
            {
                window.OpenPage(id); Pump(); Pump();
                foreach (var tb in Descendants<TextBlock>(window))
                {
                    if (!IsShown(tb) || string.IsNullOrWhiteSpace(tb.Text) || IsLiteral(tb)) continue;
                    seen++;
                    if (Wording.HasReplaceablePhrase(tb.Text)) { skipped++; findings.Add(new("wording-skipped-seam", id, tb.Text)); }
                }
                foreach (var el in Descendants<FrameworkElement>(window))
                {
                    if (!IsShown(el) || IsLiteral(el) || el.Tag as string == "literal-name") continue;
                    var name = AutomationProperties.GetName(el);
                    if (name.Length > 0 && Wording.HasReplaceablePhrase(name)) { skipped++; findings.Add(new("wording-skipped-seam", id + " (accessible name)", name)); }
                }
            }
            checks.Add(new { name = "wording", entries = load.Count, textBlocksSeen = seen, skipped });
            Wording.Clear(null);
            WordingProbe.Behaviours(window, settings, folder, findings, checks);
        }

        if (Stage("home") && !LaunchOptions.ProbeSeed)
        {
            try { HomeProbe.Run(window, settings, shots, findings, checks); }
            catch (Exception e) { findings.Add(new("home-probe-crashed", "home", e.ToString())); }
        }

        if (Stage("statements")) StatementsProbe.Run(window, settings, findings, checks);
        if (Stage("guard")) GuardProbe.Run(window, settings, shots, langs, themes, findings, checks);

        // The two-key dialog in each state, in the light and dark themes.
        foreach (var theme in Stage("super") ? themes : [])
        {
            window.Width = 1440; window.Height = 960; settings.Set("lang", "en"); settings.Set("theme", theme); window.ApplySettings(); Pump();
            window.OpenPage("requests"); Settle();
            var done = window.ShowSuperForProbe(); Settle();
            var view = SuperConfirmation.SuperView.Current;
            if (view is null) { findings.Add(new("super-missing", theme, "the dialog did not open")); continue; }
            Save(window, Path.Combine(shots, $"super-{theme}-0-start.png")); Analyse(window, "super/" + theme, findings);
            view.ProbeKeyA(); Settle(); Save(window, Path.Combine(shots, $"super-{theme}-1-one-key.png"));
            view.ProbeSlide(1); Pump(); if (view.ProbePhase != SuperPhase.Idle && view.ProbePhase != SuperPhase.OneKey) findings.Add(new("super-slider-without-keys", theme, view.ProbePhase.ToString()));
            view.ProbeKeyB(); Settle(); Save(window, Path.Combine(shots, $"super-{theme}-2-armed.png"));
            view.ProbeSlide(0.55); Settle(); Save(window, Path.Combine(shots, $"super-{theme}-3-partial.png"));
            view.ProbeSlide(1); Settle(); Save(window, Path.Combine(shots, $"super-{theme}-4-full.png")); Analyse(window, "super-full/" + theme, findings);
            var release = Dispatcher.CurrentDispatcher.InvokeAsync(() => view.ProbeRelease()).Task.Unwrap(); Pump(); Save(window, Path.Combine(shots, $"super-{theme}-5-running.png"));
            PumpUntil(() => release.IsCompleted);
            Settle(); Save(window, Path.Combine(shots, $"super-{theme}-6-done.png"));
            if (view.ProbePhase != SuperPhase.Succeeded) findings.Add(new("super-not-succeeded", theme, view.ProbePhase.ToString()));
            view.ProbeClose(); Pump();
        }

        foreach (var u in Program.Uncaught) findings.Add(new("uncaught-exception", "dispatcher", u.Length > 600 ? u[..600] : u));
        checks.Add(new { name = "motion-played", played = Motion.PlayedKinds.Order().ToList(), notPlayedInThisRun = Motion.KindIds.Except(Motion.PlayedKinds).ToList() });
        if (LaunchOptions.ProbeSeed && window.Engine.State == EngineState.Running) { var stop = window.Engine.StopAsync(); PumpUntil(() => stop.IsCompleted); }
        window.Close();
        var report = new { generated = DateTimeOffset.Now, pages, findings = findings.Count, checks, items = findings };
        File.WriteAllText(Path.Combine(folder, "layout-report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"probe: {pages.Count} pages, {shot} captures, {findings.Count} findings");
        return findings.Count == 0 ? 0 : 1;
    }

    /// <summary>A free loopback port, so the probe engine never meets a real engine or a stray one.</summary>
    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start();
        var port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return port;
    }

    /// <summary>Waits for entrance motion, so a capture shows the page a person sees.</summary>
    internal static void Settle()
    {
        Pump();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(700), DispatcherPriority.Background, (s, _) => { ((DispatcherTimer)s!).Stop(); frame.Continue = false; }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        Pump();
    }

    internal static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background, (s, _) => { if (done()) { ((DispatcherTimer)s!).Stop(); frame.Continue = false; } }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    internal static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });

    internal static void Save(Window window, string path)
    {
        var w = (int)Math.Max(1, window.ActualWidth); var h = (int)Math.Max(1, window.ActualHeight);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(window);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(path); enc.Save(f);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var d in Descendants<T>(child)) yield return d;
        }
    }

    private static bool IsShown(FrameworkElement e) => e.IsVisible && e.ActualWidth > 0 && e.ActualHeight > 0;

    private static bool IsLiteral(DependencyObject e)
    {
        for (DependencyObject? c = e; c is not null; c = c is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(c) : LogicalTreeHelper.GetParent(c))
            if (c is FrameworkElement { Tag: "literal" }) return true;
        return false;
    }

    internal static void Analyse(Window window, string where, List<Finding> findings)
    {
        var bounds = new Rect(0, 0, window.ActualWidth, window.ActualHeight);
        // WPF turns a radius far above half the height into an ellipse across the whole width.
        foreach (var b in Descendants<Border>(window))
            if (IsShown(b) && b.CornerRadius.TopLeft > 100 && b.ActualWidth > b.ActualHeight * 1.5)
                findings.Add(new("stretched-corner", where, $"radius {b.CornerRadius.TopLeft} on {b.ActualWidth:0}x{b.ActualHeight:0}"));
        foreach (var e in Descendants<FrameworkElement>(window))
            if (IsShown(e) && e.Opacity is > 0 and < 0.99 && e.IsEnabled && e is not System.Windows.Shapes.Shape && e.RenderTransform is TranslateTransform)
                findings.Add(new("faded-after-entry", where, $"{e.GetType().Name} opacity {e.Opacity:0.00}"));
        Detectors.Overlaps(window, where, findings);
        Detectors.MissingGlyphs(window, where, findings);
        Detectors.StrayDash(window, where, findings);
        Detectors.BlankInputs(window, where, findings);
        Detectors.ChromeCut(window, where, findings);
        Detectors.Contrast(window, where, findings);
        Detectors.CutControls(window, where, findings);
        foreach (var tb in Descendants<TextBlock>(window))
        {
            if (!IsShown(tb) || string.IsNullOrWhiteSpace(tb.Text)) continue;
            if (tb.TextWrapping == TextWrapping.NoWrap && tb.TextTrimming == TextTrimming.None)
            {
                var ft = new FormattedText(tb.Text, CultureInfo.CurrentCulture, tb.FlowDirection, new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch), tb.FontSize, Brushes.Black, 1.0);
                if (ft.WidthIncludingTrailingWhitespace > tb.ActualWidth + 1.5 && !InScroller(tb)) findings.Add(new("clipped-text", where, tb.Text));
            }
        }
        foreach (var el in Descendants<FrameworkElement>(window))
        {
            if (!IsShown(el) || InScroller(el) || el is Window) continue;
            if (el is Button or ToggleButton or TextBox)
            {
                var r = el.TransformToAncestor(window).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
                if (r.Right > bounds.Right + 1 || r.Bottom > bounds.Bottom + 1 || r.Left < -1) findings.Add(new("outside-bounds", where, AutomationProperties.GetName(el)));
                var named = AutomationProperties.GetName(el).Length > 0 || (el is ContentControl { Content: string s } && s.Length > 0);
                if (!named) findings.Add(new("missing-name", where, el.GetType().Name));
            }
        }
    }

    private static bool InScroller(DependencyObject e)
    {
        for (var c = VisualTreeHelper.GetParent(e); c is not null; c = VisualTreeHelper.GetParent(c))
            if (c is ScrollViewer) return true;
        return false;
    }
}
