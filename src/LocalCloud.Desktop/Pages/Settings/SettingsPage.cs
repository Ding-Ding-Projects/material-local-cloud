using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Pages.Preferences;

[Page("settings", 90, "set.title", Icon = 0xe8b8, Group = "customise")]
public sealed class SettingsPage : PageBase
{
    /// <summary>Language names are shown in their own language and are never reworded.</summary>
    private static FrameworkElement LiteralChoices(FrameworkElement choices) { choices.Tag = "literal"; return choices; }

    public override IReadOnlyDictionary<string, Str> Strings => SettingsStrings.All;

    private FrameworkElement Section(string titleKey, params UIElement[] rows)
    {
        var col = Ui.Column(10, rows);
        var card = Ui.Card(Ui.Column(12, Ui.Heading(Loc.T(titleKey)), col));
        card.Margin = new Thickness(0, 0, 0, 16);
        return card;
    }

    private UIElement Field(string labelKey, FrameworkElement control)
    {
        var l = Ui.Muted(Loc.T(labelKey)); l.Margin = new Thickness(0, 0, 0, 4);
        return new StackPanel { Children = { l, control } };
    }

    public override FrameworkElement Build()
    {
        var s = Context.Settings;
        var page = new StackPanel();

        page.Children.Add(Section("set.language",
            Field("set.lang", LiteralChoices(Ui.Segments([("en", "English"), ("yue", "廣東話"), ("both", "English + 廣東話")], s.GetString("lang", "en"), v => s.Set("lang", v), Loc.T("set.lang")))),
            Field("set.funny", Ui.Segments([("0", Loc.T("set.funny0")), ("1", Loc.T("set.funny1")), ("2", Loc.T("set.funny2")), ("3", Loc.T("set.funny3"))], s.GetInt("funny", 0).ToString(), v => s.Set("funny", int.Parse(v)), Loc.T("set.funny"))),
            Ui.Switch(Loc.T("set.emoji"), s.GetBool("emoji", true), v => s.Set("emoji", v))));

        var accent = Ui.Input(s.GetString("accent", Tokens.DefaultAccent), Loc.T("set.accent"), Loc.T("set.accentHint"));
        accent.Width = 140; accent.HorizontalAlignment = HorizontalAlignment.Left; accent.FontFamily = Tokens.Mono; accent.Tag = "literal";
        var accentError = Ui.Text("", Tokens.Type.Caption, "Bad");
        accent.TextChanged += (_, _) =>
        {
            var ok = Tokens.TryParse(accent.Text, out _) && accent.Text.StartsWith('#');
            accentError.Text = ok ? "" : Loc.T("set.accentBad");
            if (ok) s.Set("accent", accent.Text);
        };
        var swatches = new WrapPanel();
        foreach (var hex in Tokens.AccentPresets)
        {
            var h = hex;
            var b = new Button { Width = 36, Height = 36, Margin = new Thickness(0, 0, 8, 8), Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(0) };
            b.Content = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = new System.Windows.Media.SolidColorBrush(Tokens.Parse(hex)) };
            System.Windows.Automation.AutomationProperties.SetName(b, Loc.T("set.accent") + " " + hex);
            b.Click += (_, _) => { accent.Text = h; };
            swatches.Children.Add(b);
        }
        page.Children.Add(Section("set.appearance",
            Field("set.theme", Ui.Segments([("light", Loc.T("set.themeLight")), ("dark", Loc.T("set.themeDark")), ("system", Loc.T("set.themeSystem"))], s.GetString("theme", "light"), v => s.Set("theme", v), Loc.T("set.theme"))),
            Field("set.accent", swatches), accent, accentError,
            Ui.Switch(Loc.T("set.contrast"), s.GetBool("contrast", false), v => s.Set("contrast", v))));

