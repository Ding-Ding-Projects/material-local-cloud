using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;
using LocalCloud.Workspace;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// The layout probe against the real dockview workspace: the web tab strip and the native panes laid over it. It walks every
/// page at several sizes, themes, languages and display scales, captures the whole window with PrintWindow (so the web layer
/// is in the picture), and reports panes that are not where the tabs say, tab labels that are cut, and a reading order that
/// does not put the tabs before the pane.
/// </summary>
internal static class DockProbe
{
    public static int Run(Application app, Settings settings, string folder, string? wording = null)
    {
        var shots = Path.Combine(folder, "dock-shots"); Directory.CreateDirectory(shots);
        var findings = new List<Finding>();
        var checks = new List<object>();
        var window = new MainWindow(settings, true, dock: true) { Left = 0, Top = 0 };
        app.MainWindow = window;
        var ready = false;
        if (window.Workspace is DockWorkspace d) d.Dock.Ready += () => ready = true;
        window.Show();
        LayoutProbe.PumpUntil(() => ready || window.Workspace.Kind != "dockview");
        LayoutProbe.Pump();
        if (!ready || window.Workspace.Kind != "dockview")
        {
            findings.Add(new("dock-not-started", "workspace", "the web layer did not become ready"));
            return Finish(window, folder, window.Pages.Select(p => p.Meta.Id).ToList(), findings, checks, 0);
        }
        LayoutProbe.Settle();

        var pages = window.Pages.Select(p => p.Meta.Id).ToList();
        var latencies = new List<double>();
        var shot = 0;
        // 100% at both supported sizes, then the larger display scales at the smallest supported layout.
        var plan = new List<(int W, int H, double Scale, string Theme, string Lang)>();
        foreach (var (w, h) in new[] { (1440, 960), (960, 720) })
            foreach (var theme in new[] { "light", "dark" })
                foreach (var lang in new[] { "en", "both" })
                    plan.Add((w, h, 1.0, theme, lang));
        foreach (var scale in new[] { 1.25, 1.5, 2.0 }) plan.Add((960, 720, scale, "light", "both"));

        var skipped = new List<string>();
        foreach (var (w, h, scale, theme, lang) in plan)
        {
            // A display scale needs that many physical pixels for the same layout. Say so instead of probing a smaller layout.
            if (w * scale > SystemParameters.PrimaryScreenWidth || h * scale > SystemParameters.PrimaryScreenHeight)
            {
                skipped.Add($"{w}x{h}@{scale * 100:0}% needs {w * scale:0}x{h * scale:0} pixels, this desktop has {SystemParameters.PrimaryScreenWidth:0}x{SystemParameters.PrimaryScreenHeight:0}");
                continue;
            }
            var root = (FrameworkElement)window.Content;
            root.LayoutTransform = scale == 1.0 ? Transform.Identity : new ScaleTransform(scale, scale);
            window.Width = w * scale; window.Height = h * scale; window.WindowState = WindowState.Normal;
            settings.Set("lang", lang); settings.Set("theme", theme);
            window.ApplySettings(); LayoutProbe.Pump(); LayoutProbe.Settle();
            Detectors.DuplicateLabels(window, $"dock-nav/{lang}", findings);
            foreach (var id in pages)
            {
                var where = $"dock/{id}/{lang}/{theme}/{w}x{h}@{scale * 100:0}%";
                window.OpenPage(id);
                var sw = Stopwatch.StartNew();
                var placed = WaitUntilPlaced(window, id, 2500);
                latencies.Add(sw.Elapsed.TotalMilliseconds);
                if (!placed) findings.Add(new("dock-pane-late", where, $"the pane for {id} was not the one visible after 2.5 s"));
                else if (sw.Elapsed.TotalMilliseconds > 200) findings.Add(new("dock-pane-lag", where, $"{sw.Elapsed.TotalMilliseconds:0} ms before the pane followed the tab"));
                LayoutProbe.Settle();
                CheckPanes(window, id, where, findings);
                CheckTabs(window, id, where, findings);
                LayoutProbe.Analyse(window, where, findings);
                Capture(window, Path.Combine(shots, $"{id}-{lang}-{theme}-{w}x{h}-{scale * 100:0}.png"));
                shot++;
            }
        }
        checks.Add(new { name = "scales-not-run", skipped });
        if (wording is not null) { try { WordingOnWeb(window, settings, folder, findings, checks); } catch (Exception e) { findings.Add(new("wording-web-crashed", "web", e.ToString())); } }
        CheckReadingOrder(window, findings, checks);
        checks.Add(new { name = "pane-follows-tab", samples = latencies.Count, medianMs = latencies.Count == 0 ? 0 : latencies.OrderBy(x => x).ElementAt(latencies.Count / 2), maxMs = latencies.Count == 0 ? 0 : latencies.Max() });
        return Finish(window, folder, pages, findings, checks, shot);
    }

