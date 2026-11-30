using System.Windows.Controls.Primitives;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Drawing;

[Page("drawing", 84, "dr.title", Icon = 0xe14d, Group = "system")]
public sealed class DrawingPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => DrawingStrings.All;
    private static readonly string[] Palette = ["#D4246F", "#3E4BD0", "#14937F", "#F2C94C", "#FF8F86", "#000000", "#FFFFFF", "#7DB8FF"];

    private string SavePath => Path.Combine(Context.Settings.Folder, "drawing.json");

    public override FrameworkElement Build()
    {
        var model = File.Exists(SavePath) && new FileInfo(SavePath).Length < 32 * 1024 * 1024 ? DrawingModel.FromJson(File.ReadAllText(SavePath)) ?? new DrawingModel(900, 520) : new DrawingModel(900, 520);
        var canvas = new DrawingCanvas(model) { Colour = Context.Settings.GetString("drawing.colour", "#D4246F"), PenWidth = Context.Settings.GetDouble("drawing.size", 4) };
        if (Enum.TryParse<PenKind>(Context.Settings.GetString("drawing.pen", "Pen"), out var savedPen)) canvas.Pen = savedPen;
        var status = FeatureUi.Status(); var toolbar = new Border { CornerRadius = Tokens.Md, Padding = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Left };
        Ui.Paint(toolbar, Border.BackgroundProperty, "S2");
        var surface = new Border { Child = canvas, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left }; Ui.Paint(surface, Border.BorderBrushProperty, "Ln");
        string mode = "tools";
        Action? Rebuild = null;
        void Save() { try { File.WriteAllText(SavePath, canvas.Model.ToJson()); } catch (IOException) { } }
        void Select(PenKind? pen) { if (pen is { } p) { canvas.Pen = p; canvas.Eraser = false; Context.Settings.Set("drawing.pen", p.ToString()); } else canvas.Eraser = true; Rebuild?.Invoke(); }
        string PenName(PenKind p) => Loc.T("dr.pen." + p);
        ToggleButton PenButton(PenKind p)
        {
            var b = new ToggleButton { Content = PenName(p), IsChecked = !canvas.Eraser && canvas.Pen == p, Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 4, 0), ToolTip = PenName(p) + " (" + Pens.Shortcuts[p] + ")" };
            System.Windows.Automation.AutomationProperties.SetName(b, PenName(p) + " (" + Pens.Shortcuts[p] + ")"); b.Click += (_, _) => Select(p); return b;
        }
        Rebuild = () =>
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            switch (mode)
            {
                case "tools":
                    foreach (var p in Pens.All) row.Children.Add(PenButton(p));
                    var er = new ToggleButton { Content = Loc.T("dr.eraser"), IsChecked = canvas.Eraser, Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 12, 0), ToolTip = Loc.T("dr.eraser") + " (E)" };
                    System.Windows.Automation.AutomationProperties.SetName(er, Loc.T("dr.eraser") + " (E)"); er.Click += (_, _) => Select(null); row.Children.Add(er);
                    row.Children.Add(Ui.Action(Loc.T("dr.colour"), () => { mode = "palette"; Rebuild!(); }, "Tonal")); row.Children.Add(Gap());
                    row.Children.Add(Ui.Action(Loc.T("dr.size"), () => { mode = "size"; Rebuild!(); }, "Tonal")); row.Children.Add(Gap());
                    row.Children.Add(Ui.Action(Loc.T("dr.undo"), () => { if (canvas.Model.Undo()) { canvas.InvalidateVisual(); Save(); } }, "Outlined")); row.Children.Add(Gap());
                    row.Children.Add(Ui.Action(Loc.T("dr.redo"), () => { if (canvas.Model.Redo()) { canvas.InvalidateVisual(); Save(); } }, "Outlined")); row.Children.Add(Gap());
                    row.Children.Add(Ui.Action(Loc.T("dr.minimise"), () => { mode = "disc"; Rebuild!(); }, "Quiet"));
                    break;
                case "palette":
                    foreach (var hex in Palette) { var h = hex; ColourModel.TryParse(h, out var c); var b = new Button { Width = 32, Height = 32, Margin = new Thickness(0, 0, 6, 0), Background = new SolidColorBrush(Color.FromRgb((byte)c.R, (byte)c.G, (byte)c.B)), ToolTip = h }; System.Windows.Automation.AutomationProperties.SetName(b, Loc.T("dr.colour") + " " + h); b.Click += (_, _) => { canvas.Colour = h; Context.Settings.Set("drawing.colour", h); mode = "tools"; Rebuild!(); }; row.Children.Add(b); }
                    var hexBox = Ui.Input(canvas.Colour, Loc.T("dr.hex")); hexBox.Width = 100; hexBox.Tag = "literal"; hexBox.TextChanged += (_, _) => { if (hexBox.IsKeyboardFocusWithin && ColourModel.TryParse(hexBox.Text, out var c)) { canvas.Colour = c.Hex(); Context.Settings.Set("drawing.colour", canvas.Colour); } };
                    row.Children.Add(hexBox); row.Children.Add(Gap()); row.Children.Add(Ui.Action(Loc.T("dr.back"), () => { mode = "tools"; Rebuild!(); }, "Quiet"));
                    break;
                case "size":
                    var pen = new Slider { Minimum = 1, Maximum = 40, Value = canvas.PenWidth, Width = 200 }; System.Windows.Automation.AutomationProperties.SetName(pen, Loc.T("dr.penSize")); pen.ValueChanged += (_, _) => { canvas.PenWidth = Math.Round(pen.Value, 1); Context.Settings.Set("drawing.size", canvas.PenWidth); };
                    var era = new Slider { Minimum = 4, Maximum = 80, Value = canvas.EraserRadius, Width = 200 }; System.Windows.Automation.AutomationProperties.SetName(era, Loc.T("dr.eraserSize")); era.ValueChanged += (_, _) => canvas.EraserRadius = era.Value;
                    row.Children.Add(Ui.Muted(Loc.T("dr.penSize"))); row.Children.Add(pen); row.Children.Add(Gap()); row.Children.Add(Ui.Muted(Loc.T("dr.eraserSize"))); row.Children.Add(era); row.Children.Add(Gap()); row.Children.Add(Ui.Action(Loc.T("dr.back"), () => { mode = "tools"; Rebuild!(); }, "Quiet"));
                    break;
                default:
                    var disc = new Button { Width = 44, Height = 44, Content = canvas.Eraser ? "E" : Pens.Shortcuts[canvas.Pen].ToString(), Style = (Style)Application.Current.FindResource("Filled"), ToolTip = Loc.T("dr.expand") };
                    System.Windows.Automation.AutomationProperties.SetName(disc, Loc.T("dr.expand") + ": " + (canvas.Eraser ? Loc.T("dr.eraser") : PenName(canvas.Pen))); disc.Click += (_, _) => { mode = "tools"; Rebuild!(); }; row.Children.Add(disc);
                    break;
            }
            toolbar.Child = row; if (!Motion.Reduced) Motion.Enter(row, "tab-change");
        };
        Rebuild();
        canvas.Changed += Save;
        // shortcuts and the right-click menu
        void Shortcut(Key key, ModifierKeys mods)
        {
            if (mods == ModifierKeys.Control && key == Key.Z) { if (canvas.Model.Undo()) { canvas.InvalidateVisual(); Save(); } return; }
            if (mods == ModifierKeys.Control && key == Key.Y) { if (canvas.Model.Redo()) { canvas.InvalidateVisual(); Save(); } return; }
            if (mods != ModifierKeys.None) return;
            foreach (var (p, ch) in Pens.Shortcuts) if (key.ToString() == ch.ToString()) { Select(p); return; }
            if (key == Key.E) Select(null);
        }
        canvas.KeyDown += (_, e) => Shortcut(e.Key, Keyboard.Modifiers);
        var menu = new ContextMenu();
        foreach (var p in Pens.All) { var pk = p; var mi = new MenuItem { Header = PenName(pk), InputGestureText = Pens.Shortcuts[pk].ToString() }; mi.Click += (_, _) => Select(pk); menu.Items.Add(mi); }
        var emi = new MenuItem { Header = Loc.T("dr.eraser"), InputGestureText = "E" }; emi.Click += (_, _) => Select(null); menu.Items.Add(emi);
        canvas.ContextMenu = menu;

        var clear = Ui.Action(Loc.T("dr.clear"), async () =>
        {
            if (canvas.Model.Strokes.Count == 0) return;
            var ok = await SuperConfirmation.ShowAsync(Context, new SuperRequest(Loc.T("dr.clearTitle"), Loc.T("dr.clearWarn"), [(Loc.T("dr.strokes"), canvas.Model.Strokes.Count.ToString())], () => { canvas.Model.Clear(); canvas.InvalidateVisual(); Save(); return Task.CompletedTask; }));
            status.Text = ok ? Loc.T("dr.cleared") : Loc.T("dr.kept");
        }, "Quiet");
        var open = Ui.Action(Loc.T("dr.open"), () =>
        {
            var f = FeatureUi.PickOpen("Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*"); if (f is null) return;
            try
            {
                var info = new FileInfo(f); if (info.Length > 32 * 1024 * 1024) { status.Text = Loc.T("dr.tooBig"); return; }
                var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(f); bmp.DecodePixelWidth = 1400; bmp.EndInit(); bmp.Freeze();
                var width = Math.Min(bmp.PixelWidth, 1400.0); var height = width * bmp.PixelHeight / bmp.PixelWidth;
                var fresh = new DrawingModel(width, height); canvas.Background = bmp; canvas.Replace(fresh); Save(); status.Text = Loc.T("dr.pictureOpen");
            }
            catch (Exception e) when (e is NotSupportedException or IOException or InvalidOperationException or FileFormatException) { status.Text = Loc.T("dr.badImage"); }
        }, "Outlined");
        var svg = Ui.Action(Loc.T("dr.svg"), () => { var f = FeatureUi.PickSave("drawing.svg", "SVG|*.svg"); if (f is not null) File.WriteAllText(f, canvas.Model.ToSvg()); }, "Outlined");
        var png = new List<UIElement>();
        foreach (var scale in new[] { 1, 2, 3 }) { var sc = scale; png.Add(Ui.Action(Loc.T("dr.png", sc), () => { var f = FeatureUi.PickSave("drawing@" + sc + "x.png", "PNG|*.png"); if (f is not null) File.WriteAllBytes(f, canvas.ToPng(sc)); }, "Outlined")); }
        var body = new StackPanel { Children = { Ui.Muted(Loc.T("dr.local")), toolbar, new Border { Height = 8 }, surface, FeatureUi.Buttons([open, svg, .. png, clear]), status } };
        return Ui.PageFrame(Loc.T("dr.title"), Loc.T("dr.help"), body);
    }

    private static FrameworkElement Gap() => new Border { Width = 6 };
}
