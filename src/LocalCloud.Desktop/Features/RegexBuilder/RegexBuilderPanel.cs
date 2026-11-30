using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>Independent regex state per owning search: pattern, flags, sample and the rest never leak between fields.</summary>
public static class RegexOwners
{
    private static readonly Dictionary<string, (RegexFieldState State, string[] Pattern)> Table = new(StringComparer.Ordinal);
    public static RegexFieldState State(string owner) => Entry(owner).State;
    public static string Pattern(string owner) => Entry(owner).Pattern[0];
    public static void SetPattern(string owner, string pattern) => Entry(owner).Pattern[0] = pattern;
    public static IReadOnlyCollection<string> Known => Table.Keys;
    private static (RegexFieldState State, string[] Pattern) Entry(string owner)
    {
        if (!Table.TryGetValue(owner, out var e)) Table[owner] = e = (new RegexFieldState(), [""]);
        return e;
    }
}

/// <summary>The full builder for one owning search: test, explain, replace, convert, library, history, flavours, diagnostics.</summary>
internal sealed class RegexBuilderPanel
{
    private readonly string _owner;
    private readonly Action<string> _applied;
    private readonly Action<string, string> _notify;
    private TextBox _pattern = null!, _sample = null!;
    private TextBlock _summary = null!, _engine = null!;
    private TextBox _matches = null!;
    private CancellationTokenSource? _cts;

    public RegexBuilderPanel(string owner, Action<string> applied, Action<string, string> notify) { _owner = owner; _applied = applied; _notify = notify; }

    private RegexFieldState S => RegexOwners.State(_owner);

    public FrameworkElement Build()
    {
        _pattern = FeatureUi.Area(Loc.T("rx.pattern"), RegexOwners.Pattern(_owner), 56);
        _pattern.TextChanged += (_, _) => { RegexOwners.SetPattern(_owner, _pattern.Text); Evaluate(); };
        var flags = new WrapPanel();
        foreach (var (name, inline, desc) in RegexBuilderFlags.All)
        {
            var n = name;
            var t = new ToggleButton { Content = name + " (" + inline + ")", IsChecked = S.Flags.Get(name), Style = (Style)Application.Current.FindResource("Choice"), ToolTip = desc, Margin = new Thickness(0, 0, 6, 6) };
            System.Windows.Automation.AutomationProperties.SetName(t, Loc.T("rx.flag") + ": " + name);
            t.Click += (_, _) => { S.Flags = S.Flags.With(n, t.IsChecked == true); Evaluate(); };
            t.Tag = "literal";
            flags.Children.Add(t);
        }
        _engine = FeatureUi.Status(); _summary = FeatureUi.Status();
        _sample = FeatureUi.Area(Loc.T("rx.sample"), S.Sample, 120);
        _sample.TextChanged += (_, _) => { S.Sample = _sample.Text; Evaluate(); };
        _matches = FeatureUi.Area(Loc.T("rx.matches"), "", 100, true);
        var apply = Ui.Action(Loc.T("rx.apply"), () => { S.Recent.Add(_pattern.Text, S.Flags); _applied(_pattern.Text); _notify(Loc.T("rx.applied"), "info"); }, "Filled");
        var escape = Ui.Action(Loc.T("rx.escape"), () => _pattern.Text = RegexBuilderEngine.EscapeLiteral(_pattern.Text), "Outlined");
        var tabs = FeatureUi.Tabs(Loc.T("rx.tabs"),
            (Loc.T("rx.test"), () => new StackPanel { Children = { FeatureUi.Field(Loc.T("rx.sample"), _sample), _summary, FeatureUi.Field(Loc.T("rx.matches"), _matches) } }),
            (Loc.T("rx.cases"), Cases), (Loc.T("rx.explain"), Explain), (Loc.T("rx.replace"), Replace), (Loc.T("rx.split"), Split),
            (Loc.T("rx.convert"), Convert), (Loc.T("rx.library"), Library), (Loc.T("rx.history"), History),
            (Loc.T("rx.flavours"), Flavours), (Loc.T("rx.diagnose"), Diagnose));
        var root = new StackPanel { Children = { FeatureUi.Field(Loc.T("rx.pattern"), _pattern), flags, _engine, FeatureUi.Buttons(apply, escape), tabs } };
        Evaluate();
        return root;
    }