    private static int Finish(MainWindow window, string folder, List<string> pages, List<Finding> findings, List<object> checks, int shots)
    {
        window.Close();
        var report = new { generated = DateTimeOffset.Now, mode = "dockview", pages, findings = findings.Count, checks, items = findings };
        File.WriteAllText(Path.Combine(folder, "dock-report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"dock probe: {pages.Count} pages, {shots} captures, {findings.Count} findings");
        return findings.Count == 0 ? 0 : 1;
    }

    private static string Script(MainWindow window, string script)
    {
        var task = Dock(window)!.Web.ExecuteScriptAsync(script);
        LayoutProbe.PumpUntil(() => task.IsCompleted);
        return JsonSerializer.Deserialize<string>(task.Result) ?? "";
    }

    /// <summary>
    /// A wording file dropped over the web layer takes the same route as one dropped on the window: the page's own drop handler
    /// reads it and hands it to the native side. Afterwards the words of the tab strip and the close buttons follow it too.
    /// </summary>
    private static void WordingOnWeb(MainWindow window, Settings settings, string folder, List<Finding> findings, List<object> checks)
    {
        Wording.Clear(settings.Folder); settings.Remove("wording.loaded");
        window.Width = 1440; window.Height = 960; settings.Set("lang", "en"); settings.Set("theme", "light"); window.ApplySettings(); LayoutProbe.Settle();
        var bytes = WordingProbe.Auto(folder);
        var drop = "(()=>{const b=atob('" + Convert.ToBase64String(bytes) + "');const u=new Uint8Array(b.length);for(let i=0;i<b.length;i++)u[i]=b.charCodeAt(i);const dt=new DataTransfer();dt.items.add(new File([u],'wording.json',{type:'application/json'}));window.dispatchEvent(new DragEvent('drop',{dataTransfer:dt,bubbles:true,cancelable:true}));return 'sent'})()";
        var sounds = Sounds.Log.Count;
        Dock(window)!.Web.ExecuteScriptAsync(drop);
        var deadline = Stopwatch.StartNew();
        LayoutProbe.PumpUntil(() => Wording.Loaded || deadline.ElapsedMilliseconds > 5000);
        LayoutProbe.Settle();
        if (!Wording.Loaded) { findings.Add(new("wording-web-drop-not-applied", "web", "a file dropped over the web layer did not load")); return; }
        if (Sounds.Log.Count != sounds + 1 || Sounds.Log[^1] != "success") findings.Add(new("wording-web-drop-sound", "web", string.Join(",", Sounds.Log.Skip(sounds))));
        var json = Script(window, "JSON.stringify({tabs:[...document.querySelectorAll('.dv-tab span')].map(e=>e.textContent),close:[...document.querySelectorAll('.lc-close')].map(e=>e.getAttribute('aria-label'))})");
        var seen = JsonDocument.Parse(json).RootElement;
        var words = seen.GetProperty("tabs").EnumerateArray().Select(e => e.GetString() ?? "").Concat(seen.GetProperty("close").EnumerateArray().Select(e => e.GetString() ?? "")).ToList();
        foreach (var w in words.Where(Wording.HasReplaceablePhrase)) findings.Add(new("wording-web-skipped-seam", "web", w));
        // A refused file over the web layer changes nothing.
        var count = Wording.Count;
        Dock(window)!.Web.ExecuteScriptAsync("(()=>{const dt=new DataTransfer();dt.items.add(new File(['not json'],'x.json'));window.dispatchEvent(new DragEvent('drop',{dataTransfer:dt,bubbles:true,cancelable:true}))})()");
        var wait = Stopwatch.StartNew(); LayoutProbe.PumpUntil(() => Sounds.Log[^1] == "invalid" || wait.ElapsedMilliseconds > 4000);
        if (Wording.Count != count || Sounds.Log[^1] != "invalid") findings.Add(new("wording-web-refused", "web", "a refused file over the web layer changed the wording or did not sound"));
        checks.Add(new { name = "wording-over-web", entries = count, words = words.Count });
        Wording.Clear(settings.Folder); settings.Remove("wording.loaded"); window.RebuildAll(); LayoutProbe.Settle();
    }

    private static DockHost? Dock(MainWindow window) => (window.Workspace as DockWorkspace)?.Dock;

    private static IEnumerable<string> VisiblePanes(DockHost dock) => dock.Panes.Where(p => p.Value.Visibility == Visibility.Visible && p.Value.Width > 0).Select(p => p.Key);

    private static bool WaitUntilPlaced(MainWindow window, string id, int ms)
    {
        var dock = Dock(window);
        if (dock is null) return false;
        var deadline = Stopwatch.StartNew();
        var ok = false;
        LayoutProbe.PumpUntil(() => ok = deadline.ElapsedMilliseconds > ms || VisiblePanes(dock).SequenceEqual([id]));
        return VisiblePanes(dock).SequenceEqual([id]);
    }

    /// <summary>Exactly the pane of the active tab is shown, inside the workspace, clear of the tab strip.</summary>
    private static void CheckPanes(MainWindow window, string id, string where, List<Finding> findings)
    {
        var dock = Dock(window)!;
        var visible = VisiblePanes(dock).ToList();
        if (!visible.SequenceEqual([id])) findings.Add(new("dock-pane-mismatch", where, $"active {id}, visible panes [{string.Join(", ", visible)}]"));
        if (dock.Panes.TryGetValue(id, out var pane) && pane.Visibility == Visibility.Visible)
        {
            var top = Canvas.GetTop(pane); var left = Canvas.GetLeft(pane);
            if (top < 24) findings.Add(new("dock-pane-over-tabs", where, $"pane top {top:0}px sits on the tab strip"));
            if (left + pane.Width > dock.ActualWidth + 1 || top + pane.Height > dock.ActualHeight + 1) findings.Add(new("dock-pane-outside", where, $"pane {left:0},{top:0} {pane.Width:0}x{pane.Height:0} in {dock.ActualWidth:0}x{dock.ActualHeight:0}"));
        }
    }

    private sealed record TabInfo(string Text, bool Active, double Width, double ScrollWidth, double Left, double Right);

    /// <summary>Reads the web tab strip: the active tab is the page's, no label is cut, and every tab lies inside the strip.</summary>
    private static void CheckTabs(MainWindow window, string id, string where, List<Finding> findings)
    {
        var dock = Dock(window)!;
        var script = "JSON.stringify({overflow:!!document.querySelector('.dv-tabs-overflow-dropdown-root,.dv-tabs-overflow-container'),tabs:[...document.querySelectorAll('.dv-tab')].map(t=>{const s=t.querySelector('span');const r=t.getBoundingClientRect();return {text:s?s.textContent:t.textContent,active:t.classList.contains('dv-active-tab'),width:s?s.clientWidth:0,scrollWidth:s?s.scrollWidth:0,left:r.left,right:r.right}})})";
        var task = dock.Web.ExecuteScriptAsync(script);
        LayoutProbe.PumpUntil(() => task.IsCompleted);
        var json = JsonSerializer.Deserialize<string>(task.Result) ?? "[]";
        var parsed = JsonDocument.Parse(json).RootElement;
        var overflow = parsed.GetProperty("overflow").GetBoolean();
        var tabs = parsed.GetProperty("tabs").EnumerateArray().Select(e => new TabInfo(e.GetProperty("text").GetString() ?? "", e.GetProperty("active").GetBoolean(), e.GetProperty("width").GetDouble(), e.GetProperty("scrollWidth").GetDouble(), e.GetProperty("left").GetDouble(), e.GetProperty("right").GetDouble())).ToList();
        var title = Loc.T(window.Pages.First(p => p.Meta.Id == id).Meta.TitleKey);
        var active = tabs.Where(t => t.Active).ToList();
        if (active.Count != 1) findings.Add(new("dock-tab-active", where, $"{active.Count} active tabs"));
        else if (active[0].Text != title) findings.Add(new("dock-tab-title", where, $"active tab '{active[0].Text}', page title '{title}'"));
        var viewport = dock.ActualWidth;
        foreach (var t in tabs)
        {
            if (t.ScrollWidth > t.Width + 1.5 && t.Width < 219) findings.Add(new("dock-tab-cut", where, t.Text));
            // Tabs beyond the strip are fine only behind dockview's overflow list; the active tab must always be in view.
            var outside = t.Left < -1 || t.Right > viewport + 1;
            if (outside && (t.Active || !overflow)) findings.Add(new("dock-tab-outside", where, (t.Active ? "active tab " : overflow ? "" : "no overflow list: ") + t.Text));
        }
        if (tabs.Count != window.Workspace.OpenIds.Count) findings.Add(new("dock-tab-count", where, $"{tabs.Count} tabs for {window.Workspace.OpenIds.Count} open pages"));
    }

    /// <summary>The tab strip (web) comes before the pane content (native) in the order a screen reader walks.</summary>
    private static void CheckReadingOrder(MainWindow window, List<Finding> findings, List<object> checks)
    {
        var dock = Dock(window)!;
        var order = new List<string>();
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(dock); i++) order.Add(VisualTreeHelper.GetChild(dock, i).GetType().Name);
        var web = order.IndexOf("WebView2CompositionControl"); var layer = order.IndexOf("Canvas");
        if (web < 0 || layer < 0 || web > layer) findings.Add(new("dock-reading-order", "workspace", "visual order: " + string.Join(", ", order)));
        // Native panes are not tab stops themselves, so Tab moves from the tab strip into the visible pane's own controls.
        foreach (var pane in dock.Panes.Values)
            if (pane.IsTabStop || pane.Focusable) findings.Add(new("dock-pane-tabstop", "workspace", "a pane holder takes focus itself"));
        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(dock);
        checks.Add(new { name = "reading-order", visualChildren = order, automationChildren = peer?.GetChildren()?.Select(c => c.GetClassName()).ToList() });
    }

    /// <summary>
    /// The whole window as a person sees it. The web layer is a composition control that WPF cannot render and PrintWindow
    /// returns blank for this chrome, so the picture is composed: the WPF window without the web layer, the web page from the
    /// browser's own screenshot at the workspace rectangle, and the native panes drawn over it.
    /// </summary>
    private static void Capture(MainWindow window, string path)
    {
        var dock = Dock(window)!;
        var web = dock.Web;
        var layer = VisualTreeHelper.GetChild(dock, 1) as Canvas;
        var w = (int)Math.Max(1, window.ActualWidth); var h = (int)Math.Max(1, window.ActualHeight);
        var shot = web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}");
        LayoutProbe.PumpUntil(() => shot.IsCompleted);
        var webImage = new System.Windows.Media.Imaging.BitmapImage();
        using (var ms = new MemoryStream(Convert.FromBase64String(JsonDocument.Parse(shot.Result).RootElement.GetProperty("data").GetString()!)))
        {
            webImage.BeginInit(); webImage.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; webImage.StreamSource = ms; webImage.EndInit(); webImage.Freeze();
        }
        var baseBitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var webVisibility = web.Visibility; var layerVisibility = layer?.Visibility ?? Visibility.Visible;
        web.Visibility = Visibility.Hidden; if (layer is not null) layer.Visibility = Visibility.Hidden;
        baseBitmap.Render(window);
        web.Visibility = webVisibility; if (layer is not null) layer.Visibility = layerVisibility;
        var dockRect = dock.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(0, 0, dock.ActualWidth, dock.ActualHeight));
        var composed = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(baseBitmap, new System.Windows.Rect(0, 0, w, h));
            dc.DrawImage(webImage, dockRect);
            if (layer is not null && layer.TransformToAncestor(window) is System.Windows.Media.MatrixTransform matrix)
            {
                dc.PushTransform(matrix);
                dc.DrawRectangle(new VisualBrush(layer) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new System.Windows.Rect(0, 0, layer.ActualWidth, layer.ActualHeight), ViewportUnits = BrushMappingMode.Absolute, Viewport = new System.Windows.Rect(0, 0, layer.ActualWidth, layer.ActualHeight) }, null, new System.Windows.Rect(0, 0, layer.ActualWidth, layer.ActualHeight));
                dc.Pop();
            }
        }
        composed.Render(visual);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(composed));
        using var file = File.Create(path); encoder.Save(file);
    }
}
