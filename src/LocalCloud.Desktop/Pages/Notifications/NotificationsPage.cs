using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Notifications;

[Page("notifications", 200, "notif.page", Icon = 0xe7f5, Group = "customise")]
public sealed class NotificationsPage : PageBase
{
    private readonly HashSet<string> _kinds = [];
    private bool _unreadOnly;
    private SearchBox? _search;
    private StackPanel _list = new();
    private TextBlock _summary = Ui.Muted("");
    private Action? _hubHandler;

    public override IReadOnlyDictionary<string, Str> Strings => NotificationsStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        _list = new StackPanel(); _summary = Ui.Muted("");
        _search = new SearchBox(Loc.T("notif.search"), Loc.T("notif.search"));
        _search.Changed += Redraw;

        var kindRow = new WrapPanel();
        foreach (var k in NotificationHub.Kinds)
        {
            var kind = k;
            var chip = new System.Windows.Controls.Primitives.ToggleButton { Content = Loc.T("notif.kind." + k), IsChecked = _kinds.Contains(k), Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 6, 6) };
            AutomationProperties.SetName(chip, Loc.T("notif.filter") + ": " + Loc.T("notif.kind." + k));
            chip.Click += (_, _) => { if (chip.IsChecked == true) _kinds.Add(kind); else _kinds.Remove(kind); Redraw(); };
            kindRow.Children.Add(chip);
        }
        var unread = Ui.Switch(Loc.T("notif.unreadOnly"), _unreadOnly, v => { _unreadOnly = v; Redraw(); });
        var actions = Ui.Row(Ui.Action(Loc.T("notif.markAll"), () => NotificationHub.MarkRead(), "Tonal", 0xe877), new Border { Width = 8 }, Ui.Action(Loc.T("notif.clear"), NotificationHub.Clear, "Quiet", 0xe92e));

        var historyCard = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("notif.page")), _summary, _search, kindRow, unread, actions, _list));
        historyCard.Margin = new Thickness(0, 0, 0, 16);

        var seconds = Ui.Input(NotificationHub.Seconds.ToString(), Loc.T("notif.seconds")); seconds.Width = 80; seconds.HorizontalAlignment = HorizontalAlignment.Left; seconds.Tag = "literal";
        seconds.TextChanged += (_, _) => { if (int.TryParse(seconds.Text, out var n) && n is >= 2 and <= 60) s.Set("notif.seconds", n); };
        var capacity = Ui.Input(NotificationHub.Capacity.ToString(), Loc.T("notif.capacity")); capacity.Width = 80; capacity.HorizontalAlignment = HorizontalAlignment.Left; capacity.Tag = "literal";
        capacity.TextChanged += (_, _) => { if (int.TryParse(capacity.Text, out var n) && n is >= 20 and <= 2000) s.Set("notif.capacity", n); };

        FrameworkElement TimeField(string key, string labelKey, string fallback)
        {
            var box = Ui.Input(s.GetString(key, fallback), Loc.T(labelKey)); box.Width = 100; box.HorizontalAlignment = HorizontalAlignment.Left; box.Tag = "literal"; box.FontFamily = Tokens.Mono;
            var err = Ui.Text("", Tokens.Type.Caption, "Bad");
            box.TextChanged += (_, _) => { var ok = QuietHours.TryParse(box.Text, out _); err.Text = ok ? "" : Loc.T("notif.timeBad"); if (ok) { s.Set(key, box.Text.Trim()); Redraw(); } };
            return new StackPanel { Children = { box, err } };
        }

        var quietNow = Ui.Text(Loc.T("notif.quietNow"), Tokens.Type.Label, "Warn");
        quietNow.Visibility = NotificationHub.InQuietHours(DateTime.Now) ? Visibility.Visible : Visibility.Collapsed;

        var settingsCard = SettingKit.Section(Loc.T("notif.settings"),
            SettingKit.SwitchSetting("notif.toasts", "notif.toasts.help", s.GetBool("notif.toasts", true), v => s.Set("notif.toasts", v)),
            SettingKit.Setting("notif.seconds", "notif.seconds.help", seconds),
            SettingKit.SwitchSetting("notif.quiet", "notif.quiet.help", s.GetBool("notif.quiet.on", false), v => { s.Set("notif.quiet.on", v); quietNow.Visibility = NotificationHub.InQuietHours(DateTime.Now) ? Visibility.Visible : Visibility.Collapsed; }),
            SettingKit.Setting("notif.quietStart", "notif.quietStart.help", TimeField("notif.quiet.start", "notif.quietStart", "22:00")),
            SettingKit.Setting("notif.quietEnd", "notif.quietEnd.help", TimeField("notif.quiet.end", "notif.quietEnd", "07:00")),
            SettingKit.SwitchSetting("notif.quietErrors", "notif.quietErrors.help", s.GetBool("notif.quiet.errors", true), v => s.Set("notif.quiet.errors", v)),
            quietNow, PresetBar.Build(Context, BlankEditorsFeature.Quiet),
            SettingKit.Setting("notif.capacity", "notif.capacity.help", capacity),
            Ui.Row(Ui.Action(Loc.T("notif.test"), () => NotificationHub.Post(Loc.T("notif.testText"), "info", "notifications"), "Tonal", 0xe7f5), new Border { Width = 8 },
                SettingKit.Reset("notif.reset", () => { foreach (var k in new[] { "notif.toasts", "notif.seconds", "notif.quiet.on", "notif.quiet.start", "notif.quiet.end", "notif.quiet.errors", "notif.capacity" }) s.Remove(k); Context.Notify(Loc.T("notif.resetDone"), "good"); Context.Rebuild?.Invoke(); })));

        if (_hubHandler is not null) NotificationHub.Changed -= _hubHandler;
        _hubHandler = () => Application.Current?.Dispatcher.BeginInvoke(Redraw);
        NotificationHub.Changed += _hubHandler;
        Redraw();
        return Ui.PageFrame(Loc.T("notif.page"), Loc.T("notif.help"), Ui.Column(0, historyCard, settingsCard));
    }

    private void Redraw()
    {
        if (_search is null) return;
        var items = NotificationHub.Filter(_kinds, "", _unreadOnly).Where(n => _search.Matches(n.Text) || _search.Matches(n.Source)).ToList();
        _summary.Text = Loc.T("notif.count", NotificationHub.History.Count) + " · " + Loc.T("notif.unread", NotificationHub.Unread);
        _list.Children.Clear();
        if (items.Count == 0) { _list.Children.Add(Ui.Muted(Loc.T("notif.empty"))); return; }
        foreach (var n in items.Take(200))
        {
            var (fill, fore) = n.Kind switch { "good" => ("GoodC", "Good"), "warn" => ("WarnC", "Warn"), "bad" => ("BadC", "Bad"), _ => ("S2", "Tx") };
            var kind = Ui.Text(Loc.T("notif.kind." + n.Kind), Tokens.Type.Label, fore, FontWeights.Medium, wrap: false); kind.Width = 90;
            var when = Ui.Text(n.At.ToString("yyyy-MM-dd HH:mm:ss"), Tokens.Type.Caption, "Mut", mono: true, wrap: false); when.Tag = "literal"; when.Width = 140;
            var text = Ui.Text(n.Text, Tokens.Type.Body, n.Read ? "Dim" : "Tx", n.Read ? FontWeights.Normal : FontWeights.SemiBold); text.Tag = "literal";
            var id = n.Id;
            var row = new DockPanel { LastChildFill = true };
            var del = Ui.IconButton(0xe92e, Loc.T("notif.remove"), () => NotificationHub.Remove(id)); DockPanel.SetDock(del, Dock.Right);
            var read = Ui.IconButton(0xe877, Loc.T("notif.markOne"), () => NotificationHub.MarkRead(id)); DockPanel.SetDock(read, Dock.Right); read.IsEnabled = !n.Read;
            var left = Ui.Row(kind, when); DockPanel.SetDock(left, Dock.Left);
            row.Children.Add(del); row.Children.Add(read); row.Children.Add(left); row.Children.Add(text);
            var card = Ui.Card(row, fill, 10); card.Margin = new Thickness(0, 6, 0, 0); card.CornerRadius = Tokens.Sm;
            AutomationProperties.SetName(card, Loc.T("notif.kind." + n.Kind) + ": " + n.Text); card.Tag = "literal-name";
            _list.Children.Add(card);
        }
    }
}
