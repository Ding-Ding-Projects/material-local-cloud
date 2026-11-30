using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Colour;

[Page("colour", 71, "col.title", Icon = 0xe40a, Group = "tools")]
public sealed class ColourPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => ColourStrings.All;
    private const string SavedKey = "colour.saved";
    private Rgba _colour = new(62, 75, 208);
    private bool _busy;
    private TextBox _input = null!;
    private readonly Slider[] _sliders = new Slider[4];
    private Border _swatch = null!;
    private StackPanel _translate = null!, _contrast = null!, _palette = null!, _saved = null!;
    private TextBox _background = null!;
    private TextBlock _status = null!;
    private ComboBox _kind = null!;

    private static SolidColorBrush Brush(Rgba c) => new(Color.FromArgb((byte)Math.Round(c.A * 255), (byte)Math.Round(c.R), (byte)Math.Round(c.G), (byte)Math.Round(c.B)));

    public override FrameworkElement Build()
    {
        _input = Ui.Input(_colour.Hex(), Loc.T("col.input"), Loc.T("col.inputHint")); _input.Tag = "literal"; _input.FontFamily = Tokens.Mono; _input.Width = 320; _input.HorizontalAlignment = HorizontalAlignment.Left;
        _status = FeatureUi.Status();
        _swatch = new Border { Height = 90, CornerRadius = Tokens.Md, BorderThickness = new Thickness(1) }; Ui.Paint(_swatch, Border.BorderBrushProperty, "Ln");
        AutomationProperties.SetName(_swatch, Loc.T("col.swatch"));
        var rows = new StackPanel();
        string[] names = ["col.red", "col.green", "col.blue", "col.alpha"];
        for (var i = 0; i < 4; i++)
        {
            var index = i;
            var s = new Slider { Minimum = 0, Maximum = i == 3 ? 100 : 255, Width = 280, Value = 0, VerticalAlignment = VerticalAlignment.Center, IsSnapToTickEnabled = false };
            AutomationProperties.SetName(s, Loc.T(names[i]));
            s.ValueChanged += (_, _) => { if (_busy) return; SetFromSliders(); };
            _sliders[index] = s;
            var label = Ui.Text(Loc.T(names[i]), Tokens.Type.Label, "Mut", wrap: false); label.Width = 70;
            rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4), Children = { label, s } });
        }
        _translate = new StackPanel(); _contrast = new StackPanel(); _palette = new StackPanel(); _saved = new StackPanel();
        _background = Ui.Input("#FFFFFF", Loc.T("col.background")); _background.Tag = "literal"; _background.FontFamily = Tokens.Mono; _background.Width = 200; _background.HorizontalAlignment = HorizontalAlignment.Left;
        _background.TextChanged += (_, _) => RefreshContrast();
        _kind = FeatureUi.Combo(Loc.T("col.paletteKind"), ColourModel.PaletteKinds, "analogous"); _kind.SelectionChanged += (_, _) => RefreshPalette();
        _input.TextChanged += (_, _) => { if (_busy) return; if (ColourModel.TryParse(_input.Text, out var c)) { _colour = c; _status.Text = ""; Sync(false); } else _status.Text = Loc.T("col.bad"); };
        var pick = Ui.Action(Loc.T("col.save"), () => { var list = Context.Settings.GetList(SavedKey).ToList(); var hex = _colour.Hex(true); if (!list.Contains(hex)) list.Insert(0, hex); Context.Settings.Set(SavedKey, list); RefreshSaved(); }, "Tonal");
        var fix = Ui.Action(Loc.T("col.fix"), () => { if (ColourModel.TryParse(_background.Text, out var back)) { _colour = ColourModel.AdjustForContrast(_colour, back); Sync(true); } }, "Outlined");
        var body = new StackPanel
        {
            Children =
            {
                FeatureUi.Field(Loc.T("col.input"), _input), _status, _swatch, new Border { Height = 8 }, rows, FeatureUi.Buttons(pick),
                Ui.Heading(Loc.T("col.translate")), _translate,
                Ui.Heading(Loc.T("col.contrast")), FeatureUi.Buttons(_background, fix), _contrast,
                Ui.Heading(Loc.T("col.palette")), _kind, _palette,
                Ui.Heading(Loc.T("col.saved")), _saved,
            },
        };
        Sync(true); RefreshSaved();
        return Ui.PageFrame(Loc.T("col.title"), Loc.T("col.help"), body);
    }

    /// <summary>Black or white, whichever reads better on the swatch colour.</summary>
    private static System.Windows.Media.Brush Readable(Rgba c)
    {
        var back = System.Windows.Media.Color.FromRgb((byte)c.R, (byte)c.G, (byte)c.B);
        return Tokens.Contrast(back, System.Windows.Media.Colors.Black) >= Tokens.Contrast(back, System.Windows.Media.Colors.White) ? System.Windows.Media.Brushes.Black : System.Windows.Media.Brushes.White;
    }

    private void SetFromSliders() { _colour = new Rgba(_sliders[0].Value, _sliders[1].Value, _sliders[2].Value, _sliders[3].Value / 100).Clamp(); Sync(true); }

    private void Sync(bool updateInput)
    {
        _busy = true;
        _swatch.Background = Brush(_colour);
        if (updateInput) _input.Text = _colour.Hex();
        _sliders[0].Value = _colour.R; _sliders[1].Value = _colour.G; _sliders[2].Value = _colour.B; _sliders[3].Value = _colour.A * 100;
        _busy = false;
        _translate.Children.Clear();
        foreach (var (format, text) in ColourModel.Translate(_colour))
        {
            var t = text; var f = format;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 2) }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var value = Ui.Text(t, Tokens.Type.Body, "Tx", mono: true); value.Tag = "literal";
            var copy = Ui.IconButton(0xe14d, Loc.T("col.copy") + " " + f, () => Ui.CopyToClipboard(t)); copy.Tag = "literal-name";
            Grid.SetColumn(value, 1); Grid.SetColumn(copy, 2); var formatLabel = Ui.Muted(f); formatLabel.Tag = "literal"; row.Children.Add(formatLabel); row.Children.Add(value); row.Children.Add(copy); _translate.Children.Add(row);
        }
        RefreshContrast(); RefreshPalette();
    }

    private void RefreshContrast()
    {
        if (_contrast is null) return; _contrast.Children.Clear();
        if (!ColourModel.TryParse(_background.Text, out var back)) { _contrast.Children.Add(Ui.Muted(Loc.T("col.bad"))); return; }
        var v = ColourModel.Verdict(_colour, back);
        var sample = new Border { Background = Brush(back), CornerRadius = Tokens.Sm, Padding = new Thickness(16, 10, 16, 10), Child = new TextBlock { Text = Loc.T("col.sample"), Foreground = Brush(_colour), FontSize = 16, Tag = "literal" } };
        string Mark(bool ok) => ok ? Loc.T("col.pass") : Loc.T("col.fail");
        _contrast.Children.Add(sample);
        _contrast.Children.Add(Ui.Text(Loc.T("col.ratio", v.Ratio.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)) + "  |  AA " + Mark(v.AaNormal) + "  |  AA " + Loc.T("col.large") + " " + Mark(v.AaLarge) + "  |  AAA " + Mark(v.AaaNormal) + "  |  AAA " + Loc.T("col.large") + " " + Mark(v.AaaLarge) + "  |  UI " + Mark(v.Ui)));
    }

    private void RefreshPalette()
    {
        if (_palette is null) return; _palette.Children.Clear();
        var row = new WrapPanel();
        foreach (var c in ColourModel.Palette(_colour, (string)_kind.SelectedItem))
        {
            var colour = c; var hex = c.Hex();
            var b = new Button { Width = 80, Height = 48, Margin = new Thickness(0, 0, 8, 8), Background = Brush(c), ToolTip = hex, Content = new TextBlock { Text = hex, FontSize = 10, FontFamily = Tokens.Mono, Foreground = Readable(c), Background = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), Tag = "literal" } };
            AutomationProperties.SetName(b, Loc.T("col.use") + " " + hex);
            b.Click += (_, _) => { _colour = colour; Sync(true); };
            row.Children.Add(b);
        }
        _palette.Children.Add(row);
    }

    private void RefreshSaved()
    {
        _saved.Children.Clear();
        var list = Context.Settings.GetList(SavedKey);
        if (list.Count == 0) { _saved.Children.Add(Ui.Muted(Loc.T("col.none"))); return; }
        var row = new WrapPanel();
        foreach (var hex in list)
        {
            var h = hex; if (!ColourModel.TryParse(h, out var c)) continue;
            var b = new Button { Width = 90, Height = 40, Margin = new Thickness(0, 0, 8, 8), Background = Brush(c), ToolTip = h, Content = new TextBlock { Text = h, FontSize = 10, FontFamily = Tokens.Mono, Foreground = Readable(c), Background = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255)), Tag = "literal" } };
            AutomationProperties.SetName(b, Loc.T("col.use") + " " + h);
            b.Click += (_, _) => { _colour = c; Sync(true); };
            b.ContextMenu = new ContextMenu { Items = { MenuItem(Loc.T("col.remove"), () => { Context.Settings.Set(SavedKey, Context.Settings.GetList(SavedKey).Where(x => x != h).ToList()); RefreshSaved(); }) } };
            row.Children.Add(b);
        }
        _saved.Children.Add(row);
        _saved.Children.Add(Ui.Muted(Loc.T("col.removeHint")));
    }

    private static MenuItem MenuItem(string header, Action click) { var m = new MenuItem { Header = header }; m.Click += (_, _) => click(); return m; }
}
