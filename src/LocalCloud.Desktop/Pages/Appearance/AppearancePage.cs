using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Appearance;

[Page("appearance", 82, "ap.title", Icon = 0xe40a, Group = "customise")]
public sealed class AppearancePage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => AppearanceStrings.All;

    /// <summary>Puts every override into the application resources over the theme the shell applied.</summary>
    public static void ApplyOverrides(AppearanceModel model)
    {
        var res = Application.Current.Resources;
        foreach (var (name, hex) in model.Overrides)
        {
            if (!ColourModel.TryParse(hex, out var c)) continue;
            var color = Color.FromArgb((byte)Math.Round(c.A * 255), (byte)c.R, (byte)c.G, (byte)c.B);
            var brush = new SolidColorBrush(color); brush.Freeze(); res[name] = brush; res[name + "Color"] = color;
        }
    }

    private static Rgba Theme(string name) => Application.Current.Resources[name + "Color"] is Color c ? new Rgba(c.R, c.G, c.B, c.A / 255.0) : new Rgba(0, 0, 0);

    public override FrameworkElement Build()
    {
        var s = Context.Settings; var model = AppearanceModel.FromSettings(s);
        void RestoreTheme() { Tokens.Apply(Application.Current.Resources, s.GetString("theme", "light"), s.GetString("accent", Tokens.DefaultAccent), s.GetBool("contrast", false)); ApplyOverrides(model); }
        ApplyOverrides(model);
        var report = new StackPanel(); var rows = new StackPanel(); var status = FeatureUi.Status();
        void Report()
        {
            report.Children.Clear();
            foreach (var p in model.Report(Theme))
            {
                var t = Ui.Text((p.Passes ? Loc.T("ap.pass") : Loc.T("ap.fail")) + "  " + p.Foreground + " / " + p.Background + "  " + p.Ratio.ToString("0.00", CultureInfo.InvariantCulture) + ":1 (" + p.Required.ToString("0.#", CultureInfo.InvariantCulture) + ")", Tokens.Type.Label, p.Passes ? "Good" : "Bad", mono: true);
                t.Tag = "literal"; report.Children.Add(t);
            }
        }
        void Save() { model.SaveTo(s); Report(); }
        void BuildRows()
        {
            rows.Children.Clear();
            foreach (var element in AppearanceModel.Elements)
            {
                var name = element; var cur = model.Effective(name, Theme);
                var swatch = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = new SolidColorBrush(Color.FromArgb((byte)(cur.A * 255), (byte)cur.R, (byte)cur.G, (byte)cur.B)), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 8, 0) };
                Ui.Paint(swatch, Border.BorderBrushProperty, "Ln"); AutomationProperties.SetName(swatch, Loc.T("ap.el." + name));
                var label = Ui.Text(Loc.T("ap.el." + name), Tokens.Type.Body, "Tx", wrap: false); label.Width = 200;
                var input = Ui.Input(model.Overrides.TryGetValue(name, out var o) ? o : cur.Hex(), Loc.T("ap.el." + name)); input.Width = 120; input.Tag = "literal"; input.FontFamily = Tokens.Mono;
                input.TextChanged += (_, _) =>
                {
                    if (!input.IsKeyboardFocusWithin) return;
                    if (model.TrySet(name, input.Text)) { ApplyOverrides(model); var c = model.Effective(name, Theme); swatch.Background = new SolidColorBrush(Color.FromRgb((byte)c.R, (byte)c.G, (byte)c.B)); status.Text = ""; Save(); } else status.Text = Loc.T("ap.bad");
                };
                var reset = Ui.Action(Loc.T("ap.reset"), () => { model.Reset(name); Save(); RestoreTheme(); BuildRows(); Report(); }, "Quiet", name: Loc.T("ap.reset") + " " + Loc.T("ap.el." + name));
                rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4), Children = { swatch, label, input, reset } });
            }
        }
        BuildRows(); Report();
        var theme = Ui.Segments([("light", Loc.T("ap.light")), ("dark", Loc.T("ap.dark")), ("system", Loc.T("ap.system"))], s.GetString("theme", "light"), v => { s.Set("theme", v); Context.Rebuild?.Invoke(); }, Loc.T("ap.theme"));
        var accent = Ui.Input(s.GetString("accent", Tokens.DefaultAccent), Loc.T("ap.accent")); accent.Width = 140; accent.Tag = "literal"; accent.FontFamily = Tokens.Mono; accent.HorizontalAlignment = HorizontalAlignment.Left;
        accent.TextChanged += (_, _) => { if (accent.IsKeyboardFocusWithin && Tokens.TryParse(accent.Text, out _) && accent.Text.StartsWith('#')) { s.Set("accent", accent.Text); RestoreTheme(); BuildRows(); Report(); } };
        var contrast = Ui.Switch(Loc.T("ap.highContrast"), s.GetBool("contrast", false), v => { s.Set("contrast", v); Context.Rebuild?.Invoke(); });
        var density = Ui.Segments(AppearanceModel.Densities.Select(d => (d, Loc.T("ap.density." + d))).ToList(), model.Density, v => { model.Density = v; Save(); }, Loc.T("ap.densityLabel"));
        var sans = Ui.Input(model.SansFont, Loc.T("ap.sans")); sans.Tag = "literal"; sans.Width = 260; sans.HorizontalAlignment = HorizontalAlignment.Left;
        var mono = Ui.Input(model.MonoFont, Loc.T("ap.mono")); mono.Tag = "literal"; mono.Width = 260; mono.HorizontalAlignment = HorizontalAlignment.Left;
        void Fonts() { if (AppearanceModel.ValidFontName(sans.Text) && AppearanceModel.ValidFontName(mono.Text)) { model.SansFont = sans.Text; model.MonoFont = mono.Text; Save(); status.Text = ""; } else status.Text = Loc.T("ap.badFont"); }
        sans.TextChanged += (_, _) => Fonts(); mono.TextChanged += (_, _) => Fonts();
        var export = Ui.Action(Loc.T("ap.export"), () => { var f = FeatureUi.PickSave("appearance.json", "JSON|*.json"); if (f is not null) File.WriteAllText(f, model.ToJson()); }, "Outlined");
        var import = Ui.Action(Loc.T("ap.import"), () =>
        {
            var f = FeatureUi.PickOpen("JSON|*.json"); if (f is null) return;
            var reason = model.Import(File.ReadAllText(f));
            if (reason is null) { Save(); RestoreTheme(); BuildRows(); Report(); status.Text = Loc.T("ap.imported"); } else status.Text = Loc.T("ap.refused", reason);
        }, "Outlined");
        var resetAll = Ui.Action(Loc.T("ap.resetAll"), () => { model.ResetAll(); Save(); RestoreTheme(); Context.Rebuild?.Invoke(); }, "Quiet");
        var body = new StackPanel
        {
            Children =
            {
                Ui.Heading(Loc.T("ap.base")), FeatureUi.Field(Loc.T("ap.theme"), theme), FeatureUi.Field(Loc.T("ap.accent"), accent), contrast, FeatureUi.Field(Loc.T("ap.densityLabel"), density),
                Ui.Heading(Loc.T("ap.fonts")), Ui.Muted(Loc.T("ap.fontsNote")), sans, mono,
                Ui.Heading(Loc.T("ap.elements")), Ui.Muted(Loc.T("ap.elementsHelp")), rows, status, FeatureUi.Buttons(export, import, resetAll),
                Ui.Heading(Loc.T("ap.contrast")), report,
            },
        };
        return Ui.PageFrame(Loc.T("ap.title"), Loc.T("ap.help"), body);
    }
}
