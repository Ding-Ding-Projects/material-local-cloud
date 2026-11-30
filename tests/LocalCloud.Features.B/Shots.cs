using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features.Checks;

/// <summary>
/// Opens the real window and draws named states of the account features into PNGs, for looking at. Run on a hidden desktop:
/// <c>LocalCloud.Features.B.exe --shots folder</c>. Popups open in their own window and are not captured by this route.
/// </summary>
public static class Shots
{
    public static int Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/MaterialLocalCloud;component/Theme/Styles.xaml") });
        var settings = new Settings(Path.Combine(folder, "profile")); settings.Set("motion.reduced", true);
        Tokens.Apply(app.Resources, "light", Tokens.DefaultAccent, false);
        var window = new MainWindow(settings, true) { Left = 0, Top = 0, Width = 1440, Height = 960 };
        app.MainWindow = window;
        window.Show();
        Pump();
        window.OpenPage("notifications"); Pump(); Pump();
        var ctx = FeatureRuntime.Context!;
        var failures = 0;
        void Shot(string name)
        {
            Pump(); Pump();
            var root = (FrameworkElement)window.Content; root.UpdateLayout();
            var bmp = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
            using var f = File.Create(Path.Combine(folder, name + ".png")); enc.Save(f);
            Console.WriteLine("shot " + name);
        }
        void Scene(string name, Action run) { try { run(); } catch (Exception e) { failures++; Console.WriteLine("SCENE FAILED " + name + ": " + e); } }

        Scene("notifications", () =>
        {
            NotificationHub.Clear();
            NotificationHub.Post("Queue orders-dlq was created.", "good", "sqs");
            NotificationHub.Post("Key alias/app was disabled.", "warn", "kms");
            NotificationHub.Post("The engine stopped unexpectedly.", "bad", "engine");
            NotificationHub.Post("Region changed to us-east-1.", "info", "shell");
            Shot("notifications-toasts-and-centre");
        });
        Scene("palette", () =>
        {
            PaletteFeature.Show(ctx);
            Shot("palette-open");
            ctx.HideDialog();
        });
        Scene("adhd", () =>
        {
            foreach (var id in AdhdModes.Ids) settings.Set(AdhdModes.Key(id), true);
            settings.Set("adhd.one.text", "Reply to the invoice thread");
            window.OpenPage("adhd"); Pump(); Pump();
            AdhdFeature.Refresh();
            File.WriteAllText(Path.Combine(folder, "adhd-debug.txt"), "veil=" + AdhdFeature._veil?.Visibility + "/parent=" + (AdhdFeature._veil?.Parent == FeatureRuntime.Layer) + "/rs=" + AdhdFeature._veil?.RenderSize + "/c0=" + (AdhdFeature._veil?.Children[0] as System.Windows.Controls.Border)?.Background + "/" + (AdhdFeature._veil?.Children[0] as System.Windows.Controls.Border)?.ActualHeight + "/opacity=" + AdhdFeature._veil?.Opacity + "/" + AdhdFeature._veil?.Children.Count + "/" + "" + "/" + AdhdFeature._veil?.ActualWidth + " bounds=" + AdhdFeature.WorkspaceBounds() + " layer=" + FeatureRuntime.Layer?.ActualWidth + " first=" + ((window.Content as System.Windows.Controls.Grid)?.Children[0]?.GetType().Name) + " kids=" + string.Join(",", ((window.Content as System.Windows.Controls.Grid)?.Children.Cast<object>().Select(x => x.GetType().Name) ?? [])));
            Shot("adhd-all-modes-on");
            foreach (var id in AdhdModes.Ids) settings.Set(AdhdModes.Key(id), false);
            AdhdFeature.Refresh();
        });
        foreach (var scene in Scenes) Scene(scene.Name, () => scene.Run(window, ctx, Shot, Pump));
        window.Close();
        return failures;
    }

    /// <summary>Later features add their own states here.</summary>
    public static readonly List<(string Name, Action<MainWindow, PageContext, Action<string>, Action> Run)> Scenes = [];

    public static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
}
