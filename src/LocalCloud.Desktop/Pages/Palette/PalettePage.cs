using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Palette;

[Page("palette", 210, "palette.page", Icon = 0xef7a, Group = "customise")]
public sealed class PalettePage : PageBase
{
    /// <summary>A label that carries a key chord: the chord is a technical name and is never reworded.</summary>
    private static T Literal<T>(T element) where T : FrameworkElement { element.Tag = "literal"; return element; }

    public override IReadOnlyDictionary<string, Str> Strings => PaletteStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var all = PaletteRegistry.All(Context);
        var list = new StackPanel();
        var search = new SearchBox(Loc.T("palette.search"), Loc.T("palette.search"));

        void Render()
        {
            list.Children.Clear();
            foreach (var e in all.Where(e => e.Id.StartsWith("cmd.") || e.Id.StartsWith("palette.") || PaletteRegistry.ShortcutOf(e, s).Length > 0).Where(e => search.Matches(e.Title)))
            {
                var entry = e;
                var title = Ui.Text(entry.Title, Tokens.Type.Body, "Tx"); title.Margin = new Thickness(0, 0, 12, 0);
                var box = Ui.Input(PaletteRegistry.ShortcutOf(entry, s), Loc.T("palette.shortcuts") + ": " + entry.Title); box.Width = 180; box.FontFamily = Tokens.Mono; box.Tag = "literal";
                var msg = Ui.Text("", Tokens.Type.Caption, "Bad");
                box.LostFocus += (_, _) =>
                {
                    var text = box.Text.Trim();
                    if (text.Length == 0) { s.Set("palette.key." + entry.Id, ""); msg.Text = ""; return; }
                    if (!Gesture.TryParse(text, out _, out _)) { msg.Text = Loc.T("palette.keyBad"); return; }
                    var conflict = PaletteRegistry.Conflict(all, s, entry.Id, text);
                    if (conflict is not null) { msg.Text = Loc.T("palette.keyConflict", conflict); return; }
                    s.Set("palette.key." + entry.Id, Gesture.Normalize(text)); msg.Text = Loc.T("palette.keySaved");
                };
                var row = new DockPanel(); DockPanel.SetDock(box, Dock.Right); row.Children.Add(box); row.Children.Add(title);
                list.Children.Add(new StackPanel { Margin = new Thickness(0, 4, 0, 4), Children = { row, msg } });
            }
        }
        search.Changed += Render; Render();

        var limit = Ui.Input(Math.Clamp(s.GetInt("palette.limit", 14), 5, 40).ToString(), Loc.T("palette.limit")); limit.Width = 80; limit.HorizontalAlignment = HorizontalAlignment.Left; limit.Tag = "literal";
        limit.TextChanged += (_, _) => { if (int.TryParse(limit.Text, out var n) && n is >= 5 and <= 40) s.Set("palette.limit", n); };
        var recents = s.GetList("palette.recents");
        var recentText = recents.Count == 0 ? Loc.T("palette.noRecents") : string.Join(", ", recents.Select(id => all.FirstOrDefault(e => e.Id == id)?.Title ?? id));

        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("palette.title"), Literal(Ui.Action(Loc.T("palette.open.now") + " (" + PaletteFeature.OpenShortcut + ")", PaletteFeature.Open, "Filled", 0xef7a)),
                SettingKit.Setting("palette.limit", "palette.limit.help", limit),
                Ui.Muted(Loc.T("palette.recents") + ": " + recentText)),
            SettingKit.Section(Loc.T("palette.shortcuts"), Ui.Muted(Loc.T("palette.shortcuts.help")), search, list,
                SettingKit.Reset("palette.resetKeys", () =>
                {
                    foreach (var e in all) s.Remove("palette.key." + e.Id);
                    s.Remove("palette.recents"); s.Remove("palette.limit");
                    Context.Notify(Loc.T("palette.resetDone"), "good"); Context.Rebuild?.Invoke();
                })));
        return Ui.PageFrame(Loc.T("palette.page"), Loc.T("palette.help"), body);
    }
}
