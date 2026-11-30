using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Logs;

public sealed partial class LogsPage
{
    private string? _evGroup, _evStream;
    private string _evPattern = "";
    private int _evRange = 60;
    private List<LogEntry> _evEntries = [];

    private static IReadOnlyList<(string, string)> Ranges() =>
        [("5", Loc.T("logs.range.5m")), ("15", Loc.T("logs.range.15m")), ("60", Loc.T("logs.range.1h")), ("1440", Loc.T("logs.range.1d")), ("10080", Loc.T("logs.range.7d")), ("43200", Loc.T("logs.range.30d"))];

    // ---- events ---------------------------------------------------------------------------------------------

    private FrameworkElement EventsSection()
    {
        if (_known.Count == 0 && Client is not null) _ = LoadKnownThenRebuild("events");
        if (_known.Count == 0) return Frame(Loc.T("logs.nav.events"), Loc.T("logs.events.help"), K.Notice("info", Client is null ? Loc.T("kit.stopped") : Loc.T("logs.events.noGroups"), Loc.T("logs.create"), CreateGroup));
        if (_evGroup is null || _known.All(g => g.Name != _evGroup)) _evGroup = _known[0].Name;

        var group = new Drop(_known.Select(g => (g.Name, g.Name)).ToList(), _evGroup, Loc.T("logs.events.group"), literal: true, minWidth: 260);
        group.Changed += v => { _evGroup = v; _evStream = null; _evEntries = []; Go("events"); };
        var stream = K.Line(_evStream ?? "", Loc.T("logs.events.stream")); stream.MinWidth = 180; stream.TextChanged += (_, _) => _evStream = stream.Text;
        var pattern = K.Line(_evPattern, Loc.T("logs.filter.pattern")); pattern.MinWidth = 320; pattern.TextChanged += (_, _) => _evPattern = pattern.Text;
        var range = new Drop(Ranges().ToList(), _evRange.ToString(CultureInfo.InvariantCulture), Loc.T("logs.events.range"), minWidth: 150); range.Changed += v => _evRange = int.Parse(v, CultureInfo.InvariantCulture);
        var viewer = K.Code(Format(_evEntries), Loc.T("logs.events.viewer"), 420, readOnly: true); viewer.MaxHeight = 520;
        var status = Ui.Text(_evEntries.Count == 0 ? "" : Loc.T("logs.events.count", _evEntries.Count), Tokens.Type.Label, "Mut"); status.Tag = "literal";
        var follow = Ui.Switch(Loc.T("logs.events.follow"), false, _ => { });
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        var busy = false;

        void Show(List<LogEntry> entries)
        {
            _evEntries = entries;
            viewer.Text = Format(entries); viewer.ScrollToEnd();
            status.Text = Loc.T("logs.events.count", entries.Count); status.Tag = "literal";
        }
        async Task Run()
        {
            if (busy) return; busy = true;
            try
            {
                List<LogEntry> got = [];
                if (!await Do(async () => got = await Ops.EventsAsync(_evGroup!, _evPattern, DateTimeOffset.UtcNow.AddMinutes(-_evRange), null, _evStream is { Length: > 0 } s ? s : null, 2000))) return;
                Show(got);
            }
            finally { busy = false; }
        }
        async Task Tick()
        {
            if (busy || follow.IsChecked != true) return; busy = true;
            try
            {
                var from = _evEntries.Count > 0 ? _evEntries[^1].Time.AddMilliseconds(1) : DateTimeOffset.UtcNow.AddMinutes(-_evRange);
                var got = await Ops.EventsAsync(_evGroup!, _evPattern, from, null, _evStream is { Length: > 0 } s ? s : null, 500);
                if (got.Count > 0) { var all = _evEntries.Concat(got).TakeLast(2000).ToList(); Show(all); }
            }
            catch (Exception e) when (e is not OperationCanceledException) { follow.IsChecked = false; Say("bad", Describe(e)); }
            finally { busy = false; }
        }
        timer.Tick += async (_, _) => await Tick();
        var run = Ui.Action(Loc.T("logs.events.run"), () => _ = Run(), "Filled", 0xe037);
        var export = Ui.Action(Loc.T("kit.export") + "  ▾", () => { }, "Outlined", 0xe2c4);
        export.Click += (_, _) =>
        {
            var menu = new MenuPanel();
            menu.Item("Text (.log)", null, () => Save(_evEntries.Count == 0 ? "" : LogsOps.ToText(_evEntries), "events.log", "Log (*.log)|*.log"), _evEntries.Count > 0, literal: true);
            menu.Item("JSON (.json)", null, () => Save(LogsOps.ToJson(_evEntries), "events.json", "JSON (*.json)|*.json"), _evEntries.Count > 0, literal: true);
            menu.Item("CSV (.csv)", null, () => Save(LogsOps.ToCsv(_evEntries), "events.csv", "CSV (*.csv)|*.csv"), _evEntries.Count > 0, literal: true);
            Popups.Show(export, menu, 220);
        };
        var write = Ui.Action(Loc.T("logs.writeTitle"), () =>
        {
            var s = K.Line(_evStream ?? "console", Loc.T("logs.stream")); var m = K.Line("", Loc.T("logs.message")); m.MinWidth = 380;
            Form(Loc.T("logs.writeTitle"), new StackPanel { Children = { K.Field(Loc.T("logs.stream"), s), K.Field(Loc.T("logs.message"), m) } }, Loc.T("logs.write"), async () =>
            {
                if (s.Text.Trim().Length == 0 || m.Text.Length == 0) return Loc.T("logs.writeBad");
                await Ops.WriteAsync(_evGroup!, s.Text.Trim(), m.Text); Say("good", Loc.T("logs.written")); return null;
            }, () => _ = Run());
        }, "Quiet", 0xe163);

        var form = Ui.Card(new StackPanel
        {
            Children =
            {
                new WrapPanel { Children = { Pad(K.Field(Loc.T("logs.events.group"), group)), Pad(K.Field(Loc.T("logs.events.stream"), stream)), Pad(K.Field(Loc.T("logs.events.range"), range)) } },
                K.Field(Loc.T("logs.filter.pattern"), Ui.Row(pattern, new Border { Width = 8 }, PatternBox(pattern)), Loc.T("logs.events.patternHint")),
                new WrapPanel { Children = { Pad(run), Pad(follow), Pad(export), Pad(write) } },
            },
        }, "S1", 20);
        var root = new StackPanel { Children = { form, new Border { Height = 12 }, viewer, new Border { Height = 4 }, status } };
        root.Unloaded += (_, _) => timer.Stop();
        root.Loaded += (_, _) => { timer.Start(); if (_evEntries.Count == 0) _ = Run(); };
        return Frame(Loc.T("logs.nav.events"), Loc.T("logs.events.help"), root);
    }

