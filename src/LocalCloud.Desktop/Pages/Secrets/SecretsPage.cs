using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Secrets;

/// <summary>The secrets console: secrets with versions, rotation, policy and tags, a guarded reveal, and a password generator.</summary>
[Page("secrets", 38, "sec.title", Icon = 0xe897)]
public sealed partial class SecretsPage : ConsolePage
{
    private ListView<SecretInfo>? _secrets;
    private List<SecretInfo> _known = [];
    private string _tab = "general";

    public override IReadOnlyDictionary<string, Str> Strings => SecretsStrings.All;
    protected override string DefaultSection => "secrets";
    protected override string ProductKey => "sec.title";
    private SecretsOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("sec.group.secrets"), [new("secrets", Loc.T("sec.nav.secrets"), _known.Count)]),
        new(Loc.T("sec.group.tools"), [new("tools", Loc.T("sec.nav.tools"))]),
    ];

    protected override FrameworkElement Section(string key) => key == "tools" ? ToolsSection() : SecretsSection();

    // ---- secrets --------------------------------------------------------------------------------------------

    private FrameworkElement SecretsSection()
    {
        Column<SecretInfo>[] columns =
        [
            new("name", Loc.T("sec.col.name"), s => s.Name, 0, IsLink: true),
            new("state", Loc.T("sec.col.state"), s => s.State, 150, Cell: s => K.State(s.State)),
            new("rotation", Loc.T("sec.col.rotation"), s => s.RotationEnabled ? Loc.T("sec.rot.on") : Loc.T("sec.rot.off"), 110, LiteralText: false),
            new("changed", Loc.T("sec.col.changed"), s => K.Time(s.Changed), 170, Mono: true, Sort: s => s.Changed),
            new("accessed", Loc.T("sec.col.accessed"), s => K.Time(s.Accessed), 170, Mono: true, Default: false, Sort: s => s.Accessed),
            new("created", Loc.T("kit.created"), s => K.Time(s.Created), 170, Mono: true, Default: false, Sort: s => s.Created),
            new("desc", Loc.T("kit.description"), s => s.Description, 0, Default: false),
        ];
        _secrets = new ListView<SecretInfo>(this, Loc.T("sec.nav.secrets"), columns, s => s.Name, "secrets.list", Loc.T("sec.filter"), Loc.T("sec.empty"), LoadSecrets, Details);
        _secrets.Table.EmptyAction = (Loc.T("sec.create"), CreateSecret);
        _secrets.Loaded += list => { _known = list.ToList(); NavChanged?.Invoke(); };
        var table = _secrets.Table;
        table.BulkActions.Add(new(Loc.T("sec.act.reveal"), s => RevealCurrent(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("sec.act.delete"), s => DeleteSecret(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("sec.act.restore"), s => _ = Restore(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("sec.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        OnReload(() => _ = _secrets.ReloadAsync(true));
        _ = _secrets.ReloadAsync(false);
        var create = Ui.Action(Loc.T("sec.create"), CreateSecret, "Filled", 0xe145);
        return Frame(Loc.T("sec.nav.secrets"), Loc.T("sec.help"), _secrets.Split, null, () => Show(Loc.T("sec.title"), Ui.Text(Loc.T("sec.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private Task<List<SecretInfo>> LoadSecrets() => Ops.ListAsync();

    private void RevealCurrent(SecretInfo s)
    {
        if (s.Deleted) { Say("warn", Loc.T("sec.pendingNote", K.Time(s.DeletionDate))); return; }
        RevealDialog.Show(this, Loc.T("sec.revealTitle", s.Name), async () => (await Ops.GetValueAsync(s.Name)).Text);
    }

    private async Task Restore(SecretInfo s)
    {
        if (await Do(() => Ops.RestoreAsync(s.Name), Loc.T("sec.restored", s.Name))) await _secrets!.ReloadAndReopenAsync();
    }

    private void DeleteSecret(SecretInfo s)
    {
        var days = K.Line("30", Loc.T("sec.window"));
        var force = K.Check(Loc.T("sec.force"), false, on => days.IsEnabled = !on);
        var body = new StackPanel { Children = { K.Field(Loc.T("sec.window"), days, Loc.T("sec.windowHint")), force } };
        Form(Loc.T("sec.deleteTitle"), body, Loc.T("wiz.next"), () => Task.FromResult(force.IsChecked == true || int.TryParse(days.Text.Trim(), out var d) && d is >= 7 and <= 30 ? null : Loc.T("sec.windowBad")), () =>
        {
            var forced = force.IsChecked == true;
            _ = int.TryParse(days.Text.Trim(), out var d);
            _ = Destroy(Loc.T("sec.confirm.delete", s.Name), forced ? Loc.T("sec.confirm.forceWarn") : Loc.T("sec.confirm.deleteWarn", d),
                [(Loc.T("sec.col.name"), s.Name), (Loc.T("sec.deleting"), forced ? Loc.T("kit.none") : d.ToString(CultureInfo.InvariantCulture))], () => Ops.DeleteAsync(s.Name, d, forced))
                .ContinueWith(async t =>
                {
                    if (!t.Result) return;
                    Say("good", Loc.T(forced ? "sec.erased" : "sec.deleted", s.Name));
                    await _secrets!.ReloadAsync(false);
                }, TaskScheduler.FromCurrentSynchronizationContext());
        });
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement Details(SecretInfo s)
    {
        var name = Ui.Heading(s.Name); name.Tag = "literal";
        var head = Ui.Row(name, new Border { Width = 10 }, K.State(s.State));
        var tabs = new TabStrip(
        [
            ("general", Loc.T("sec.tab.general"), () => GeneralTab(s)), ("versions", Loc.T("sec.tab.versions"), () => VersionsTab(s)), ("rotation", Loc.T("sec.tab.rotation"), () => RotationTab(s)),
            ("policy", Loc.T("sec.tab.policy"), () => PolicyTab(s)), ("tags", Loc.T("sec.tab.tags"), () => TagsTab(s)),
        ], _tab);
        tabs.Changed += k => _tab = k;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(head); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement GeneralTab(SecretInfo s)
    {
        var rows = new List<(string, string, bool)>
        {
            (Loc.T("sec.col.key"), s.KeyId.Length > 0 ? s.KeyId : Loc.T("sec.defaultKey"), s.KeyId.Length > 0), (Loc.T("kit.created"), K.Time(s.Created), true), (Loc.T("sec.col.changed"), K.Time(s.Changed), true),
            (Loc.T("sec.col.accessed"), K.Time(s.Accessed), true), (Loc.T("kit.description"), s.Description, true),
        };
        var note = s.Deleted ? K.Notice("warn", Loc.T("sec.pendingNote", K.Time(s.DeletionDate))) : new Border();
        var reveal = Ui.Action(Loc.T("sec.act.reveal"), () => RevealCurrent(s), "Filled", 0xe8f4);
        var edit = Ui.Action(Loc.T("sec.edit"), () => EditDetails(s), "Outlined", 0xe3c9);
        var delete = Ui.Action(s.Deleted ? Loc.T("sec.act.restore") : Loc.T("sec.act.delete"), () => { if (s.Deleted) _ = Restore(s); else DeleteSecret(s); }, "Outlined", s.Deleted ? 0xe929 : 0xe872);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { note, K.Copyable(Loc.T("kit.name"), s.Name, Context), K.Copyable(Loc.T("kit.arn"), s.Arn, Context), K.Props(rows, 3), K.Buttons(reveal, edit, delete) } };
    }

    private void EditDetails(SecretInfo s)
    {
        var description = K.Line(s.Description, Loc.T("kit.description"), literal: false); description.MinWidth = 360;
        var key = K.Line("", Loc.T("sec.editKey")); key.MinWidth = 360;
        var body = new StackPanel { Children = { K.Field(Loc.T("kit.description"), description), K.Field(Loc.T("sec.editKey"), key, Loc.T("sec.keyHint")) } };
        Form(Loc.T("sec.edit"), body, Loc.T("kit.save"), async () =>
        {
            await Ops.UpdateAsync(s.Name, description.Text, key.Text.Trim().Length == 0 ? null : key.Text.Trim());
            Say("good", Loc.T("sec.saved", s.Name));
            return null;
        }, () => _ = _secrets!.ReloadAndReopenAsync());
    }

    // ---- versions -------------------------------------------------------------------------------------------

    private FrameworkElement VersionsTab(SecretInfo s)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Render(List<VersionInfo> versions)
        {
            host.Children.Clear();
            host.Children.Add(Ui.Muted(Loc.T("sec.ver.help")));
            host.Children.Add(new Border { Height = 8 });
            if (versions.Count == 0) host.Children.Add(Ui.Muted(Loc.T("sec.ver.none")));
            var current = versions.FirstOrDefault(v => v.Stages.Contains("AWSCURRENT"));
            foreach (var v in versions)
            {
                var version = v;
                var id = Ui.Text(v.Id, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); id.Tag = "literal";
                var stages = Ui.Text(v.Stages.Count == 0 ? Loc.T("sec.ver.unlabelled") : string.Join(", ", v.Stages), Tokens.Type.Label, v.Stages.Count == 0 ? "Dim" : "Accent", mono: v.Stages.Count > 0, wrap: false);
                if (v.Stages.Count > 0) stages.Tag = "literal";
                var when = Ui.Text(K.Time(v.Created), Tokens.Type.Label, "Mut", mono: true, wrap: false); when.Tag = "literal";
                var buttons = new List<UIElement>
                {
                    Ui.Action(Loc.T("sec.ver.reveal"), () => RevealDialog.Show(this, Loc.T("sec.ver.revealTitle", version.Id[..Math.Min(8, version.Id.Length)]), async () => (await Ops.GetValueAsync(s.Name, versionId: version.Id)).Text), "Outlined", 0xe8f4),
                    Ui.Action(Loc.T("sec.ver.label"), () => AddLabel(s, version, Load), "Quiet", 0xe145),
                };
                if (!v.Stages.Contains("AWSCURRENT") && current is not null)
                    buttons.Insert(1, Ui.Action(Loc.T("sec.ver.current"), async () =>
                    {
                        if (await Do(() => Ops.MoveStageAsync(s.Name, "AWSCURRENT", version.Id, current.Id), Loc.T("sec.ver.made", version.Id[..Math.Min(8, version.Id.Length)]))) Load();
                    }, "Quiet", 0xe5d5));
                if (v.Stages.Any(st => !SecretsOps.Stages.Contains(st)))
                    buttons.Add(Ui.Action(Loc.T("sec.ver.unlabel"), () => RemoveLabel(s, version, Load), "Quiet", 0xe872));
                var row = Ui.Card(Ui.Column(4, id, stages, when, K.Buttons([.. buttons])), "S2", 12);
                row.Margin = new Thickness(0, 0, 0, 8);
                host.Children.Add(row);
            }
            host.Children.Add(K.Buttons(Ui.Action(Loc.T("sec.ver.add"), () => AddVersion(s, Load), "Filled", 0xe145)));
        }
        void Load()
        {
            _ = Task.Run(async () =>
            {
                try { var v = await new SecretsOps(Client!).VersionsAsync(s.Name); await Application.Current.Dispatcher.InvokeAsync(() => Render(v)); }
                catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
            });
        }
        Render([]); Load();
        return host;
    }

    private void AddVersion(SecretInfo s, Action reload)
    {
        var value = K.Code("", Loc.T("sec.ver.value"), 140);
        Form(Loc.T("sec.ver.add"), K.Field(Loc.T("sec.ver.value"), value), Loc.T("kit.add"), async () =>
        {
            if (value.Text.Length == 0) return Loc.T("sec.w.valueBad");
            await Ops.PutValueAsync(s.Name, value.Text);
            Say("good", Loc.T("sec.ver.added"));
            return null;
        }, () => { reload(); _ = _secrets!.ReloadAsync(true, true); });
    }

    private void AddLabel(SecretInfo s, VersionInfo v, Action reload)
    {
        var label = K.Line("", Loc.T("sec.ver.labelName"));
        Form(Loc.T("sec.ver.label"), K.Field(Loc.T("sec.ver.labelName"), label), Loc.T("kit.add"), async () =>
        {
            var text = label.Text.Trim();
            if (text.Length is < 1 or > 256) return Loc.T("sec.ver.labelBad");
            // A label sits on one version; when another version holds it the request must name that version.
            var holder = (await Ops.VersionsAsync(s.Name)).FirstOrDefault(x => x.Stages.Contains(text) && x.Id != v.Id);
            await Ops.MoveStageAsync(s.Name, text, v.Id, holder?.Id);
            Say("good", Loc.T("sec.ver.labelled", text));
            return null;
        }, reload);
    }

    private void RemoveLabel(SecretInfo s, VersionInfo v, Action reload)
    {
        var custom = v.Stages.Where(st => !SecretsOps.Stages.Contains(st)).ToList();
        if (custom.Count == 0) { Say("info", Loc.T("sec.ver.noCustom")); return; }
        var pick = new Drop(custom.Select(c => (c, c)).ToList(), custom[0], Loc.T("sec.ver.labelName"), literal: true, minWidth: 240);
        Form(Loc.T("sec.ver.unlabel"), K.Field(Loc.T("sec.ver.labelName"), pick), Loc.T("kit.remove"), async () =>
        {
            await Ops.MoveStageAsync(s.Name, pick.Value, null, v.Id);
            Say("good", Loc.T("sec.ver.unlabelled2", pick.Value));
            return null;
        }, reload);
    }

    // ---- rotation -------------------------------------------------------------------------------------------

    private FrameworkElement RotationTab(SecretInfo s)
    {
        var function = K.Line(s.RotationFunction, Loc.T("sec.rot.function")); function.MinWidth = 420;
        var days = K.Line((s.RotationDays ?? 0).ToString(CultureInfo.InvariantCulture), Loc.T("sec.rot.days"));
        var rows = new List<(string, string, bool)>
        {
            (Loc.T("sec.rot.state"), s.RotationEnabled ? Loc.T("sec.rot.on") : Loc.T("sec.rot.off"), false), (Loc.T("sec.rot.last"), K.Time(s.LastRotated), true), (Loc.T("sec.rot.next"), s.RotationEnabled ? K.Time(s.NextRotation) : "-", true),
        };
        bool Valid(out int d)
        {
            d = 0;
            if (function.Text.Trim().Length == 0) { Say("warn", Loc.T("sec.rot.functionBad")); return false; }
            if (!int.TryParse(days.Text.Trim(), out d) || d is < 0 or > 1000) { Say("warn", Loc.T("sec.rot.daysBad")); return false; }
            return true;
        }
        var save = Ui.Action(Loc.T("sec.rot.save"), async () =>
        {
            if (!Valid(out var d)) return;
            if (await Do(() => Ops.RotateAsync(s.Name, function.Text.Trim(), d, false), Loc.T("sec.rot.saved"))) await _secrets!.ReloadAndReopenAsync();
        }, "Filled", 0xe161);
        var now = Ui.Action(Loc.T("sec.rot.now"), async () =>
        {
            if (!Valid(out var d)) return;
            if (await Do(() => Ops.RotateAsync(s.Name, function.Text.Trim(), d, true), Loc.T("sec.rot.started"))) await _secrets!.ReloadAndReopenAsync();
        }, "Outlined", 0xe5d5);
        var stop = Ui.Action(Loc.T("sec.rot.stop"), async () =>
        {
            if (await Do(() => Ops.CancelRotationAsync(s.Name), Loc.T("sec.rot.stopped"))) await _secrets!.ReloadAndReopenAsync();
        }, "Quiet", 0xe047);
        stop.IsEnabled = s.RotationEnabled;
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("sec.rot.help")), new Border { Height = 8 }, K.Props(rows, 3), K.Divider(), K.Field(Loc.T("sec.rot.function"), function), K.Field(Loc.T("sec.rot.days"), days, Loc.T("sec.rot.daysHint")), K.Buttons(save, now, stop) } };
    }

    // ---- policy ---------------------------------------------------------------------------------------------

    private FrameworkElement PolicyTab(SecretInfo s)
    {
        var template = new System.Text.Json.Nodes.JsonObject
        {
            ["Version"] = "2012-10-17",
            ["Statement"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["Effect"] = "Allow", ["Principal"] = new System.Text.Json.Nodes.JsonObject { ["AWS"] = $"arn:aws:iam::{Account}:root" },
                ["Action"] = "secretsmanager:GetSecretValue", ["Resource"] = "*",
            }),
        }.ToJsonString();
        var editor = new PolicyEditor(Loc.T("sec.tab.policy"), "", PolicyKind.Resource, [(Loc.T("sec.pol.template"), template)]);
        var block = K.Check(Loc.T("sec.pol.block"), true);
        _ = Task.Run(async () =>
        {
            try
            {
                var p = await new SecretsOps(Client!).PolicyAsync(s.Name);
                await Application.Current.Dispatcher.InvokeAsync(() => editor.Text = p.Length == 0 ? "" : K.Pretty(p));
            }
            catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
        });
        var check = Ui.Action(Loc.T("sec.pol.check"), async () =>
        {
            if (editor.Check() > 0) { Say("warn", Loc.T("sec.pol.errors")); return; }
            try
            {
                var findings = await Ops.ValidatePolicyAsync(s.Name, K.Compact(editor.Text));
                if (findings.Count == 0) Say("good", Loc.T("sec.pol.passed"));
                foreach (var f in findings) Say("warn", f);
            }
            catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
        }, "Outlined", 0xe86c);
        var save = Ui.Action(Loc.T("sec.pol.save"), async () =>
        {
            if (editor.Text.Trim().Length == 0 || editor.Check() > 0) { Say("warn", Loc.T("sec.pol.errors")); return; }
            await Do(() => Ops.SetPolicyAsync(s.Name, K.Compact(editor.Text), block.IsChecked == true), Loc.T("sec.pol.saved"));
        }, "Filled", 0xe161);
        var remove = Ui.Action(Loc.T("sec.pol.remove"), async () =>
        {
            var ok = await Destroy(Loc.T("sec.confirm.polRemove"), Loc.T("sec.confirm.polRemoveWarn"), [(Loc.T("sec.col.name"), s.Name)], () => Ops.DeletePolicyAsync(s.Name));
            if (ok) { editor.Text = ""; Say("good", Loc.T("sec.pol.removed")); }
        }, "Quiet", 0xe872);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("sec.pol.help")), new Border { Height = 8 }, editor, new Border { Height = 8 }, block, K.Buttons(save, check, remove) } };
    }

    // ---- tags -----------------------------------------------------------------------------------------------

    private FrameworkElement TagsTab(SecretInfo s)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var editor = new TagEditor(s.Tags);
        host.Children.Add(editor); host.Children.Add(new Border { Height = 8 });
        host.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () =>
        {
            if (await Do(() => Ops.SetTagsAsync(s.Name, s, editor.Tags.ToList()), Loc.T("kit.tagsSaved"))) await _secrets!.ReloadAsync(true, true);
        }, "Filled", 0xe161));
        return host;
    }

    // ---- create wizard --------------------------------------------------------------------------------------

    private void CreateSecret()
    {
        var name = K.Line("", Loc.T("sec.col.name")); name.MinWidth = 360;
        var description = K.Line("", Loc.T("kit.description"), literal: false); description.MinWidth = 360;
        var key = K.Line("", Loc.T("sec.editKey")); key.MinWidth = 360;
        var value = K.Code("", Loc.T("sec.w.value"), 140);
        var tags = new TagEditor(); var review = new StackPanel();

        FrameworkElement StepDetails() => new StackPanel { Children = { K.InfoCard(Loc.T("sec.w.details"), Loc.T("sec.w.detailsInfo")), K.Field(Loc.T("sec.col.name"), name), K.Field(Loc.T("kit.description"), description), K.Field(Loc.T("sec.editKey"), key, Loc.T("sec.defaultKey")) } };
        string? ValidDetails() => Regex.IsMatch(name.Text.Trim(), "^[A-Za-z0-9/_+=.@-]{1,512}$") ? null : Loc.T("sec.w.nameBad");
        FrameworkElement StepValue()
        {
            var length = K.Line("32", Loc.T("sec.w.length")); length.Width = 80;
            var generate = Ui.Action(Loc.T("sec.w.generate"), async () =>
            {
                if (!int.TryParse(length.Text.Trim(), out var n) || n is < 4 or > 4096) { Say("warn", Loc.T("sec.tool.bad")); return; }
                try { value.Text = await Ops.RandomPasswordAsync(n, true); } catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
            }, "Outlined", 0xe5d5);
            return new StackPanel { Children = { K.InfoCard(Loc.T("sec.w.value"), Loc.T("sec.w.valueInfo")), K.Field(Loc.T("sec.w.value"), value), Ui.Row(length, new Border { Width = 8 }, generate) } };
        }
        string? ValidValue() => value.Text.Length == 0 ? Loc.T("sec.w.valueBad") : null;
        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                review.Children.Clear();
                review.Children.Add(K.Props([(Loc.T("sec.col.name"), name.Text.Trim(), true), (Loc.T("kit.description"), description.Text, false), (Loc.T("sec.col.key"), key.Text.Trim().Length == 0 ? Loc.T("sec.defaultKey") : key.Text.Trim(), key.Text.Trim().Length > 0),
                    (Loc.T("sec.w.review.value"), Loc.T("sec.w.review.hidden", value.Text.Length), false)], 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("kit.review"), Loc.T("kit.reviewHelp"))); host.Children.Add(review); host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium)); host.Children.Add(tags);
            return host;
        }
        Wizard(Loc.T("sec.create"), [new(Loc.T("sec.w.details"), StepDetails, ValidDetails), new(Loc.T("sec.w.value"), StepValue, ValidValue), new(Loc.T("sec.w.review"), StepReview)], Loc.T("sec.create"), async () =>
        {
            try
            {
                await Ops.CreateAsync(name.Text.Trim(), description.Text, value.Text, key.Text.Trim().Length == 0 ? null : key.Text.Trim(), tags.Tags);
                Say("good", Loc.T("sec.created", name.Text.Trim()));
                _ = ReloadAndSelect(name.Text.Trim());
                value.Text = "";
                return null;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadAndSelect(string name)
    {
        if (_secrets is null) { if (CurrentSection != "secrets") Go("secrets"); return; }
        await _secrets.ReloadAsync(false);
        _secrets.Table.Activate(name);
    }

    // ---- tools ----------------------------------------------------------------------------------------------

    private FrameworkElement ToolsSection()
    {
        var length = K.Line("32", Loc.T("sec.tool.length")); length.Width = 100;
        var punctuation = K.Check(Loc.T("sec.tool.punct"), true);
        var output = K.Code("", Loc.T("sec.tool.output"), 56, readOnly: true);
        var run = Ui.Action(Loc.T("sec.tool.run"), async () =>
        {
            if (!int.TryParse(length.Text.Trim(), out var n) || n is < 4 or > 4096) { Say("warn", Loc.T("sec.tool.bad")); return; }
            await Do(async () => output.Text = await Ops.RandomPasswordAsync(n, punctuation.IsChecked == true));
        }, "Filled", 0xe5d5);
        var copy = Ui.Action(Loc.T("rev.copy"), () => { if (output.Text.Length > 0) { Ui.CopyToClipboard(output.Text); Context.Notify(Loc.T("rev.copied"), "good"); } }, "Outlined", 0xe14d);
        var body = Ui.Card(new StackPanel { Children = { Ui.Muted(Loc.T("sec.tool.help")), new Border { Height = 12 }, K.Field(Loc.T("sec.tool.length"), length), punctuation, new Border { Height = 8 }, K.Field(Loc.T("sec.tool.output"), output), K.Buttons(run, copy) } }, "S1", 16);
        return Frame(Loc.T("sec.nav.tools"), Loc.T("sec.tool.help"), body);
    }
}
