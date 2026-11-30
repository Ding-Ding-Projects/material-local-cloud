using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.SchoolMode;

[Page("school-mode", 270, "school.page", Icon = 0xe8d4, Group = "customise")]
public sealed class SchoolModePage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => SchoolModeStrings.All;

    private static PasswordBox Secret(string name)
    {
        var p = new PasswordBox { MinHeight = 36, Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetName(p, name);
        return p;
    }

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var store = SchoolModeFeature.Store;
        var name = store.Name == SchoolModeRules.DefaultName ? Loc.T("school.page") : store.Name;
        var message = Ui.Text("", Tokens.Type.Body, "Tx");

        void Refresh() => Context.Rebuild?.Invoke();
        void Say(string text, string brush = "Tx") { message.Text = text; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }

        var state = Ui.Pill(store.Enabled ? Loc.T("school.state.on") : Loc.T("school.state.off"), store.Enabled ? "GoodC" : "S3", store.Enabled ? "Good" : "Mut");
        var turnOn = Ui.Action(Loc.T("school.turnOn"), () => { store.Enable(); SchoolModeFeature.Apply(s); Context.Notify(Loc.T("school.on.done"), "good"); Refresh(); }, "Filled", 0xe899);
        turnOn.IsEnabled = !store.Enabled;

        var entry = Secret(Loc.T("school.enter"));
        async Task TurnOffAsync(bool hello)
        {
            if (hello)
            {
                var ok = await WindowsHello.VerifyAsync(Loc.T("school.hello.message"));
                if (!ok) { Say(Loc.T("school.hello.failed"), "Bad"); return; }
                store.TurnOffAfterPasskey(true);
            }
            else
            {
                var outcome = store.TryTurnOff(entry.Password);
                if (outcome == SchoolOffOutcome.Waiting) { Say(Loc.T("school.waiting", store.WaitUntil?.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) ?? ""), "Warn"); return; }
                if (outcome == SchoolOffOutcome.Wrong) { Say(store.WaitUntil is { } w ? Loc.T("school.waiting", w.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)) : Loc.T("school.wrong", AttemptLimiter.FreeAttemptsLeft(1)), "Bad"); return; }
            }
            SchoolModeFeature.Apply(s); Context.Notify(Loc.T("school.off.done"), "good"); Refresh();
        }
        var turnOff = Ui.Action(Loc.T("school.turnOff"), () => _ = TurnOffAsync(false), "Tonal", 0xe898); turnOff.IsEnabled = store.Enabled;
        entry.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter && store.Enabled) _ = TurnOffAsync(false); };
        var hello = Ui.Action(Loc.T("school.hello.turnOff"), () => _ = TurnOffAsync(true), "Tonal", 0xe898); hello.IsEnabled = store.Enabled && store.Method == SchoolOffMethod.Passkey;
        var statusCard = SettingKit.Section(name, Ui.Row(Ui.Text(Loc.T("school.page"), Tokens.Type.Body, "Dim"), new Border { Width = 10 }, state), Ui.Muted(Loc.T("school.disclosure")),
            Ui.Row(turnOn), store.HasSecret ? entry : new Border(), Ui.Row(turnOff, new Border { Width = 8 }, hello), message);

        var nameBox = Ui.Input(store.Name, Loc.T("school.name")); nameBox.Width = 260; nameBox.HorizontalAlignment = HorizontalAlignment.Left; nameBox.Tag = "literal";
        var nameMsg = Ui.Text("", Tokens.Type.Caption, "Bad");
        var rename = Ui.Action(Loc.T("school.name.save"), () =>
        {
            if (SchoolModeRules.NameProblemKey(nameBox.Text) is { } key) { nameMsg.Text = Loc.T(key); return; }
            store.Rename(nameBox.Text); SchoolModeFeature.SyncName(); Context.Notify(Loc.T("school.name.saved", store.Name), "good"); Refresh();
        }, "Tonal");

        var current = Secret(Loc.T("school.secret.current")); var fresh = Secret(Loc.T("school.secret.new"));
        var secretMsg = Ui.Text("", Tokens.Type.Caption, "Bad");
        var save = Ui.Action(Loc.T("school.secret.save"), () =>
        {
            if (SchoolModeRules.SecretProblemKey(fresh.Password) is { } key) { secretMsg.Text = Loc.T(key); return; }
            if (!store.SetSecret(fresh.Password, current.Password)) { secretMsg.Text = Loc.T("school.secret.currentWrong"); return; }
            Context.Notify(Loc.T("school.secret.saved"), "good"); Refresh();
        }, "Tonal");

        var helloNote = Ui.Muted("");
        _ = WindowsHello.CheckAsync().ContinueWith(t => Application.Current?.Dispatcher.BeginInvoke(() => helloNote.Text = Loc.T(t.Result == HelloAvailability.Available ? "school.hello.available" : "school.hello." + t.Result)));
        var method = Ui.Segments([("secret", Loc.T("school.method.secret")), ("passkey", Loc.T("school.method.passkey"))], SchoolPasskeyRules.ToText(store.Method), v =>
        {
            if (v == "passkey")
            {
                _ = WindowsHello.CheckAsync().ContinueWith(t => Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (t.Result != HelloAvailability.Available) { Say(Loc.T("school.hello." + t.Result), "Warn"); Refresh(); return; }
                    store.SetMethod(SchoolOffMethod.Passkey); Refresh();
                }));
            }
            else { store.SetMethod(SchoolOffMethod.Secret); }
        }, Loc.T("school.method"));

        var days = new WrapPanel();
        var dayText = s.GetString("school.schedule.days", "1111100");
        for (var i = 0; i < 7; i++)
        {
            var idx = i;
            var chip = new System.Windows.Controls.Primitives.ToggleButton { Content = Loc.T("school.day." + i), IsChecked = dayText.Length == 7 && dayText[i] == '1', Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 6, 6) };
            AutomationProperties.SetName(chip, Loc.T("school.days") + ": " + Loc.T("school.day." + i));
            chip.Click += (_, _) => s.Set("school.schedule.days", SchoolSchedule.Toggle(s.GetString("school.schedule.days", "1111100"), idx));
            days.Children.Add(chip);
        }
        FrameworkElement TimeField(string key, string labelKey, string fallback)
        {
            var box = Ui.Input(s.GetString(key, fallback), Loc.T(labelKey)); box.Width = 100; box.HorizontalAlignment = HorizontalAlignment.Left; box.Tag = "literal"; box.FontFamily = Tokens.Mono;
            var err = Ui.Text("", Tokens.Type.Caption, "Bad");
            box.TextChanged += (_, _) => { var ok = QuietHours.TryParse(box.Text, out _); err.Text = ok ? "" : Loc.T("school.schedule.timeBad"); if (ok) s.Set(key, box.Text.Trim()); };
            return new StackPanel { Children = { box, err } };
        }

        var body = Ui.Column(0,
            statusCard,
            SettingKit.Section(Loc.T("school.effects"), Ui.Text(Loc.T("school.effects.list"))),
            SettingKit.Section(Loc.T("school.name"), SettingKit.Setting("school.name", "school.name.help", nameBox), nameMsg, Ui.Row(rename)),
            SettingKit.Section(Loc.T("school.secret"), Ui.Muted(Loc.T("school.secret.help")), store.HasSecret ? current : new Border(), fresh, secretMsg, Ui.Row(save),
                SettingKit.Setting("school.method", "school.method.help", method), helloNote),
            SettingKit.Section(Loc.T("school.schedule"),
                SettingKit.SwitchSetting("school.schedule.on", "school.schedule.help", s.GetBool("school.schedule.on", false), v => s.Set("school.schedule.on", v)),
                Ui.Muted(Loc.T("school.days")), days,
                SettingKit.Setting("school.schedule.start", "school.schedule.start", TimeField("school.schedule.start", "school.schedule.start", "08:30")),
                SettingKit.Setting("school.schedule.end", "school.schedule.end", TimeField("school.schedule.end", "school.schedule.end", "15:30"))),
            SettingKit.Section(Loc.T("school.reset"), Ui.Muted(Loc.T("school.reset.help")),
                SettingKit.Reset("school.reset", () => { store.Reset(); SchoolModeFeature.Apply(s); Context.Notify(Loc.T("school.reset.done"), "good"); Refresh(); })));
        return Ui.PageFrame(name, Loc.T("school.help"), body);
    }
}
