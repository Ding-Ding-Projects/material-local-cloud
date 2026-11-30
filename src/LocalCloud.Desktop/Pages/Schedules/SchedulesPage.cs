using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Pages.Schedules;

[Page("schedules", 360, "sched.page", Icon = 0xe8b5, Group = "system")]
public sealed class SchedulesPage : PageBase
{
    private string _setting = ScheduleSettings.Theme, _value = "Dark", _source = ScheduleSources.Local;
    private bool _everyDay = true;
    private readonly HashSet<int> _days = [];
    private Action? _handler;
    public override IReadOnlyDictionary<string, Str> Strings => SchedulesStrings.All;

    private static readonly Dictionary<string, string> ErrorKeys = new()
    {
        ["The setting is not one that can be scheduled."] = "sched.err.setting", ["The value is not allowed for this setting."] = "sched.err.value",
        ["The start time must look like 08:30."] = "sched.err.start", ["The end time must look like 21:00."] = "sched.err.end", ["Choose at least one weekday."] = "sched.err.days",
        ["The first date must look like 2026-12-24."] = "sched.err.from", ["The last date must look like 2026-12-31."] = "sched.err.to", ["The last date is before the first date."] = "sched.err.order",
    };

    public static string Localize(string reason) => ErrorKeys.TryGetValue(reason, out var key) ? Loc.T(key) : Loc.T("sched.err.other");

    private static string[] ValuesFor(string setting) => setting switch
    {
        ScheduleSettings.Language => ScheduleEvaluator.Languages, ScheduleSettings.Theme => ScheduleEvaluator.Themes,
        ScheduleSettings.Density => ScheduleEvaluator.Densities, ScheduleSettings.Motion => ScheduleEvaluator.MotionLevels, _ => []
    };

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var list = new StackPanel(); var now = Ui.Muted(""); var count = Ui.Muted("");
        var message = Ui.Text("", Tokens.Type.Body, "Bad");
        void Say(string text, string brush) { message.Text = text; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }

        void Render()
        {
            var rules = ScheduleFeature.Load(s);
            count.Text = Loc.T("sched.count", rules.Count);
            var cur = ScheduleFeature.Current;
            now.Text = cur.Values.Count == 0 ? Loc.T("sched.nothing") : string.Join(" · ", cur.Values.Select(v => Loc.T("sched.setting." + v.Key) + " = " + (Loc.Has("sched.value." + v.Value) ? Loc.T("sched.value." + v.Value) : v.Value)));
            list.Children.Clear();
            if (rules.Count == 0) list.Children.Add(Ui.Muted(Loc.T("sched.empty")));
            foreach (var r in rules)
            {
                var rule = r;
                var sw = Ui.Switch(Loc.T("sched.enabled"), rule.Enabled, v => { rule.Enabled = v; ScheduleFeature.Save(s, ScheduleFeature.Load(s).Select(x => x.Id == rule.Id ? rule : x)); });
                var text = Ui.Text((rule.Label.Length > 0 ? rule.Label + ": " : "") + ScheduleEvaluator.Describe(rule), Tokens.Type.Body, "Tx"); text.Tag = "literal";
                var del = Ui.Action(Loc.T("sched.delete"), () => { ScheduleFeature.Save(s, ScheduleFeature.Load(s).Where(x => x.Id != rule.Id)); Render(); }, "Quiet", 0xe92e);
                var card = Ui.Card(Ui.Column(6, text, Ui.Row(sw, new Border { Width = 8 }, del)), "S2", 12); card.Margin = new Thickness(0, 6, 0, 0);
                list.Children.Add(card);
            }
        }