    private void Evaluate()
    {
        if (_summary is null || _pattern is null) return;
        _cts?.Cancel(); _cts = new CancellationTokenSource();
        var ev = RegexBuilderEngine.Evaluate(_pattern.Text, S.Flags, _sample?.Text ?? "", _cts.Token);
        _engine.Text = _pattern.Text.Length == 0 ? "" : ev.Valid ? Loc.T("rx.engine") + ": " + ev.Engine : (ev.Error ?? "");
        _summary.Text = _pattern.Text.Length == 0 ? Loc.T("rx.empty") : ev.Summary();
        var sb = new StringBuilder();
        foreach (var m in ev.Matches.Take(200))
        {
            sb.Append('#').Append(m.Index).Append(": ").AppendLine(m.Value);
            foreach (var g in m.Groups.Where(g => g.Success)) sb.Append("    ").Append(g.Name).Append(" = ").AppendLine(g.Value);
        }
        _matches.Text = sb.ToString();
    }

    private FrameworkElement Cases()
    {
        var box = FeatureUi.Area(Loc.T("rx.casesBox"), S.TestCases, 100); var res = FeatureUi.Area(Loc.T("rx.results"), "", 80, true);
        void Run() { S.TestCases = box.Text; var r = RegexBuilderOperations.RunSuite(_pattern.Text, S.Flags, box.Text); res.Text = !r.Valid ? r.Error ?? "" : string.Join("\n", r.ParseProblems.Concat(r.Results.Select(x => (x.Passed ? "PASS " : "FAIL ") + (x.Case.ExpectMatch ? "+ " : "- ") + x.Case.Input))) + $"\n{r.Passed}/{r.Results.Count}"; }
        box.TextChanged += (_, _) => Run();
        return new StackPanel { Children = { Ui.Muted(Loc.T("rx.casesHelp")), box, res } };
    }

    private FrameworkElement Explain()
    {
        var box = FeatureUi.Area(Loc.T("rx.explain"), "", 160, true);
        void Fill()
        {
            var sb = new StringBuilder();
            void Walk(IEnumerable<RegexExplainNode> nodes, int depth) { foreach (var n in nodes) { sb.Append(' ', depth * 2).Append(n.Text).Append("   ").AppendLine(n.Description); Walk(n.Children, depth + 1); } }
            Walk(RegexExplainer.Explain(_pattern.Text, S.Flags), 0); box.Text = sb.ToString();
        }
        var refresh = Ui.Action(Loc.T("rx.refresh"), Fill, "Outlined");
        Fill();
        return new StackPanel { Children = { Ui.Muted(Loc.T("rx.explainNote")), FeatureUi.Buttons(refresh), box } };
    }

    private FrameworkElement Replace()
    {
        var rep = FeatureUi.Area(Loc.T("rx.replacement"), S.Replacement, 56); var outBox = FeatureUi.Area(Loc.T("rx.output"), "", 120, true); var info = FeatureUi.Status();
        void Run()
        {
            S.Replacement = rep.Text;
            var r = RegexBuilderEngine.Replace(_pattern.Text, S.Flags, _sample.Text, rep.Text);
            outBox.Text = r.Valid ? r.Output : ""; info.Text = r.Valid ? Loc.T("rx.replaced", r.Replacements) : r.Error ?? "";
        }
        rep.TextChanged += (_, _) => Run();
        var go = Ui.Action(Loc.T("rx.refresh"), Run, "Outlined"); Run();
        return new StackPanel { Children = { FeatureUi.Field(Loc.T("rx.replacement"), rep), FeatureUi.Buttons(go), info, outBox } };
    }

