using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LocalCloud.Workspace;

namespace WorkspaceProbe;

/// <summary>Opens the dock host, drives it and writes what really happened. Run it on a hidden desktop.</summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var folder = Path.GetFullPath(args.Length > 0 ? args[0] : "probe");
        Directory.CreateDirectory(folder);
        var checks = new List<object>();
        var failed = 0;
        void Check(string name, bool ok, object? detail = null)
        {
            checks.Add(new { name, ok, detail });
            if (!ok) failed++;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dock = new DockHost();
        var window = new Window { Title = "Workspace probe", Width = 1280, Height = 800, Left = 0, Top = 0, Content = dock, Background = Brushes.Black };

        FrameworkElement Page(string name, Color color) => new Border
        {
            Background = new SolidColorBrush(color),
            Child = new StackPanel
            {
                Margin = new Thickness(24),
                Children =
                {
                    new TextBlock { Text = name, FontSize = 22, Foreground = Brushes.White },
                    new TextBox { Text = "native text", Margin = new Thickness(0, 12, 0, 0), Width = 220, HorizontalAlignment = HorizontalAlignment.Left },
                },
            },
        };

        async Task<bool> Until(Func<bool> test, int ms = 8000)
        {
            for (var t = 0; t < ms; t += 50)
            {
                if (test()) return true;
                await Task.Delay(50);
            }
            return test();
        }

        bool Shown(string id) => dock.Panes.TryGetValue(id, out var p) && p.Visibility == Visibility.Visible;

        void Shot(string name)
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            var bitmap = new RenderTargetBitmap((int)(dock.ActualWidth * dpi.DpiScaleX), (int)(dock.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bitmap.Render(dock);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            encoder.Save(file);
        }

        async Task WebShot(string name)
        {
            var data = JsonDocument.Parse(await dock.Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}"));
            File.WriteAllBytes(Path.Combine(folder, name + "-web.png"), Convert.FromBase64String(data.RootElement.GetProperty("data").GetString()!));
        }

        window.Loaded += async (_, _) =>
        {
            try
            {
                string? layout = null;
                string? close = null;
                var ready = false;
                dock.LayoutChanged += l => layout = l;
                dock.CloseRequested += id => close = id;
                dock.Ready += () => ready = true;
                await dock.StartAsync(Path.Combine(folder, "webview"));
                dock.Open("s3", "Buckets", Page("Buckets", Color.FromRgb(30, 60, 90)));
                dock.Open("logs", "Logs", Page("Logs", Color.FromRgb(70, 40, 80)), "s3", DockDirection.Right);
                dock.Open("queues", "Queues", Page("Queues", Color.FromRgb(40, 80, 50)), "s3");
                Check("web layer ready", await Until(() => ready));
                Check("split panes placed", await Until(() => Shown("logs") && dock.Panes["logs"].ActualWidth > 100));
                Check("hidden tab collapsed", await Until(() => !Shown("s3")));
                await Task.Delay(500);
                var queues = dock.Panes["queues"];
                var logs = dock.Panes["logs"];
                var right = Canvas.GetLeft(logs);
                var left = Canvas.GetLeft(queues) + queues.ActualWidth;
                Check("panes do not overlap", left <= right + 0.5, new { left, right });
                Check("pane clears the tab strip", Canvas.GetTop(queues) >= 30, Canvas.GetTop(queues));
                Shot("split");
                await WebShot("split");
                dock.Activate("s3");
                Check("tab activation swaps native panes", await Until(() => Shown("s3") && !Shown("queues")));
                window.Width = 900;
                window.Height = 640;
                Check("resize follows", await Until(() => Canvas.GetLeft(logs) + logs.ActualWidth <= dock.ActualWidth + 1 && logs.ActualHeight < 600));
                var box = (TextBox)((StackPanel)((Border)dock.Panes["s3"].Content).Child).Children[1];
                box.Focus();
                Check("native control takes focus", box.IsFocused);
                var names = await dock.Web.ExecuteScriptAsync("JSON.stringify({tabs:document.querySelectorAll('.dv-tab').length,roles:[...document.querySelectorAll('[role=tab],[role=tablist],[role=tabpanel]')].map(e=>e.getAttribute('role')),names:[...document.querySelectorAll('.lc-close')].map(e=>e.getAttribute('aria-label'))})");
                Check("tabs expose names and roles", names.Contains("Close Buckets") && names.Contains("tablist"), names);

                // Real pointer events through the browser pipeline: drag Queues to the right edge of Logs.
                var point = JsonSerializer.Deserialize<double[]>(await dock.Web.ExecuteScriptAsync("(()=>{const t=[...document.querySelectorAll('.dv-tab')].find(e=>e.textContent.includes('Queues')).getBoundingClientRect();return [t.left+20,t.top+t.height/2,innerWidth-20,innerHeight/2]})()"))!;
                Task Mouse(string type, double x, double y, int buttons) => dock.Web.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = "left", buttons, clickCount = 1 }));
                await Mouse("mousePressed", point[0], point[1], 1);
                var faded = await Until(() => dock.IsInteracting, 1500);
                for (var i = 1; i <= 12; i++)
                {
                    await Mouse("mouseMoved", point[0] + (point[2] - point[0]) * i / 12, point[1] + (point[3] - point[1]) * i / 12, 1);
                    await Task.Delay(25);
                }
                var overlay = await dock.Web.ExecuteScriptAsync("document.querySelectorAll('[class*=drop-target]').length");
                Shot("dragging");
                await WebShot("dragging");
                await Mouse("mouseReleased", point[2], point[3], 0);
                Check("panes step aside during a drag", faded);
                Check("drop target appears", overlay != "0", overlay);
                Check("drag makes a new split", await Until(() => Shown("queues") && Shown("s3") && Shown("logs")));
                Check("panes return after the drag", await Until(() => !dock.IsInteracting, 2000));
                await Task.Delay(300);
                Shot("after-drag");

                await dock.Web.ExecuteScriptAsync("[...document.querySelectorAll('.lc-close')].find(e=>e.getAttribute('aria-label')==='Close Logs').click()");
                Check("close asks the native side", await Until(() => close == "logs") && dock.Panes.ContainsKey("logs"));
                dock.Close("logs");
                await Task.Delay(400);
                Check("close removes the pane", !dock.Panes.ContainsKey("logs"));
                dock.RequestLayout();
                await Task.Delay(400);
                var saved = layout!;
                dock.Close("s3");
                dock.Close("queues");
                await Task.Delay(300);
                dock.ContentFactory = id => Page(id, Colors.DarkSlateGray);
                dock.Restore(saved);
                Check("layout restores", await Until(() => Shown("s3") && Shown("queues")));
                bool? restored = null;
                dock.Restored += (ok, _) => restored = ok;
                dock.Restore("{\"nope\":1}");
                Check("bad layout is refused, not fatal", await Until(() => restored == false));
                window.WindowState = WindowState.Maximized;
                await Task.Delay(600);
                Check("maximise survives", window.WindowState == WindowState.Maximized);
            }
            catch (Exception error)
            {
                Check("no exception", false, error.ToString());
            }
            File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(new { failed, dpi = VisualTreeHelper.GetDpi(window).DpiScaleX, runtime = Environment.Version.ToString(), checks }, new JsonSerializerOptions { WriteIndented = true }));
            app.Shutdown(failed);
        };
        window.Show();
        return app.Run();
    }
}