        var label = Ui.Input("", Loc.T("sched.label")); label.MaxLength = 60; label.Tag = "literal";
        var valueHost = new StackPanel();
        void BuildValue()
        {
            valueHost.Children.Clear();
            var options = ValuesFor(_setting);
            if (options.Length > 0)
            {
                if (!options.Contains(_value)) _value = options[0];
                valueHost.Children.Add(Ui.Segments(options.Select(o => (o, Loc.T("sched.value." + o))).ToList(), _value, v => _value = v, Loc.T("sched.valueLabel")));
            }
            else
            {
                var box = Ui.Input(_setting == ScheduleSettings.Accent ? "#D4246F" : _setting == ScheduleSettings.FontSize ? "16" : "", Loc.T("sched.valueFree")); box.Tag = "literal"; _value = box.Text;
                box.TextChanged += (_, _) => _value = box.Text;
                valueHost.Children.Add(box);
            }
        }
        var settingSeg = Ui.Segments(ScheduleSettings.All.Select(x => (x, Loc.T("sched.setting." + x))).ToList(), _setting, v => { _setting = v; BuildValue(); }, Loc.T("sched.setting"));
        BuildValue();
        var sourceSeg = Ui.Segments([(ScheduleSources.Local, Loc.T("sched.source.Local")), (ScheduleSources.File, Loc.T("sched.source.File"))], _source, v => _source = v, Loc.T("sched.source"));
        var every = Ui.Switch(Loc.T("sched.everyDay"), _everyDay, v => _everyDay = v);
        var days = new WrapPanel();
        for (var i = 0; i < 7; i++)
        {
            var d = i;
            var chip = new System.Windows.Controls.Primitives.ToggleButton { Content = Loc.T("sched.day." + i), IsChecked = _days.Contains(i), Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 6, 6) };
            AutomationProperties.SetName(chip, Loc.T("sched.days") + ": " + Loc.T("sched.day." + i));
            chip.Click += (_, _) => { if (chip.IsChecked == true) _days.Add(d); else _days.Remove(d); };
            days.Children.Add(chip);
        }
        var start = Ui.Input("20:00", Loc.T("sched.start")); var end = Ui.Input("07:00", Loc.T("sched.end")); var from = Ui.Input("", Loc.T("sched.from")); var to = Ui.Input("", Loc.T("sched.to")); var prio = Ui.Input("0", Loc.T("sched.priority"));
        foreach (var b in new[] { start, end, from, to, prio }) { b.Width = 130; b.HorizontalAlignment = HorizontalAlignment.Left; b.Tag = "literal"; }
        var add = Ui.Action(Loc.T("sched.add"), () =>
        {
            int.TryParse(prio.Text, out var p);
            var rule = new ScheduleRule { Label = label.Text, Setting = _setting, Value = _source == ScheduleSources.File ? "" : _value, Source = _source, EveryDay = _everyDay, Days = _days.ToList(), Start = start.Text.Trim(), End = end.Text.Trim(), FromDate = from.Text.Trim(), ToDate = to.Text.Trim(), Priority = p };
            if (ScheduleEvaluator.TryNormalizeValue(rule.Setting, rule.Value, out var nv)) rule.Value = nv;
            if (ScheduleEvaluator.Validate(rule) is { } problem) { Say(Localize(problem), "Bad"); return; }
            var rules = ScheduleFeature.Load(s); rules.Add(rule); ScheduleFeature.Save(s, rules); label.Clear(); Say(Loc.T("sched.added"), "Good"); Render();
        }, "Filled", 0xe145);

        var fileState = Ui.Muted("");
        void ShowFile()
        {
            var path = s.GetString(ScheduleFeature.FileKey, "");
            if (path.Length == 0) { fileState.Text = Loc.T("sched.file.none"); return; }
            var v = ScheduleFeature.ReadFile(s);
            fileState.Text = path + " · " + (v is { Error.Length: > 0 } ? Loc.T("sched.file.bad", v.Error) : Loc.T("sched.file.ok", v?.Values.Count ?? 0));
        }
        var pick = Ui.Action(Loc.T("sched.file.pick"), () => { var d = new OpenFileDialog { Filter = "JSON|*.json", CheckFileExists = true }; if (d.ShowDialog() == true) { s.Set(ScheduleFeature.FileKey, d.FileName); ShowFile(); Render(); } }, "Tonal", 0xe2c8);
        var clear = Ui.Action(Loc.T("sched.file.clear"), () => { s.Remove(ScheduleFeature.FileKey); ShowFile(); Render(); }, "Quiet");
        ShowFile();
        if (_handler is not null) ScheduleFeature.Changed -= _handler;
        _handler = () => Application.Current?.Dispatcher.BeginInvoke(Render);
        ScheduleFeature.Changed += _handler;
        Render();

        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("sched.now"), now, SchoolModeFeature.Active ? Ui.Text(Loc.T("sched.school"), Tokens.Type.Label, "Warn") : new Border()),
            SettingKit.Section(Loc.T("sched.rules"), count, list, ScheduleFeature.Load(s).Count == 0 ? PresetBar.Build(Context, BlankEditorsFeature.Schedules) : new Border(),
                SettingKit.Reset("sched.reset", () => { ScheduleFeature.Save(s, []); Context.Notify(Loc.T("sched.resetDone"), "good"); Render(); })),
            SettingKit.Section(Loc.T("sched.new"), label, Ui.Muted(Loc.T("sched.setting")), settingSeg, valueHost, Ui.Muted(Loc.T("sched.source")), sourceSeg, Ui.Muted(Loc.T("sched.source.note")),
                every, days, Ui.Row(start, new Border { Width = 8 }, end), Ui.Row(from, new Border { Width = 8 }, to), prio, Ui.Row(add), message),
            SettingKit.Section(Loc.T("sched.file"), Ui.Muted(Loc.T("sched.file.help")), Ui.Row(pick, new Border { Width = 8 }, clear), fileState));
        return Ui.PageFrame(Loc.T("sched.page"), Loc.T("sched.help"), body);
    }
}