    private FrameworkElement Split()
    {
        var outBox = FeatureUi.Area(Loc.T("rx.pieces"), "", 140, true);
        void Run() { var r = RegexBuilderOperations.Split(_pattern.Text, S.Flags, _sample.Text); outBox.Text = r.Valid ? string.Join("\n", r.Pieces.Select((p, i) => $"[{i}] {p}")) : r.Error ?? ""; }
        Run(); return new StackPanel { Children = { FeatureUi.Buttons(Ui.Action(Loc.T("rx.refresh"), Run, "Outlined")), outBox } };
    }

    private FrameworkElement Convert()
    {
        var target = FeatureUi.Combo(Loc.T("rx.target"), RegexConverter.Targets, "C# verbatim string");
        var kind = FeatureUi.Combo(Loc.T("rx.kind"), Enum.GetNames<RegexCodeKind>(), "Matches");
        var outBox = FeatureUi.Area(Loc.T("rx.output"), "", 140, true); var notes = FeatureUi.Status();
        void Run()
        {
            var c = RegexConverter.Convert((string)target.SelectedItem, _pattern.Text, S.Flags, Enum.Parse<RegexCodeKind>((string)kind.SelectedItem), S.Replacement);
            outBox.Text = c.Text; notes.Text = (c.Lossy ? Loc.T("rx.lossy") + " " : "") + string.Join(" ", c.Notes);
        }
        target.SelectionChanged += (_, _) => Run(); kind.SelectionChanged += (_, _) => Run(); Run();
        return new StackPanel { Children = { FeatureUi.Buttons(target, kind, Ui.Action(Loc.T("rx.copy"), () => Ui.CopyToClipboard(outBox.Text), "Outlined")), notes, outBox } };
    }

    private FrameworkElement Library()
    {
        var list = new StackPanel();
        foreach (var s in RegexBuilderLibrary.Snippets)
        {
            var sn = s;
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = Ui.Text(sn.Name + " - " + sn.Description, Tokens.Type.Label, "Tx"); text.Tag = "literal";
            var use = Ui.Action(Loc.T("rx.use"), () => { _pattern.Text = sn.Pattern; _sample.Text = sn.Example; }, "Tonal", name: Loc.T("rx.use") + " " + sn.Name);
            Grid.SetColumn(use, 1); row.Children.Add(text); row.Children.Add(use); list.Children.Add(row);
        }
        var saved = new StackPanel(); var name = Ui.Input("", Loc.T("rx.saveName"));
        void Refresh()
        {
            saved.Children.Clear();
            foreach (var p in RegexPatternStore.Load(RegexPatternStore.DefaultPath))
            {
                var sp = p; var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                var label = Ui.Text(sp.Name + "  " + sp.Pattern, wrap: false); label.Tag = "literal"; label.MaxWidth = 420; label.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(label);
                row.Children.Add(Ui.Action(Loc.T("rx.use"), () => { _pattern.Text = sp.Pattern; S.Flags = sp.Flags; }, "Tonal", name: Loc.T("rx.use") + " " + sp.Name));
                row.Children.Add(Ui.Action(Loc.T("rx.delete"), () => { RegexPatternStore.Save(RegexPatternStore.DefaultPath, RegexPatternStore.Remove(RegexPatternStore.Load(RegexPatternStore.DefaultPath), sp.Name)); Refresh(); }, "Quiet", name: Loc.T("rx.delete") + " " + sp.Name));
                saved.Children.Add(row);
            }
        }
        var save = Ui.Action(Loc.T("rx.save"), () =>
        {
            if (name.Text.Trim().Length == 0 || !RegexBuilderEngine.Validate(_pattern.Text, S.Flags).Valid) { _notify(Loc.T("rx.saveRefused"), "warn"); return; }
            RegexPatternStore.Save(RegexPatternStore.DefaultPath, RegexPatternStore.Add(RegexPatternStore.Load(RegexPatternStore.DefaultPath), new RegexSavedPattern(name.Text.Trim(), _pattern.Text, S.Flags, DateTimeOffset.Now))); Refresh();
        }, "Filled");
        Refresh();
        return new StackPanel { Children = { Ui.Heading(Loc.T("rx.snippets")), list, Ui.Heading(Loc.T("rx.saved")), FeatureUi.Buttons(name, save), saved } };
    }