    private static FrameworkElement Pad(FrameworkElement e) { e.Margin = new Thickness(0, 0, 16, 0); return e; }

    private static string Format(IEnumerable<LogEntry> entries) => string.Join("\n", entries.Select(e => $"{e.Time.ToLocalTime():HH:mm:ss.fff}  {e.Stream,-10}  {e.Message.ReplaceLineEndings(" ")}"));

    private void Save(string content, string name, string filter)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = filter };
        if (dialog.ShowDialog() != true) return;
        try { File.WriteAllText(dialog.FileName, content); Say("good", Loc.T("logs.exported", Path.GetFileName(dialog.FileName))); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("bad", e.Message); }
    }

    // ---- Insights -------------------------------------------------------------------------------------------

    private readonly HashSet<string> _inGroups = [];
    private string _inQuery = "fields @timestamp, @message\n| sort @timestamp desc\n| limit 20";
    private QueryOutcome? _inResult;

    private static (string Label, string Query)[] QueryExamples =>
    [
        (Loc.T("logs.q.latest"), "fields @timestamp, @message\n| sort @timestamp desc\n| limit 20"),
        (Loc.T("logs.q.perStream"), "stats count(*) as events by @logStream"),
        (Loc.T("logs.q.errors"), "fields @timestamp, @message\n| filter @message like /ERROR/\n| sort @timestamp desc\n| limit 50"),
    ];

    private FrameworkElement InsightsSection()
    {
        if (_known.Count == 0 && Client is not null) _ = LoadKnownThenRebuild("insights");
        if (_known.Count == 0) return Frame(Loc.T("logs.nav.insights"), Loc.T("logs.insights.help"), K.Notice("info", Client is null ? Loc.T("kit.stopped") : Loc.T("logs.events.noGroups"), Loc.T("logs.create"), CreateGroup));
        _inGroups.RemoveWhere(g => _known.All(k => k.Name != g));
        if (_inGroups.Count == 0) _inGroups.Add(_known[0].Name);
        var picks = new WrapPanel();
        foreach (var g in _known) { var name = g.Name; var box = K.Check(name, _inGroups.Contains(name), on => { if (on) _inGroups.Add(name); else _inGroups.Remove(name); }); box.Margin = new Thickness(0, 0, 16, 4); picks.Children.Add(box); }
        var query = K.Code(_inQuery, Loc.T("logs.insights.query"), 130); query.TextChanged += (_, _) => _inQuery = query.Text;
        var examples = new Drop(QueryExamples.Select(q => (q.Query, q.Label)).Prepend(("", Loc.T("logs.examples"))).ToList(), "", Loc.T("logs.examples"), minWidth: 200);
        examples.Changed += v => { if (v.Length > 0) query.Text = v; examples.Set(""); };
        var range = new Drop(Ranges().ToList(), _evRange.ToString(CultureInfo.InvariantCulture), Loc.T("logs.events.range"), minWidth: 150); range.Changed += v => _evRange = int.Parse(v, CultureInfo.InvariantCulture);
        var results = new Border { Child = InsightsResults() };
        var run = Ui.Action(Loc.T("logs.insights.run"), async () =>
        {
            if (_inGroups.Count == 0) { Say("warn", Loc.T("logs.insights.needGroup")); return; }
            QueryOutcome? outcome = null;
            if (!await Do(async () => outcome = await Ops.QueryAsync(_inGroups.ToList(), _inQuery, DateTimeOffset.UtcNow.AddMinutes(-_evRange), DateTimeOffset.UtcNow.AddMinutes(1)))) return;
            _inResult = outcome; results.Child = InsightsResults();
            if (outcome!.Status != "Complete") Say("warn", Loc.T("logs.insights.status", outcome.Status));
        }, "Filled", 0xe037);
        var form = Ui.Card(new StackPanel
        {
            Children = { K.Field(Loc.T("logs.insights.groups"), picks), K.Field(Loc.T("logs.insights.query"), query, Loc.T("logs.insights.queryHint")), new WrapPanel { Children = { Pad(K.Field(Loc.T("logs.examples"), examples)), Pad(K.Field(Loc.T("logs.events.range"), range)), Pad(K.Buttons(run)) } } },
        }, "S1", 20);
        return Frame(Loc.T("logs.nav.insights"), Loc.T("logs.insights.help"), new StackPanel { Children = { form, new Border { Height = 12 }, results } });
    }

    private FrameworkElement InsightsResults()
    {
        var host = new StackPanel();
        if (_inResult is null) { host.Children.Add(Ui.Card(Ui.Muted(Loc.T("logs.insights.hint")), "S1", 16)); return host; }
        var o = _inResult;
        var summary = Ui.Text(Loc.T("logs.insights.summary", o.Rows.Count, o.Matched.ToString("0", CultureInfo.InvariantCulture), o.Scanned.ToString("0", CultureInfo.InvariantCulture)), Tokens.Type.Label, "Mut"); summary.Tag = "literal";
        var columns = o.Columns.Select((c, i) => new Column<IReadOnlyList<string>>(c, c, r => i < r.Count ? r[i] : "", i == 0 ? 220 : 0, Mono: true, Sort: r => i < r.Count && double.TryParse(r[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0)).ToList();
        var table = new ResourceTable<IReadOnlyList<string>>(Loc.T("logs.insights.results"), columns, r => string.Join('\u0001', r), Context.Settings, "logs.insights", Loc.T("logs.insights.filter")) { EmptyText = Loc.T("logs.insights.none") };
        table.SetItems(o.Rows);
        var export = Ui.Action(Loc.T("kit.export") + " CSV", () => Save(LogsOps.TableToCsv(o.Columns, o.Rows), "insights.csv", "CSV (*.csv)|*.csv"), "Outlined", 0xe2c4);
        host.Children.Add(Container.Create(Loc.T("logs.insights.results"), new StackPanel { Children = { summary, new Border { Height = 8 }, table } }, null, export));
        if (Chart(o) is { } chart) { chart.Margin = new Thickness(0, 12, 0, 0); host.Children.Add(Container.Create(Loc.T("logs.insights.chart"), chart)); }
        return host;
    }

    /// <summary>Bars for the first numeric column against the first text column, when the result has both.</summary>
    private static FrameworkElement? Chart(QueryOutcome o)
    {
        var number = Enumerable.Range(0, o.Columns.Count).FirstOrDefault(i => o.Rows.Count > 0 && o.Rows.All(r => double.TryParse(r[i], NumberStyles.Float, CultureInfo.InvariantCulture, out _)), -1);
        if (number < 0 || o.Columns.Count < 2 || o.Rows.Count == 0 || o.Columns[number].StartsWith('@')) return null;
        var label = Enumerable.Range(0, o.Columns.Count).First(i => i != number);
        var values = o.Rows.Take(20).Select(r => (Label: r[label], Value: double.Parse(r[number], CultureInfo.InvariantCulture))).ToList();
        var max = Math.Max(1, values.Max(v => v.Value));
        var host = new StackPanel();
        foreach (var (text, value) in values)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) }); grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            var l = Ui.Text(text, Tokens.Type.Label, "Tx", mono: true, wrap: false); l.Tag = "literal";
            var track = new Grid { Height = 14, Margin = new Thickness(8, 0, 8, 0) };
            Ui.Paint(new Border(), Border.BackgroundProperty, "S3");
            var back = Ui.Paint(new Border { CornerRadius = new CornerRadius(7) }, Border.BackgroundProperty, "S3");
            var bar = Ui.Paint(new Border { CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Left }, Border.BackgroundProperty, "Accent");
            track.Children.Add(back); track.Children.Add(bar);
            track.SizeChanged += (_, _) => bar.Width = Math.Max(4, track.ActualWidth * value / max);
            var v = Ui.Text(value.ToString("0.##", CultureInfo.InvariantCulture), Tokens.Type.Label, "Dim", mono: true, wrap: false); v.Tag = "literal";
            Grid.SetColumn(track, 1); Grid.SetColumn(v, 2);
            grid.Children.Add(l); grid.Children.Add(track); grid.Children.Add(v);
            host.Children.Add(grid);
        }
        return host;
    }
}
