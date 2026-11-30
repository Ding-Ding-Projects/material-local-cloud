using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>The command palette: every page, setting, command and service in one fuzzy list, with shortcuts that really run.</summary>
[FeatureAttach(20)]
public static class PaletteFeature
{
    public const string OpenShortcut = "Ctrl+Shift+P";
    private static PageContext? _ctx;

    public static void Attach(PageContext context)
    {
        _ctx = context;
        var s = context.Settings;
        PaletteRegistry.Add("palette.open", "palette.open", "palette.group.command", 0xef7a, () => Show(context), OpenShortcut);
        PaletteRegistry.Add("cmd.theme", "palette.theme", "palette.group.command", 0xe51c, () => { s.Set("theme", Tokens.IsDark ? "light" : "dark"); }, "Ctrl+Alt+T");
        PaletteRegistry.Add("cmd.language", "palette.language", "palette.group.command", 0xe8e2, () => s.Set("lang", s.GetString("lang", "en") switch { "en" => "yue", "yue" => "both", _ => "en" }), "Ctrl+Alt+L");
        PaletteRegistry.Add("cmd.motion", "palette.motion", "palette.group.command", 0xea0b, () => s.Set("motion.reduced", !s.GetBool("motion.reduced", false)));
        PaletteRegistry.Add("cmd.toasts", "palette.toasts", "palette.group.command", 0xe7f6, () => s.Set("notif.toasts", !s.GetBool("notif.toasts", true)));
        PaletteRegistry.Add("cmd.markread", "notif.markAll", "palette.group.command", 0xe877, () => NotificationHub.MarkRead());
        PaletteRegistry.AddSetting(context, "notif.toasts", "notif.toasts", "notifications");
        PaletteRegistry.AddSetting(context, "notif.quiet", "notif.quiet", "notifications");
        PaletteRegistry.AddSetting(context, "notif.seconds", "notif.seconds", "notifications");
        PaletteRegistry.AddSetting(context, "language", "set.lang", "settings");
        PaletteRegistry.AddSetting(context, "theme", "set.theme", "settings");
        PaletteRegistry.AddSetting(context, "accent", "set.accent", "settings");
        PaletteRegistry.AddSetting(context, "motion", "set.motion", "settings");
        FeatureRuntime.OnKey(e =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.None) return false;
            var mods = Keyboard.Modifiers;
            if (Keyboard.FocusedElement is TextBox && mods == ModifierKeys.Control && key is Key.C or Key.V or Key.X or Key.A or Key.Z) return false;
            foreach (var entry in PaletteRegistry.All(context))
            {
                var text = PaletteRegistry.ShortcutOf(entry, s);
                if (text.Length > 0 && Gesture.TryParse(text, out var m, out var k) && m == mods && k == key) { Run(context, entry); return true; }
            }
            return false;
        });
    }

    private static void Run(PageContext ctx, PaletteEntry entry)
    {
        var recents = ctx.Settings.GetList("palette.recents").Where(x => x != entry.Id).Prepend(entry.Id).Take(8).ToList();
        ctx.Settings.Set("palette.recents", recents);
        entry.Run();
    }

    public static void Show(PageContext ctx)
    {
        var s = ctx.Settings;
        var all = PaletteRegistry.All(ctx);
        var recents = s.GetList("palette.recents");
        var search = new SearchBox(Loc.T("palette.title"), Loc.T("palette.placeholder"));
        var results = new StackPanel();
        var shown = new List<PaletteEntry>();
        var selected = 0;
        var limit = Math.Clamp(s.GetInt("palette.limit", 14), 5, 40);
        void Render()
        {
            results.Children.Clear(); shown.Clear();
            if (search.IsRegex) shown.AddRange(all.Where(e => search.Matches(e.Title) || search.Matches(e.Group)).Take(limit));
            else shown.AddRange(PaletteRegistry.Rank(all, search.Text, recents, limit));
            selected = Math.Clamp(selected, 0, Math.Max(0, shown.Count - 1));
            if (shown.Count == 0) results.Children.Add(new Border { Padding = new Thickness(12), Child = Ui.Muted(Loc.T("palette.empty")) });
            for (var i = 0; i < shown.Count; i++)
            {
                var entry = shown[i];
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(Ui.Icon(entry.Icon, 20));
                var title = Ui.Text(entry.Title, Tokens.Type.Body, "Tx", wrap: false); title.Margin = new Thickness(12, 0, 8, 0); Grid.SetColumn(title, 1); row.Children.Add(title);
                var shortcut = PaletteRegistry.ShortcutOf(entry, s);
                var trail = Ui.Row(Ui.Muted(entry.Group));
                if (shortcut.Length > 0) { var k = Ui.Pill(shortcut, "S3", "Mut"); k.Tag = "literal"; k.Margin = new Thickness(8, 0, 0, 0); trail.Children.Add(k); }
                Grid.SetColumn(trail, 2); row.Children.Add(trail);
                var b = new ToggleButton { Content = row, Style = (Style)Application.Current.FindResource("Choice"), IsChecked = i == selected, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 1, 0, 1) };
                AutomationProperties.SetName(b, entry.Title + ", " + entry.Group + (shortcut.Length > 0 ? ", " + shortcut : ""));
                b.Click += (_, _) => { ctx.HideDialog(); Run(ctx, entry); };
                results.Children.Add(b);
            }
        }
        search.Changed += () => { selected = 0; Render(); };
        search.Box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down) { selected++; Render(); e.Handled = true; }
            else if (e.Key == Key.Up) { selected--; Render(); e.Handled = true; }
            else if (e.Key == Key.Enter && shown.Count > 0) { var c = shown[selected]; ctx.HideDialog(); Run(ctx, c); e.Handled = true; }
        };
        Render();
        var head = Ui.Heading(Loc.T("palette.title")); head.Margin = new Thickness(4, 0, 0, 10);
        var hint = Ui.Muted(Loc.T("palette.hint")); hint.Margin = new Thickness(4, 8, 0, 0);
        var card = Ui.Card(new StackPanel { Children = { head, search, new Border { Height = 8 }, Ui.Scroll(results), hint } }, "S2", 20);
        card.Width = 600; card.MaxHeight = 600; card.CornerRadius = Tokens.Lg;
        ctx.ShowDialog(card);
        search.Box.Focus();
    }

    public static void Open() { if (_ctx is not null) Show(_ctx); }
}
