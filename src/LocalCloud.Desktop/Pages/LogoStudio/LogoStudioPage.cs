using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.LogoStudio;

[Page("logo-studio", 85, "lg.title", Icon = 0xe40a, Group = "customise")]
public sealed class LogoStudioPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => LogoStudioStrings.All;
    private string Folder => Path.Combine(Context.Settings.Folder, "logo");

    public override FrameworkElement Build()
    {
        var s = Context.Settings; Directory.CreateDirectory(Folder);
        BitmapSource? source = null; string sourceName = "";
        var accent = Application.Current.Resources["AccentColor"] is Color c ? c : Colors.Crimson;
        var status = FeatureUi.Status(); var preview = new StackPanel { Orientation = Orientation.Horizontal }; var losses = new StackPanel();
        LogoOptions Options() => new(s.GetString("logo.fit", "contain") == "cover" ? LogoFit.Cover : LogoFit.Contain, s.GetDouble("logo.zoom", 1), s.GetDouble("logo.fx", 0.5), s.GetDouble("logo.fy", 0.5), s.GetDouble("logo.safe", 0.08), s.GetString("logo.bg", "#00000000"));
        void Draw()
        {
            preview.Children.Clear(); losses.Children.Clear();
            if (source is null) { status.Text = Loc.T("lg.pick"); return; }
            var o = Options(); var bad = Features.LogoStudio.ValidateOptions(o); if (bad is not null) { status.Text = Loc.T("lg.badOption", bad); return; }
            foreach (var size in new[] { 128, 64, 32, 16 }) { var img = new Image { Source = Features.LogoStudio.Frame(source, o, size), Width = size, Height = size, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Bottom }; System.Windows.Automation.AutomationProperties.SetName(img, Loc.T("lg.previewAt", size)); preview.Children.Add(img); }
            foreach (var l in Features.LogoStudio.Report(source, o).Losses) { var t = Ui.Text(Loc.T("lg.loss." + l), Tokens.Type.Label, "Warn"); losses.Children.Add(t); }
            status.Text = Loc.T("lg.source", sourceName);
        }
        var presets = new WrapPanel();
        foreach (var id in Features.LogoStudio.Presets)
        {
            var preset = id; var b = new Button { Content = new Image { Source = Features.LogoStudio.Preset(id, 48, accent), Width = 48, Height = 48 }, Margin = new Thickness(0, 0, 8, 8), Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(4) };
            System.Windows.Automation.AutomationProperties.SetName(b, Loc.T("lg.preset." + id)); b.ToolTip = Loc.T("lg.preset." + id);
            b.Click += (_, _) => { source = Features.LogoStudio.Preset(preset, 512, accent); sourceName = Loc.T("lg.preset." + preset); Draw(); };
            presets.Children.Add(b);
        }
        var upload = Ui.Action(Loc.T("lg.upload"), () =>
        {
            var f = FeatureUi.PickOpen("Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*"); if (f is null) return;
            try
            {
                var bytes = File.ReadAllBytes(f); var v = Features.LogoStudio.Validate(bytes, Path.GetExtension(f));
                if (!v.Ok) { status.Text = Loc.T("lg.invalid." + (v.Reason ?? "corrupt")); return; }   // the previous logo and preview stay
                source = Features.LogoStudio.Decode(bytes); sourceName = Path.GetFileName(f); Draw();
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { status.Text = Loc.T("lg.invalid.corrupt"); }
        }, "Filled");
        var fit = Ui.Segments([("contain", Loc.T("lg.contain")), ("cover", Loc.T("lg.cover"))], s.GetString("logo.fit", "contain"), v => { s.Set("logo.fit", v); Draw(); }, Loc.T("lg.fit"));
        Slider Sl(string key, double min, double max, double def, string name) { var sl = new Slider { Minimum = min, Maximum = max, Value = s.GetDouble(key, def), Width = 220 }; System.Windows.Automation.AutomationProperties.SetName(sl, Loc.T(name)); sl.ValueChanged += (_, _) => { s.Set(key, Math.Round(sl.Value, 3)); Draw(); }; return sl; }
        var zoom = Sl("logo.zoom", 1, 4, 1, "lg.zoom"); var fx = Sl("logo.fx", 0, 1, 0.5, "lg.focalX"); var fy = Sl("logo.fy", 0, 1, 0.5, "lg.focalY"); var safe = Sl("logo.safe", 0, 0.3, 0.08, "lg.safe");
        var bg = Ui.Input(s.GetString("logo.bg", "#00000000"), Loc.T("lg.background")); bg.Tag = "literal"; bg.Width = 140; bg.HorizontalAlignment = HorizontalAlignment.Left;
        bg.TextChanged += (_, _) => { if (ColourModel.TryParse(bg.Text, out var col)) { s.Set("logo.bg", col.Hex(true)); Draw(); } else status.Text = Loc.T("lg.badOption", "background"); };
        var apply = Ui.Action(Loc.T("lg.apply"), () =>
        {
            if (source is null) { status.Text = Loc.T("lg.pick"); return; }
            try { Features.LogoStudio.Activate(Folder, source, Options()); status.Text = Loc.T("lg.applied", Folder); Context.Notify(Loc.T("lg.applied", Folder), "info"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { status.Text = Loc.T("lg.applyFailed", e.Message); }   // the files already in place are untouched
        }, "Filled");
        var reset = Ui.Action(Loc.T("lg.reset"), () => { Features.LogoStudio.Reset(Folder); source = null; Draw(); status.Text = Loc.T("lg.resetDone"); }, "Quiet");
        var active = File.Exists(Path.Combine(Folder, "logo-128.png")) ? new Image { Source = LoadFile(Path.Combine(Folder, "logo-128.png")), Width = 64, Height = 64, HorizontalAlignment = HorizontalAlignment.Left } : null;
        Draw();
        var body = new StackPanel
        {
            Children =
            {
                Ui.Muted(Loc.T("lg.local")), Ui.Heading(Loc.T("lg.presets")), presets, FeatureUi.Buttons(upload), FeatureUi.Field(Loc.T("lg.fit"), fit),
                FeatureUi.Field(Loc.T("lg.zoom"), zoom), FeatureUi.Field(Loc.T("lg.focalX"), fx), FeatureUi.Field(Loc.T("lg.focalY"), fy), FeatureUi.Field(Loc.T("lg.safe"), safe), FeatureUi.Field(Loc.T("lg.background"), bg),
                Ui.Heading(Loc.T("lg.preview")), preview, losses, status, FeatureUi.Buttons(apply, reset),
                Ui.Heading(Loc.T("lg.active")), active is null ? Ui.Muted(Loc.T("lg.noActive")) : active,
            },
        };
        return Ui.PageFrame(Loc.T("lg.title"), Loc.T("lg.help"), body);
    }

    private static BitmapSource LoadFile(string path) { var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(path); bmp.EndInit(); bmp.Freeze(); return bmp; }
}