    private FrameworkElement History()
    {
        var list = new StackPanel(); var name = Ui.Input("", Loc.T("rx.saveName"));
        void Refresh()
        {
            list.Children.Clear();
            foreach (var e in RegexExperimentStore.Load(RegexExperimentStore.DefaultPath))
            {
                var ex = e; var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
                var label = Ui.Text(ex.Name + "  " + ex.Pattern, wrap: false); label.Tag = "literal"; label.MaxWidth = 420; label.Margin = new Thickness(0, 0, 8, 0);
                row.Children.Add(label);
                row.Children.Add(Ui.Action(Loc.T("rx.use"), () => { _pattern.Text = ex.Pattern; S.Flags = ex.Flags; _sample.Text = ex.Sample; S.Replacement = ex.Replacement; S.TestCases = ex.TestCases; }, "Tonal", name: Loc.T("rx.use") + " " + ex.Name));
                row.Children.Add(Ui.Action(Loc.T("rx.delete"), () => { RegexExperimentStore.Save(RegexExperimentStore.DefaultPath, RegexExperimentStore.Remove(RegexExperimentStore.Load(RegexExperimentStore.DefaultPath), ex.Id)); Refresh(); }, "Quiet", name: Loc.T("rx.delete") + " " + ex.Name));
                list.Children.Add(row);
            }
        }
        var save = Ui.Action(Loc.T("rx.save"), () =>
        {
            RegexExperimentStore.Save(RegexExperimentStore.DefaultPath, RegexExperimentStore.Add(RegexExperimentStore.Load(RegexExperimentStore.DefaultPath), RegexExperimentStore.Create(name.Text.Trim().Length == 0 ? "Experiment" : name.Text.Trim(), _pattern.Text, S.Flags, _sample.Text, S.Replacement, S.TestCases))); Refresh();
        }, "Filled");
        Refresh();
        var recent = new StackPanel();
        foreach (var r in S.Recent.Items) { var rr = r; var b = Ui.Link(rr, () => _pattern.Text = rr); b.Tag = "literal"; recent.Children.Add(b); }
        return new StackPanel { Children = { Ui.Heading(Loc.T("rx.experiments")), FeatureUi.Buttons(name, save), list, Ui.Heading(Loc.T("rx.recent")), recent } };
    }

    private FrameworkElement Flavours()
    {
        var box = FeatureUi.Area(Loc.T("rx.flavours"), "", 200, true);
        void Run() => box.Text = RegexFlavors.ToText(_pattern.Text, S.Flags);
        Run(); return new StackPanel { Children = { Ui.Muted(Loc.T("rx.flavourNote")), FeatureUi.Buttons(Ui.Action(Loc.T("rx.refresh"), Run, "Outlined")), box } };
    }

    private FrameworkElement Diagnose()
    {
        var box = FeatureUi.Area(Loc.T("rx.diagnose"), "", 180, true);
        void Run()
        {
            var sb = new StringBuilder(RegexDiagnostics.StepCountNotice).AppendLine().AppendLine();
            foreach (var d in RegexDiagnostics.Analyze(_pattern.Text, S.Flags)) sb.AppendLine(d.Message);
            var b = RegexDiagnostics.Benchmark(_pattern.Text, S.Flags, _sample.Text);
            if (b.Valid) { foreach (var r in b.Rows) sb.AppendLine(r.Format()); sb.AppendLine(b.Verdict); } else sb.AppendLine(b.Error);
            box.Text = sb.ToString();
        }
        return new StackPanel { Children = { FeatureUi.Buttons(Ui.Action(Loc.T("rx.run"), Run, "Filled")), box } };
    }
}