        var kinds = new StackPanel();
        foreach (var k in Motion.All)
        {
            var kind = k;
            var name = Ui.Text(Loc.T("motion." + k.Id), Tokens.Type.Body, "Tx", wrap: false); name.Width = 150;
            var on = Ui.Switch(Loc.T("set.motionOn"), k.On, v => { kind.On = v; s.Set("motion.kind." + kind.Id + ".on", v); });
            var dur = Ui.Input(k.DurationMs.ToString(), Loc.T("motion." + k.Id) + " " + Loc.T("set.duration")); dur.Width = 108; dur.Tag = "literal";
            dur.TextChanged += (_, _) => { if (int.TryParse(dur.Text, out var ms) && ms is >= 0 and <= 5000) { kind.DurationMs = ms; s.Set("motion.kind." + kind.Id + ".ms", ms); } };
            var easing = Ui.Segments([("standard", "standard"), ("emphasized", "emphasized"), ("spring", "spring"), ("linear", "linear")], k.Easing, v => { kind.Easing = v; s.Set("motion.kind." + kind.Id + ".ease", v); }, Loc.T("motion." + k.Id));
            kinds.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 0, 8), Children = { Ui.Row(name, on, new Border { Width = 12 }, dur), easing } });
        }
        page.Children.Add(Section("set.motion",
            Ui.Switch(Loc.T("set.motionMaster"), s.GetBool("motion.master", true), v => s.Set("motion.master", v)),
            Ui.Switch(Loc.T("set.reduced"), s.GetBool("motion.reduced", false), v => s.Set("motion.reduced", v)),
            Field("set.speed", Ui.Segments([("0.5", "0.5x"), ("1", "1x"), ("1.5", "1.5x"), ("2", "2x")], s.GetDouble("motion.speed", 1).ToString(System.Globalization.CultureInfo.InvariantCulture), v => s.Set("motion.speed", double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)), Loc.T("set.speed"))),
            Ui.Text(Loc.T("set.motionNote"), Tokens.Type.Label, "Mut"), kinds));

        var wordingState = Ui.Text(Wording.Loaded ? Loc.T("set.wordingOn", Wording.Count) : Loc.T("set.wordingOff"), Tokens.Type.Body, "Dim");
        page.Children.Add(Section("set.wording",
            Ui.Text(Loc.T("set.wordingHelp"), Tokens.Type.Label, "Mut"), wordingState,
            Ui.Row(Ui.Action(Loc.T("set.wordingUpload"), () =>
            {
                var dialog = new OpenFileDialog { Filter = "JSON|*.json", CheckFileExists = true };
                if (dialog.ShowDialog() != true) return;
                byte[]? bytes = null;
                try { var f = new FileInfo(dialog.FileName); if (f.Length <= Wording.MaxBytes) bytes = File.ReadAllBytes(dialog.FileName); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                Context.ApplyWording?.Invoke(bytes);
            }, "Tonal", 0xf09b), new Border { Width = 8 }, Ui.Action(Loc.T("set.wordingClear"), () => Context.ClearWording?.Invoke(), "Quiet")),
            Ui.Switch(Loc.T("set.school"), s.GetBool("school", false), v => s.Set("school", v))));

        page.Children.Add(Section("set.feedback",
            Ui.Switch(Loc.T("set.sounds"), s.GetBool("sounds", true), v => s.Set("sounds", v)),
            Ui.Action(Loc.T("set.reset"), () => { s.Reset(); Context.Notify(Loc.T("set.resetDone"), "good"); }, "Tonal", 0xf053)));

        foreach (var section in FeatureHost.Current?.SettingsSections ?? [])
        {
            var card = Ui.Card(Ui.Column(12, Ui.Heading(Loc.T(section.TitleKey)), section.Build(Context)));
            card.Margin = new Thickness(0, 0, 0, 16);
            page.Children.Add(card);
        }

        return Ui.PageFrame(Loc.T("set.title"), Loc.T("set.help"), page);
    }
}
