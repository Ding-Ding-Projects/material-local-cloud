using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Pages.Secrets;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Parameters;

/// <summary>The parameter console: parameters with versions, labels, policies and tags, a guarded reveal, and a read by path.</summary>
[Page("parameters", 39, "par.title", Icon = 0xe8b8)]
public sealed class ParametersPage : ConsolePage
{
    private ListView<ParameterInfo>? _list;
    private List<ParameterInfo> _known = [];
    private string _tab = "general";
    private static readonly Regex NamePattern = new("^([a-zA-Z0-9_.-]+|(/[a-zA-Z0-9_.-]+){1,15})$", RegexOptions.Compiled | RegexOptions.NonBacktracking);

    public override IReadOnlyDictionary<string, Str> Strings => ParametersStrings.All;
    protected override string DefaultSection => "parameters";
    protected override string ProductKey => "par.title";
    private ParametersOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("par.group.params"), [new("parameters", Loc.T("par.nav.params"), _known.Count)]),
        new(Loc.T("par.group.tools"), [new("tree", Loc.T("par.nav.tree"))]),
    ];

    protected override FrameworkElement Section(string key) => key == "tree" ? TreeSection() : ParametersSection();

    // ---- parameters -----------------------------------------------------------------------------------------

    private FrameworkElement ParametersSection()
    {
        Column<ParameterInfo>[] columns =
        [
            new("name", Loc.T("par.col.name"), p => p.Name, 0, IsLink: true),
            new("type", Loc.T("par.col.type"), p => p.Type, 130, Mono: true),
            new("tier", Loc.T("par.col.tier"), p => p.Tier, 110, Mono: true),
            new("version", Loc.T("par.col.version"), p => p.Version.ToString(CultureInfo.InvariantCulture), 90, Mono: true, Sort: p => p.Version),
            new("modified", Loc.T("par.col.modified"), p => K.Time(p.Modified), 170, Mono: true, Sort: p => p.Modified),
            new("desc", Loc.T("kit.description"), p => p.Description, 0, Default: false),
        ];
        _list = new ListView<ParameterInfo>(this, Loc.T("par.nav.params"), columns, p => p.Name, "parameters.list", Loc.T("par.filter"), Loc.T("par.empty"), () => Ops.ListAsync(), Details);
        _list.Table.EmptyAction = (Loc.T("par.create"), CreateParameter);
        _list.Loaded += items => { _known = items.ToList(); NavChanged?.Invoke(); };
        var table = _list.Table;
        table.BulkActions.Add(new(Loc.T("par.act.reveal"), s => Reveal(s[0], null), Single: true));
        table.BulkActions.Add(new(Loc.T("par.act.delete"), s => DeleteParameters(s)));
        table.BulkActions.Add(new(Loc.T("par.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        OnReload(() => _ = _list.ReloadAsync(true));
        _ = _list.ReloadAsync(false);
        var create = Ui.Action(Loc.T("par.create"), CreateParameter, "Filled", 0xe145);
        return Frame(Loc.T("par.nav.params"), Loc.T("par.help"), _list.Split, null, () => Show(Loc.T("par.title"), Ui.Text(Loc.T("par.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private void Reveal(ParameterInfo p, long? version) =>
        RevealDialog.Show(this, version is null ? Loc.T("par.revealTitle", p.Name) : Loc.T("par.ver.revealTitle", version.Value), () => version is null ? Ops.ValueAsync(p.Name, true) : Ops.ValueAsync(p.Name, true, version.Value.ToString(CultureInfo.InvariantCulture)));

    private void DeleteParameters(IReadOnlyList<ParameterInfo> selected)
    {
        var label = selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture);
        _ = Destroy(Loc.T("par.confirm.delete", label), Loc.T("par.confirm.deleteWarn"), selected.Select(p => (Loc.T("par.col.name"), p.Name)).ToList(), () => Ops.DeleteAsync(selected.Select(p => p.Name).ToList()))
            .ContinueWith(async t =>
            {
                if (!t.Result) return;
                Say("good", Loc.T("par.deleted", label));
                await _list!.ReloadAsync(false);
            }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement Details(ParameterInfo p)
    {
        var name = Ui.Heading(p.Name); name.Tag = "literal";
        var tabs = new TabStrip(
        [
            ("general", Loc.T("par.tab.general"), () => GeneralTab(p)), ("versions", Loc.T("par.tab.versions"), () => VersionsTab(p)),
            ("policies", Loc.T("par.tab.policies"), () => PoliciesTab(p)), ("tags", Loc.T("par.tab.tags"), () => TagsTab(p)),
        ], _tab);
        tabs.Changed += k => _tab = k;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(name); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement GeneralTab(ParameterInfo p)
    {
        var rows = new List<(string, string, bool)>
        {
            (Loc.T("par.col.type"), p.Type, true), (Loc.T("par.col.tier"), p.Tier, true), (Loc.T("par.col.version"), p.Version.ToString(CultureInfo.InvariantCulture), true), (Loc.T("par.col.dataType"), p.DataType, true),
            (Loc.T("par.col.modified"), K.Time(p.Modified), true), (Loc.T("par.col.user"), p.ModifiedBy, true), (Loc.T("par.col.key"), p.KeyId, true), (Loc.T("par.col.pattern"), p.AllowedPattern, true), (Loc.T("kit.description"), p.Description, true),
        };
        var reveal = Ui.Action(Loc.T("par.act.reveal"), () => Reveal(p, null), "Filled", 0xe8f4);
        var edit = Ui.Action(Loc.T("par.edit"), () => EditValue(p), "Outlined", 0xe3c9);
        var delete = Ui.Action(Loc.T("par.act.delete"), () => DeleteParameters([p]), "Outlined", 0xe872);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Copyable(Loc.T("kit.name"), p.Name, Context), K.Copyable(Loc.T("kit.arn"), p.Arn, Context), K.Props(rows, 3), K.Buttons(reveal, edit, delete) } };
    }

    private void EditValue(ParameterInfo p)
    {
        var value = K.Code("", Loc.T("par.newValue"), 140);
        if (!p.Secure) _ = Task.Run(async () =>
        {
            try { var v = await new ParametersOps(Client!).ValueAsync(p.Name, false); await Application.Current.Dispatcher.InvokeAsync(() => { if (value.Text.Length == 0) value.Text = v; }); }
            catch (Exception) { }
        });
        Form(Loc.T("par.edit"), K.Field(Loc.T("par.newValue"), value, Loc.T("par.editHint")), Loc.T("kit.save"), async () =>
        {
            if (value.Text.Length == 0) return Loc.T("par.valueBad");
            var v = await Ops.PutAsync(p.Name, p.Type, value.Text, p.Description, p.KeyId, p.Tier == "Advanced" ? "Advanced" : "Standard", p.AllowedPattern, true);
            Say("good", Loc.T("par.versionMade", v));
            return null;
        }, () => _ = _list!.ReloadAndReopenAsync());
    }

    // ---- versions and labels --------------------------------------------------------------------------------

    private FrameworkElement VersionsTab(ParameterInfo p)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Render(List<ParameterVersionInfo> versions)
        {
            host.Children.Clear();
            host.Children.Add(Ui.Muted(Loc.T("par.ver.help")));
            host.Children.Add(new Border { Height = 8 });
            if (versions.Count == 0) host.Children.Add(Ui.Muted(Loc.T("par.ver.none")));
            foreach (var v in versions)
            {
                var version = v;
                var title = Ui.Text(Loc.T("par.ver.line", v.Version) + (v.Version == p.Version ? "  ·  " + Loc.T("par.ver.latest") : ""), Tokens.Type.Body, "Tx", FontWeights.Medium, wrap: false);
                var labels = Ui.Text(v.Labels.Count == 0 ? Loc.T("par.ver.noLabels") : string.Join(", ", v.Labels), Tokens.Type.Label, v.Labels.Count == 0 ? "Dim" : "Accent", mono: v.Labels.Count > 0, wrap: false);
                if (v.Labels.Count > 0) labels.Tag = "literal";
                var when = Ui.Text(K.Time(v.Modified), Tokens.Type.Label, "Mut", mono: true, wrap: false); when.Tag = "literal";
                var buttons = new List<UIElement>
                {
                    Ui.Action(Loc.T("par.ver.reveal"), () => Reveal(p, version.Version), "Outlined", 0xe8f4),
                    Ui.Action(Loc.T("par.ver.label"), () => AddLabel(p, version, Load), "Quiet", 0xe145),
                };
                if (v.Labels.Count > 0) buttons.Add(Ui.Action(Loc.T("par.ver.unlabel"), () => RemoveLabel(p, version, Load), "Quiet", 0xe872));
                var row = Ui.Card(Ui.Column(4, title, labels, when, K.Buttons([.. buttons])), "S2", 12);
                row.Margin = new Thickness(0, 0, 0, 8);
                host.Children.Add(row);
            }
        }
        void Load()
        {
            _ = Task.Run(async () =>
            {
                try { var v = await new ParametersOps(Client!).HistoryAsync(p.Name, false); await Application.Current.Dispatcher.InvokeAsync(() => Render(v)); }
                catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
            });
        }
        Render([]); Load();
        return host;
    }

    private void AddLabel(ParameterInfo p, ParameterVersionInfo v, Action reload)
    {
        var label = K.Line("", Loc.T("par.ver.labelName"));
        Form(Loc.T("par.ver.label"), K.Field(Loc.T("par.ver.labelName"), label, Loc.T("par.ver.labelHint")), Loc.T("kit.add"), async () =>
        {
            var text = label.Text.Trim();
            var refused = await Ops.LabelAsync(p.Name, v.Version, [text]);
            if (refused.Count > 0) return Loc.T("par.ver.labelBad");
            Say("good", Loc.T("par.ver.labelled", text));
            return null;
        }, reload);
    }

    private void RemoveLabel(ParameterInfo p, ParameterVersionInfo v, Action reload)
    {
        var pick = new Drop(v.Labels.Select(l => (l, l)).ToList(), v.Labels[0], Loc.T("par.ver.labelName"), literal: true, minWidth: 240);
        Form(Loc.T("par.ver.unlabel"), K.Field(Loc.T("par.ver.labelName"), pick), Loc.T("kit.remove"), async () =>
        {
            await Ops.UnlabelAsync(p.Name, v.Version, [pick.Value]);
            Say("good", Loc.T("par.ver.unlabelled", pick.Value));
            return null;
        }, reload);
    }

    // ---- policies -------------------------------------------------------------------------------------------

    private FrameworkElement PoliciesTab(ParameterInfo p)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        host.Children.Add(Ui.Muted(Loc.T("par.pol.help"))); host.Children.Add(new Border { Height = 8 });
        if (p.Policies.Count == 0) host.Children.Add(Ui.Muted(Loc.T("par.pol.none")));
        foreach (var (type, text) in p.Policies)
        {
            var title = Ui.Text(type, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); title.Tag = "literal";
            var detail = Ui.Text(text, Tokens.Type.Label, "Mut", mono: true); detail.Tag = "literal";
            var card = Ui.Card(Ui.Column(4, title, detail), "S2", 12); card.Margin = new Thickness(0, 0, 0, 8);
            host.Children.Add(card);
        }
        host.Children.Add(K.Buttons(Ui.Action(Loc.T("par.pol.add"), () => SetExpiration(p), "Outlined", 0xe8b5)));
        return host;
    }

    private void SetExpiration(ParameterInfo p)
    {
        var when = K.Line(DateTimeOffset.UtcNow.AddDays(30).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), Loc.T("par.pol.when")); when.MinWidth = 300;
        Form(Loc.T("par.pol.add"), K.Field(Loc.T("par.pol.when"), when, Loc.T("par.pol.whenHint")), Loc.T("kit.save"), async () =>
        {
            if (!DateTimeOffset.TryParse(when.Text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) || at <= DateTimeOffset.UtcNow) return Loc.T("par.pol.whenBad");
            // A policy is part of a version, so the current value is written again together with it.
            var value = await Ops.ValueAsync(p.Name, true);
            await Ops.PutAsync(p.Name, p.Type, value, p.Description, p.KeyId, "Advanced", p.AllowedPattern, true, null, ParametersOps.ExpirationPolicy(at));
            Say("good", Loc.T("par.pol.set"));
            return null;
        }, () => _ = _list!.ReloadAndReopenAsync());
    }

    // ---- tags -----------------------------------------------------------------------------------------------

    private FrameworkElement TagsTab(ParameterInfo p)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Show(IEnumerable<(string, string)> tags)
        {
            host.Children.Clear();
            var editor = new TagEditor(tags);
            host.Children.Add(editor); host.Children.Add(new Border { Height = 8 });
            host.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(p.Name, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161));
        }
        Show([]);
        _ = Task.Run(async () =>
        {
            try { var t = await new ParametersOps(Client!).TagsAsync(p.Name); await Application.Current.Dispatcher.InvokeAsync(() => Show(t)); }
            catch (Exception) { }
        });
        return host;
    }

    // ---- create wizard --------------------------------------------------------------------------------------

    private void CreateParameter()
    {
        var type = "String";
        var name = K.Line("", Loc.T("par.col.name")); name.MinWidth = 360;
        var description = K.Line("", Loc.T("kit.description"), literal: false); description.MinWidth = 360;
        var key = K.Line("", Loc.T("par.w.key")); key.MinWidth = 360;
        var keyField = K.Field(Loc.T("par.w.key"), key, Loc.T("par.w.keyHint")); keyField.Visibility = Visibility.Collapsed;
        var tier = new Drop(ParametersOps.Tiers.Select(t => (t, t)).ToList(), "Standard", Loc.T("par.w.tier"), literal: true);
        var pattern = K.Line("", Loc.T("par.w.pattern"));
        var value = K.Code("", Loc.T("par.w.value"), 140);
        var tags = new TagEditor(); var review = new StackPanel();
        var segments = Ui.Segments([("String", Loc.T("par.w.string")), ("StringList", Loc.T("par.w.list")), ("SecureString", Loc.T("par.w.secure"))], type, v => { type = v; keyField.Visibility = v == "SecureString" ? Visibility.Visible : Visibility.Collapsed; }, Loc.T("par.w.type"));

        FrameworkElement StepDetails() => new StackPanel { Children = { K.InfoCard(Loc.T("par.w.details"), Loc.T("par.w.detailsInfo")), K.Field(Loc.T("par.col.name"), name), K.Field(Loc.T("par.w.type"), segments), keyField, K.Field(Loc.T("par.w.tier"), tier), K.Field(Loc.T("kit.description"), description) } };
        string? ValidDetails() => NamePattern.IsMatch(name.Text.Trim()) && !Regex.IsMatch(name.Text.Trim().TrimStart('/'), "^(aws|ssm)", RegexOptions.IgnoreCase) ? null : Loc.T("par.w.nameBad");
        FrameworkElement StepValue() => new StackPanel { Children = { K.InfoCard(Loc.T("par.w.value"), Loc.T("par.w.valueInfo")), K.Field(Loc.T("par.w.value"), value), K.Field(Loc.T("par.w.pattern"), pattern, Loc.T("par.w.patternHint")) } };
        string? ValidValue() => value.Text.Length == 0 ? Loc.T("par.w.valueBad") : null;
        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                review.Children.Clear();
                review.Children.Add(K.Props([(Loc.T("par.col.name"), name.Text.Trim(), true), (Loc.T("par.col.type"), type, true), (Loc.T("par.col.tier"), tier.Value, true), (Loc.T("kit.description"), description.Text, false),
                    (Loc.T("par.w.review.value"), Loc.T("par.w.review.hidden", value.Text.Length), false)], 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("kit.review"), Loc.T("kit.reviewHelp"))); host.Children.Add(review); host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium)); host.Children.Add(tags);
            return host;
        }
        Wizard(Loc.T("par.create"), [new(Loc.T("par.w.details"), StepDetails, ValidDetails), new(Loc.T("par.w.value"), StepValue, ValidValue), new(Loc.T("par.w.review"), StepReview)], Loc.T("par.create"), async () =>
        {
            try
            {
                await Ops.PutAsync(name.Text.Trim(), type, value.Text, description.Text, key.Text.Trim(), tier.Value, pattern.Text.Trim(), false, tags.Tags);
                Say("good", Loc.T("par.created", name.Text.Trim()));
                _ = ReloadAndSelect(name.Text.Trim());
                value.Text = "";
                return null;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadAndSelect(string name)
    {
        if (_list is null) { if (CurrentSection != "parameters") Go("parameters"); return; }
        await _list.ReloadAsync(false);
        _list.Table.Activate(name);
    }

    // ---- read by path ---------------------------------------------------------------------------------------

    private FrameworkElement TreeSection()
    {
        var path = K.Line("/", Loc.T("par.tree.path")); path.MinWidth = 320;
        var recursive = K.Check(Loc.T("par.tree.recursive"), true);
        var decrypt = K.Check(Loc.T("par.tree.decrypt"), false);
        var results = new StackPanel();
        var run = Ui.Action(Loc.T("par.tree.run"), async () =>
        {
            var text = path.Text.Trim();
            if (!text.StartsWith('/')) { Say("warn", Loc.T("par.tree.bad")); return; }
            List<PathRow> rows = [];
            if (!await Do(async () => rows = await Ops.ByPathAsync(text, recursive.IsChecked == true, decrypt.IsChecked == true))) return;
            results.Children.Clear();
            results.Children.Add(Ui.Muted(Loc.T("par.tree.count", rows.Count)));
            if (rows.Count == 0) results.Children.Add(Ui.Muted(Loc.T("par.tree.none")));
            foreach (var r in rows)
            {
                var n = Ui.Text(r.Name, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); n.Tag = "literal";
                var v = Ui.Text(r.Value, Tokens.Type.Label, "Mut", mono: true); v.Tag = "literal";
                var meta = Ui.Text(r.Type + "  ·  v" + r.Version.ToString(CultureInfo.InvariantCulture), Tokens.Type.Label, "Dim", mono: true, wrap: false); meta.Tag = "literal";
                var card = Ui.Card(Ui.Column(2, n, meta, v), "S2", 12); card.Margin = new Thickness(0, 6, 0, 0);
                results.Children.Add(card);
            }
        }, "Filled", 0xe8b6);
        var body = Ui.Card(new StackPanel { Children = { Ui.Muted(Loc.T("par.tree.help")), new Border { Height = 12 }, K.Field(Loc.T("par.tree.path"), path), recursive, decrypt, new Border { Height = 8 }, K.Buttons(run), results } }, "S1", 16);
        return Frame(Loc.T("par.nav.tree"), Loc.T("par.tree.help"), body);
    }
}
