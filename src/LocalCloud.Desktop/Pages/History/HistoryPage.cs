using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.History;

[Page("history", 280, "hist.page", Icon = 0xe8b3, Group = "system")]
public sealed class HistoryPage : PageBase
{
    private string _action = "";
    public override IReadOnlyDictionary<string, Str> Strings => HistoryStrings.All;

    /// <summary>Applies stored settings through the normal store, so each change is itself recorded and nothing is bypassed.</summary>
    public static void ApplySettings(Settings s, IReadOnlyDictionary<string, JsonNode?> values)
    {
        foreach (var (key, node) in values)
        {
            if (key == "onboarded" || node is null) continue;
            switch (node)
            {
                case JsonArray a: s.Set(key, a.Select(x => x?.GetValue<string>() ?? "")); break;
                case JsonValue v when v.TryGetValue<bool>(out var b): s.Set(key, b); break;
                case JsonValue v when v.TryGetValue<int>(out var i): s.Set(key, i); break;
                case JsonValue v when v.TryGetValue<double>(out var d): s.Set(key, d); break;
                case JsonValue v when v.TryGetValue<string>(out var t): s.Set(key, t); break;
            }
        }
    }

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var store = HistoryFeature.Store!;
        var search = new SearchBox(Loc.T("hist.search"), Loc.T("hist.search"));
        var list = new StackPanel(); var count = Ui.Muted("");
        void Render()
        {
            list.Children.Clear();
            var items = store.List(search.IsRegex ? "" : search.Text, _action).Where(e => !search.IsRegex || search.Matches(e.Summary)).ToList();
            count.Text = Loc.T("hist.count", items.Count);
            if (items.Count == 0) list.Children.Add(Ui.Muted(Loc.T("hist.empty")));
            foreach (var e in items.Take(150))
            {
                var when = Ui.Text(e.When.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), Tokens.Type.Caption, "Mut", mono: true, wrap: false); when.Tag = "literal"; when.Width = 140;
                var sha = Ui.Pill(e.ShortSha, "S3", "Mut"); sha.Tag = "literal";
                var sum = Ui.Text(e.Action + ": " + e.Summary, Tokens.Type.Body, "Tx"); sum.Tag = "literal";
                var paths = Ui.Text(string.Join(", ", e.Paths), Tokens.Type.Caption, "Mut", mono: true); paths.Tag = "literal";
                var sha1 = e.Sha;
                var restore = Ui.Action(Loc.T("hist.restore"), () =>
                {
                    var values = store.SettingsAt(sha1);
                    if (values is null) { Context.Notify(Loc.T("hist.restore.fail"), "warn"); return; }
                    ApplySettings(s, values);
                    store.RecordSettled("restore", "settings from " + e.ShortSha);
                    Context.Notify(Loc.T("hist.restore.done", e.ShortSha), "good"); Render();
                }, "Tonal", 0xe8b3); restore.IsEnabled = e.Paths.Contains("settings.json");
                var row = new DockPanel(); DockPanel.SetDock(restore, Dock.Right); DockPanel.SetDock(when, Dock.Left);
                row.Children.Add(restore); row.Children.Add(when); row.Children.Add(Ui.Column(2, sum, paths, sha));
                list.Children.Add(Ui.Card(row, "S2", 10).WithMargin(0, 6, 0, 0));
            }
        }
        search.Changed += Render;
        var kinds = Ui.Segments([("", Loc.T("hist.action.all")), ("settings", Loc.T("hist.action.settings")), ("restore", Loc.T("hist.action.restore")), ("init", Loc.T("hist.action.init"))], _action, v => { _action = v; Render(); }, Loc.T("hist.action"));
        Render();
        var err = Ui.Text(store.LastError is { } le ? Loc.T("hist.error", le) : "", Tokens.Type.Caption, "Bad");
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("hist.page"),
                SettingKit.SwitchSetting("hist.on", "hist.on.help", s.GetBool("history.on", true), v => s.Set("history.on", v)),
                Ui.Row(Ui.Action(Loc.T("hist.now"), () => Context.Notify(store.RecordSettled("manual", "recorded by hand") ? Loc.T("hist.now.done") : Loc.T("hist.now.none"), "info"), "Tonal", 0xe161)),
                Ui.Muted(Loc.T("hist.excluded")), err,
                SettingKit.Reset("hist.reset", () => { s.Remove("history.on"); Context.Notify(Loc.T("hist.resetDone"), "good"); Context.Rebuild?.Invoke(); })),
            SettingKit.Section(Loc.T("hist.page"), search, kinds, count, list));
        return Ui.PageFrame(Loc.T("hist.page"), Loc.T("hist.help"), body);
    }
}

internal static class BorderExtensions
{
    public static Border WithMargin(this Border b, double l, double t, double r, double bt) { b.Margin = new Thickness(l, t, r, bt); return b; }
}
