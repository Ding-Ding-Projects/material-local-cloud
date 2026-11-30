using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Locks;

[Page("locks", 320, "lock.page", Icon = 0xe899, Group = "customise")]
public sealed class LocksPage : PageBase
{
    private readonly HashSet<string> _selected = [];
    private Action? _handler;
    public override IReadOnlyDictionary<string, Str> Strings => LocksStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var store = LockFeature.Store;
        var search = new SearchBox(Loc.T("lock.search"), Loc.T("lock.search"));
        var list = new StackPanel(); var count = Ui.Muted("");

        void Render()
        {
            list.Children.Clear();
            var items = store.Records.Where(r => search.Matches(r.Id + " " + LockDialogs.PolicyLabel(r.Policy))).OrderBy(r => r.Id).ToList();
            count.Text = Loc.T("lock.count", items.Count);
            if (items.Count == 0) list.Children.Add(Ui.Muted(Loc.T("lock.empty")));
            foreach (var r in items)
            {
                var rec = r;
                var locked = LockFeature.IsLocked(rec.Id);
                var check = new CheckBox { IsChecked = _selected.Contains(rec.Id), Content = rec.Id, Margin = new Thickness(0, 0, 10, 0) };
                System.Windows.Automation.AutomationProperties.SetName(check, rec.Id);
                check.Click += (_, _) => { if (check.IsChecked == true) _selected.Add(rec.Id); else _selected.Remove(rec.Id); };
                var state = Ui.Pill(locked ? Loc.T("lock.state.locked") : Loc.T("lock.state.open"), locked ? "BadC" : "GoodC", locked ? "Bad" : "Good");
                var meta = Ui.Muted(LockDialogs.PolicyLabel(rec.Policy) + " · " + Loc.T("lock.duration." + rec.Duration));
                var actions = Ui.Row(
                    locked ? Ui.Action(Loc.T("lock.unlockTitle", rec.Id), () => LockFeature.Guard(Context, rec.Id, rec.Id, FeatureRuntime.Window!, () => { }), "Tonal", 0xe898) : Ui.Action(Loc.T("lock.relock"), () => LockFeature.LockAgain(rec.Id), "Tonal", 0xe899),
                    new Border { Width = 8 },
                    Ui.Action(Loc.T("lock.remove"), () => { if (locked) { Context.Notify(Loc.T("lock.removeNeeds"), "warn"); return; } store.EndGrant(rec.Id); store.Remove(rec.Id); LockFeature.Enforce(); Context.Notify(Loc.T("lock.removed"), "info"); }, "Quiet", 0xe92e));
                var card = Ui.Card(Ui.Column(6, Ui.Row(check, state), meta, actions), "S2", 12); card.Margin = new Thickness(0, 8, 0, 0);
                list.Children.Add(card);
            }
        }
        search.Changed += Render;
        if (_handler is not null) LockFeature.Changed -= _handler;
        _handler = () => Application.Current?.Dispatcher.BeginInvoke(Render);
        LockFeature.Changed += _handler;
        Render();

        var bulk = Ui.Row(
            Ui.Action(Loc.T("lock.relockSel"), () => { foreach (var id in _selected) LockFeature.LockAgain(id); Render(); }, "Tonal", 0xe899), new Border { Width = 8 },
            Ui.Action(Loc.T("lock.removeSel"), () => { foreach (var id in _selected.ToList()) if (!LockFeature.IsLocked(id)) { store.Remove(id); _selected.Remove(id); } LockFeature.Enforce(); Render(); }, "Quiet", 0xe92e));
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("lock.page"), Ui.Text(Loc.T("lock.disclosure"), Tokens.Type.Body, "Warn", FontWeights.Medium), Ui.Text(Loc.T("lock.recovery", FeaturePaths.DataDirectory), Tokens.Type.Label, "Mut"),
                SettingKit.SwitchSetting("lock.shuffle", "lock.shuffle.help", s.GetBool("lock.shuffle", false), v => s.Set("lock.shuffle", v)),
                Ui.Row(Ui.Link(Loc.T("lock.ladderLink"), () => Context.Open("unlock-ladder")), new Border { Width = 14 }, Ui.Link(Loc.T("lock.ticketLink"), () => Context.Open("support-desk"))),
                SettingKit.Reset("lock.reset", () => { s.Remove("lock.shuffle"); Context.Notify(Loc.T("lock.resetDone"), "good"); Context.Rebuild?.Invoke(); })),
            SettingKit.Section(Loc.T("lock.list"), search, count, bulk, list));
        return Ui.PageFrame(Loc.T("lock.page"), Loc.T("lock.help"), body);
    }
}
