using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Kms;

public sealed record KeyRow(KeyInfo Key, IReadOnlyList<string> Aliases)
{
    public string Title => Aliases.Count > 0 ? Aliases[0] : Key.Id;
    public override string ToString() => Key + "|" + string.Join(",", Aliases);
}

/// <summary>The KMS console: keys with policy, aliases, rotation, grants and tags, an alias list and an encrypt, decrypt, sign and verify tool.</summary>
[Page("kms", 32, "kms.title", Icon = 0xe73c)]
public sealed partial class KmsPage : ConsolePage
{
    private ListView<KeyRow>? _keys;
    private List<KeyRow> _known = [];
    private string _tab = "general";

    public override IReadOnlyDictionary<string, Str> Strings => KmsStrings.All;
    protected override string DefaultSection => "keys";
    protected override string ProductKey => "kms.title";
    private KmsOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("kms.group.keys"), [new("keys", Loc.T("kms.nav.keys"), _known.Count), new("aliases", Loc.T("kms.nav.aliases"))]),
        new(Loc.T("kms.group.tools"), [new("tools", Loc.T("kms.nav.tools"))]),
    ];

    protected override FrameworkElement Section(string key) => key switch { "aliases" => AliasesSection(), "tools" => ToolsSection(), _ => KeysSection() };

    // ---- keys -----------------------------------------------------------------------------------------------

    private async Task<List<KeyRow>> LoadKeys()
    {
        var keys = await Ops.ListAsync();
        var aliases = await Ops.AliasesAsync();
        return keys.Select(k => new KeyRow(k, aliases.Where(a => a.KeyId == k.Id).Select(a => a.Name).ToList())).ToList();
    }

    private FrameworkElement KeysSection()
    {
        Column<KeyRow>[] columns =
        [
            new("alias", Loc.T("kms.col.alias"), r => r.Aliases.Count > 0 ? string.Join(", ", r.Aliases) : "-", 0, IsLink: true),
            new("id", Loc.T("kms.col.id"), r => r.Key.Id, 300, Mono: true),
            new("state", Loc.T("kms.col.state"), r => r.Key.State, 150, Cell: r => K.State(r.Key.State)),
            new("spec", Loc.T("kms.col.spec"), r => r.Key.Spec, 170, Mono: true),
            new("usage", Loc.T("kms.col.usage"), r => r.Key.Usage, 170, Mono: true, Default: false),
            new("created", Loc.T("kit.created"), r => K.Time(r.Key.Created), 170, Mono: true, Default: false, Sort: r => r.Key.Created),
            new("desc", Loc.T("kit.description"), r => r.Key.Description, 0, Default: false),
        ];
        _keys = new ListView<KeyRow>(this, Loc.T("kms.nav.keys"), columns, r => r.Key.Id, "kms.keys", Loc.T("kms.filter"), Loc.T("kms.empty"), LoadKeys, Details);
        _keys.Table.EmptyAction = (Loc.T("kms.create"), CreateKey);
        _keys.Loaded += list => { _known = list.ToList(); NavChanged?.Invoke(); };
        var table = _keys.Table;
        table.BulkActions.Add(new(Loc.T("kms.act.tools"), s => { _toolKey = s[0].Key.Id; Go("tools"); }, Single: true));
        table.BulkActions.Add(new(Loc.T("kms.act.enable"), s => _ = Change(s, true)));
        table.BulkActions.Add(new(Loc.T("kms.act.disable"), s => _ = Change(s, false)));
        table.BulkActions.Add(new(Loc.T("kms.act.schedule"), s => ScheduleDeletion(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("kms.act.cancel"), s => _ = CancelDeletion(s[0]), Single: true));
        table.BulkActions.Add(new(Loc.T("kms.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Key.Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        OnReload(() => _ = _keys.ReloadAsync(true));
        _ = _keys.ReloadAsync(false);
        var create = Ui.Action(Loc.T("kms.create"), CreateKey, "Filled", 0xe145);
        return Frame(Loc.T("kms.nav.keys"), Loc.T("kms.keys.help"), _keys.Split, null, () => Show(Loc.T("kms.title"), Ui.Text(Loc.T("kms.keys.help"))), table.RefreshButton(), table.ActionsButton(), create);
    }

    private async Task Change(IReadOnlyList<KeyRow> selected, bool enable)
    {
        var ok = await Do(async () => { foreach (var r in selected) { if (enable) await Ops.EnableAsync(r.Key.Id); else await Ops.DisableAsync(r.Key.Id); } }, Loc.T(enable ? "kms.enabled" : "kms.disabled", selected.Count));
        if (ok) await _keys!.ReloadAndReopenAsync();
    }

    private void ScheduleDeletion(KeyRow row)
    {
        var days = K.Line("30", Loc.T("kms.days"));
        var body = new StackPanel { Children = { K.Notice("warn", Loc.T("kms.schedule.help")), new Border { Height = 12 }, K.Field(Loc.T("kms.days"), days, "7 - 30") } };
        Form(Loc.T("kms.act.schedule"), body, Loc.T("wiz.next"), () => Task.FromResult(int.TryParse(days.Text.Trim(), out var d) && d is >= 7 and <= 30 ? null : Loc.T("kms.daysBad")), () =>
        {
            _ = int.TryParse(days.Text.Trim(), out var d);
            _ = Destroy(Loc.T("kms.confirm.schedule", row.Title), Loc.T("kms.confirm.scheduleWarn", d),
                [(Loc.T("kms.col.alias"), row.Title), (Loc.T("kms.col.id"), row.Key.Id), (Loc.T("kms.days"), d.ToString(CultureInfo.InvariantCulture))], () => Ops.ScheduleDeletionAsync(row.Key.Id, d))
                .ContinueWith(async t => { if (t.Result) { Say("good", Loc.T("kms.scheduled", row.Title)); await _keys!.ReloadAndReopenAsync(); } }, TaskScheduler.FromCurrentSynchronizationContext());
        });
    }

    private async Task CancelDeletion(KeyRow row)
    {
        if (await Do(() => Ops.CancelDeletionAsync(row.Key.Id), Loc.T("kms.cancelled", row.Title))) await _keys!.ReloadAndReopenAsync();
    }

    // ---- details --------------------------------------------------------------------------------------------

    private FrameworkElement Details(KeyRow r)
    {
        var name = Ui.Heading(r.Title); name.Tag = "literal";
        var head = Ui.Row(name, new Border { Width = 10 }, K.State(r.Key.State));
        var tabs = new TabStrip(
        [
            ("general", Loc.T("kms.tab.general"), () => GeneralTab(r)), ("policy", Loc.T("kms.tab.policy"), () => PolicyTab(r)), ("aliases", Loc.T("kms.tab.aliases"), () => AliasesTab(r)),
            ("rotation", Loc.T("kms.tab.rotation"), () => RotationTab(r)), ("grants", Loc.T("kms.tab.grants"), () => GrantsTab(r)), ("tags", Loc.T("kms.tab.tags"), () => TagsTab(r)),
        ], _tab);
        tabs.Changed += k => _tab = k;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(head); root.Children.Add(new Border { Height = 8 }); root.Children.Add(tabs);
        return Ui.Scroll(root);
    }

    private FrameworkElement GeneralTab(KeyRow r)
    {
        var k = r.Key;
        var rows = new List<(string, string, bool)>
        {
            (Loc.T("kms.col.spec"), k.Spec, true), (Loc.T("kms.col.usage"), k.Usage, true), (Loc.T("kms.manager"), k.Manager, true), (Loc.T("kms.origin"), k.Origin, true),
            (Loc.T("kit.created"), K.Time(k.Created), true), (Loc.T("kit.description"), k.Description, true),
        };
        if (k.Pending) rows.Add((Loc.T("kms.deletionDate"), K.Time(k.DeletionDate), true));
        var edit = Ui.Action(Loc.T("kms.editDescription"), () =>
        {
            var text = K.Line(k.Description, Loc.T("kit.description"));
            Form(Loc.T("kms.editDescription"), K.Field(Loc.T("kit.description"), text), Loc.T("kit.save"), async () => { await Ops.UpdateDescriptionAsync(k.Id, text.Text); Say("good", Loc.T("kms.saved", r.Title)); return null; }, () => _ = _keys!.ReloadAndReopenAsync());
        }, "Outlined", 0xe3c9);
        var tools = Ui.Action(Loc.T("kms.act.tools"), () => { _toolKey = k.Id; Go("tools"); }, "Filled", 0xe8b8);
        var note = k.Pending ? K.Notice("warn", Loc.T("kms.pendingNote", K.Time(k.DeletionDate))) : new Border();
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { note, K.Copyable(Loc.T("kms.col.id"), k.Id, Context), K.Copyable(Loc.T("kit.arn"), k.Arn, Context), K.Props(rows, 3), K.Buttons(tools, edit) } };
    }

    private FrameworkElement PolicyTab(KeyRow r)
    {
        var editor = new PolicyEditor(Loc.T("kms.tab.policy"), "", PolicyKind.Resource, [(Loc.T("kms.policy.default"), KmsOps.DefaultPolicy(Account))]);
        _ = Task.Run(async () =>
        {
            try { var p = await new KmsOps(Client!).PolicyAsync(r.Key.Id); await Application.Current.Dispatcher.InvokeAsync(() => editor.Text = K.Pretty(p)); }
            catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
        });
        var save = Ui.Action(Loc.T("kms.policy.save"), async () =>
        {
            if (editor.Check() > 0) { Say("warn", Loc.T("kms.policy.errors")); return; }
            await Do(() => Ops.SetPolicyAsync(r.Key.Id, K.Compact(editor.Text)), Loc.T("kms.saved", r.Title));
        }, "Filled", 0xe161);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("kms.policy.help")), new Border { Height = 8 }, editor, new Border { Height = 8 }, K.Buttons(save) } };
    }

    private FrameworkElement AliasesTab(KeyRow r)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var name = K.Line("", Loc.T("kms.alias.name"));
        void Render()
        {
            host.Children.Clear();
            if (r.Aliases.Count == 0) host.Children.Add(Ui.Muted(Loc.T("kms.alias.none")));
            foreach (var a in r.Aliases)
            {
                var alias = a;
                var line = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                line.ColumnDefinitions.Add(new ColumnDefinition()); line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var t = Ui.Text(alias, Tokens.Type.Body, "Tx", mono: true, wrap: false); t.Tag = "literal";
                var del = Ui.IconButton(0xe872, Loc.T("kms.alias.delete", alias), async () =>
                {
                    var ok = await Destroy(Loc.T("kms.confirm.alias", alias), Loc.T("kms.confirm.aliasWarn"), [(Loc.T("kms.alias.name"), alias), (Loc.T("kms.col.id"), r.Key.Id)], () => Ops.DeleteAliasAsync(alias));
                    if (ok) { Say("good", Loc.T("kms.alias.deleted", alias)); await _keys!.ReloadAndReopenAsync(); }
                });
                Grid.SetColumn(del, 1); line.Children.Add(t); line.Children.Add(del);
                host.Children.Add(line);
            }
            name.MinWidth = 260;
            var add = Ui.Action(Loc.T("kms.alias.add"), async () =>
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(name.Text.Trim(), "^(alias/)?[A-Za-z0-9/_-]{1,250}$")) { Say("warn", Loc.T("kms.alias.bad")); return; }
                if (await Do(() => Ops.CreateAliasAsync(name.Text.Trim(), r.Key.Id), Loc.T("kms.alias.created", KmsOps.AliasName(name.Text.Trim())))) await _keys!.ReloadAndReopenAsync();
            }, "Filled", 0xe145);
            host.Children.Add(K.Divider()); host.Children.Add(K.Field(Loc.T("kms.alias.name"), Ui.Row(name, new Border { Width = 8 }, add), Loc.T("kms.alias.hint")));
        }
        Render();
        return host;
    }

    private FrameworkElement RotationTab(KeyRow r)
    {
        if (!r.Key.Symmetric) return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { K.Notice("info", Loc.T("kms.rot.symmetricOnly")) } };
        var status = Ui.Text("...", Tokens.Type.Body, "Tx", FontWeights.Medium); status.Tag = "literal";
        var on = K.Check(Loc.T("kms.rot.enable"), false); var days = K.Line("365", Loc.T("kms.rot.period"));
        _ = Task.Run(async () =>
        {
            try
            {
                var rot = await new KmsOps(Client!).RotationAsync(r.Key.Id);
                await Application.Current.Dispatcher.InvokeAsync(() => { on.IsChecked = rot.Enabled; days.Text = rot.PeriodDays.ToString(CultureInfo.InvariantCulture); status.Text = rot.Enabled ? Loc.T("kit.on") + (rot.Next.Year > 1 ? "  ·  " + K.Time(rot.Next) : "") : Loc.T("kit.off"); });
            }
            catch (Exception) { }
        });
        var save = Ui.Action(Loc.T("kit.save"), async () =>
        {
            if (!int.TryParse(days.Text.Trim(), out var d) || d is < 90 or > 2560) { Say("warn", Loc.T("kms.rot.periodBad")); return; }
            await Do(() => Ops.SetRotationAsync(r.Key.Id, on.IsChecked == true, d), Loc.T("kms.saved", r.Title));
        }, "Filled", 0xe161);
        var now = Ui.Action(Loc.T("kms.rot.now"), async () => await Do(() => Ops.RotateNowAsync(r.Key.Id), Loc.T("kms.rot.done")), "Outlined", 0xe5d5);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("kms.rot.help")), new Border { Height = 8 }, status, new Border { Height = 8 }, on, K.Field(Loc.T("kms.rot.period"), days, "90 - 2560"), K.Buttons(save, now) } };
    }

    private FrameworkElement GrantsTab(KeyRow r)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Render(List<GrantInfo> grants)
        {
            host.Children.Clear();
            if (grants.Count == 0) host.Children.Add(Ui.Muted(Loc.T("kms.grant.none")));
            foreach (var g in grants)
            {
                var grant = g;
                var line = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                line.ColumnDefinitions.Add(new ColumnDefinition()); line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = Ui.Column(2, Ui.Text(g.Name.Length > 0 ? g.Name : g.Id, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false), Ui.Text(g.Grantee, Tokens.Type.Label, "Dim", mono: true, wrap: false), Ui.Text(string.Join(", ", g.Operations), Tokens.Type.Label, "Mut"));
                foreach (var t in text.Children.OfType<TextBlock>().Take(2)) t.Tag = "literal";
                var revoke = Ui.IconButton(0xe872, Loc.T("kms.grant.revoke"), async () =>
                {
                    var ok = await Destroy(Loc.T("kms.confirm.grant"), Loc.T("kms.confirm.grantWarn"), [(Loc.T("kms.col.id"), r.Key.Id), (Loc.T("kms.grant.id"), grant.Id), (Loc.T("kms.grant.grantee"), grant.Grantee)], () => Ops.RevokeGrantAsync(r.Key.Id, grant.Id));
                    if (ok) { Say("good", Loc.T("kms.grant.revoked")); Load(); }
                });
                Grid.SetColumn(revoke, 1); line.Children.Add(text); line.Children.Add(revoke);
                host.Children.Add(line);
            }
            host.Children.Add(K.Buttons(Ui.Action(Loc.T("kms.grant.create"), () => CreateGrant(r, Load), "Outlined", 0xe145)));
        }
        void Load()
        {
            _ = Task.Run(async () =>
            {
                try { var g = await new KmsOps(Client!).GrantsAsync(r.Key.Id); await Application.Current.Dispatcher.InvokeAsync(() => Render(g)); }
                catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
            });
        }
        Render([]); Load();
        return host;
    }

    private void CreateGrant(KeyRow r, Action reload)
    {
        var grantee = K.Line($"arn:aws:iam::{Account}:root", Loc.T("kms.grant.grantee")); grantee.MinWidth = 420;
        var name = K.Line("", Loc.T("kms.grant.name"));
        var checks = KmsOps.GrantOperations.Select(o => (Op: o, Box: K.Check(o, o is "Encrypt" or "Decrypt"))).ToList();
        var ops = new WrapPanel(); foreach (var c in checks) { c.Box.Margin = new Thickness(0, 0, 16, 4); ops.Children.Add(c.Box); }
        var body = new StackPanel { Children = { K.Field(Loc.T("kms.grant.grantee"), grantee), K.Field(Loc.T("kms.grant.name"), name), K.Field(Loc.T("kms.grant.ops"), ops) } };
        Form(Loc.T("kms.grant.create"), body, Loc.T("kit.create"), async () =>
        {
            var chosen = checks.Where(c => c.Box.IsChecked == true).Select(c => c.Op).ToList();
            if (grantee.Text.Trim().Length == 0 || chosen.Count == 0) return Loc.T("kms.grant.bad");
            await Ops.CreateGrantAsync(r.Key.Id, grantee.Text.Trim(), chosen, name.Text);
            Say("good", Loc.T("kms.grant.created"));
            return null;
        }, reload, 640);
    }

    private FrameworkElement TagsTab(KeyRow r)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Show(IEnumerable<(string, string)> tags)
        {
            host.Children.Clear();
            var editor = new TagEditor(tags);
            host.Children.Add(editor); host.Children.Add(new Border { Height = 8 });
            host.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(r.Key.Id, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161));
        }
        Show([]);
        _ = Task.Run(async () =>
        {
            try { var t = await new KmsOps(Client!).TagsAsync(r.Key.Id); await Application.Current.Dispatcher.InvokeAsync(() => Show(t.Select(x => (x.Key, x.Value)))); }
            catch (Exception) { }
        });
        return host;
    }

    // ---- aliases section ------------------------------------------------------------------------------------

    private FrameworkElement AliasesSection()
    {
        Column<AliasInfo>[] columns =
        [
            new("name", Loc.T("kms.alias.name"), a => a.Name, 0, IsLink: true), new("key", Loc.T("kms.col.id"), a => a.KeyId, 320, Mono: true), new("arn", Loc.T("kit.arn"), a => a.Arn, 0, Mono: true, Default: false),
        ];
        var list = new ListView<AliasInfo>(this, Loc.T("kms.nav.aliases"), columns, a => a.Name, "kms.aliases", Loc.T("kms.alias.filter"), Loc.T("kms.alias.empty"), () => Ops.AliasesAsync(),
            a => new StackPanel { Margin = new Thickness(16, 12, 48, 12), Children = { Ui.Heading(a.Name), new Border { Height = 8 }, K.Copyable(Loc.T("kms.col.id"), a.KeyId, Context), K.Copyable(Loc.T("kit.arn"), a.Arn, Context) } });
        list.Table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteAliases(list, s)));
        OnReload(() => _ = list.ReloadAsync(true));
        _ = list.ReloadAsync(false);
        return Frame(Loc.T("kms.nav.aliases"), Loc.T("kms.alias.help"), list.Split, null, null, list.Table.RefreshButton(), list.Table.ActionsButton());
    }

    private async Task DeleteAliases(ListView<AliasInfo> list, IReadOnlyList<AliasInfo> selected)
    {
        var ok = await Destroy(Loc.T("kms.confirm.alias", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("kms.confirm.aliasWarn"), selected.Select(a => (Loc.T("kms.alias.name"), a.Name)).ToList(), async () => { foreach (var a in selected) await Ops.DeleteAliasAsync(a.Name); });
        if (ok) { Say("good", Loc.T("kms.alias.deleted", string.Join(", ", selected.Select(a => a.Name)))); await list.ReloadAsync(false); }
    }

    // ---- create wizard --------------------------------------------------------------------------------------

    private void CreateKey()
    {
        var kind = "symmetric";
        var spec = new Drop(KmsOps.AsymmetricSpecs.Select(s => (s, s)).ToList(), "RSA_2048", Loc.T("kms.col.spec"), literal: true, minWidth: 200);
        var usage = new Drop([("SIGN_VERIFY", Loc.T("kms.usage.sign")), ("ENCRYPT_DECRYPT", Loc.T("kms.usage.encrypt"))], "SIGN_VERIFY", Loc.T("kms.col.usage"));
        var specPanel = new StackPanel { Visibility = Visibility.Collapsed, Children = { new Border() } };
        var desc = K.Line("", Loc.T("kit.description")); var alias = K.Line("", Loc.T("kms.alias.name")); alias.MinWidth = 260;
        var custom = K.Check(Loc.T("kms.w.customPolicy"), false);
        var policy = new PolicyEditor(Loc.T("kms.tab.policy"), K.Pretty(KmsOps.DefaultPolicy(Account)), PolicyKind.Resource, null, 160);
        var policyHost = new StackPanel { Visibility = Visibility.Collapsed, Children = { policy } };
        custom.Click += (_, _) => policyHost.Visibility = custom.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        var tags = new TagEditor(); var review = new StackPanel();
        var segments = Ui.Segments([("symmetric", Loc.T("kms.w.symmetric")), ("asymmetric", Loc.T("kms.w.asymmetric"))], kind, v => { kind = v; specPanel.Visibility = v == "asymmetric" ? Visibility.Visible : Visibility.Collapsed; }, Loc.T("kms.w.type"));
        specPanel.Children.Clear(); specPanel.Children.Add(K.Field(Loc.T("kms.col.spec"), spec)); specPanel.Children.Add(K.Field(Loc.T("kms.col.usage"), usage));

        string Spec() => kind == "symmetric" ? "SYMMETRIC_DEFAULT" : spec.Value;
        string Use() => kind == "symmetric" ? "ENCRYPT_DECRYPT" : usage.Value;

        FrameworkElement StepType() => new StackPanel { Children = { K.InfoCard(Loc.T("kms.w.type"), Loc.T("kms.w.typeInfo")), K.Field(Loc.T("kms.w.type"), segments), specPanel } };
        string? ValidType() => kind == "asymmetric" && usage.Value == "ENCRYPT_DECRYPT" && spec.Value.StartsWith("ECC", StringComparison.Ordinal) ? Loc.T("kms.w.eccNoEncrypt") : null;
        FrameworkElement StepLabel() => new StackPanel { Children = { K.InfoCard(Loc.T("kms.w.label"), Loc.T("kms.w.labelInfo")), K.Field(Loc.T("kms.alias.name"), alias, Loc.T("kms.alias.hint")), K.Field(Loc.T("kit.description"), desc) } };
        string? ValidLabel() => alias.Text.Trim().Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(alias.Text.Trim(), "^(alias/)?[A-Za-z0-9/_-]{1,250}$") ? Loc.T("kms.alias.bad") : null;
        FrameworkElement StepPolicy() => new StackPanel { Children = { K.InfoCard(Loc.T("kms.w.policy"), Loc.T("kms.w.policyInfo")), custom, new Border { Height = 8 }, policyHost } };
        string? ValidPolicy() => custom.IsChecked == true && policy.Check() > 0 ? Loc.T("kms.policy.errors") : null;
        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                review.Children.Clear();
                review.Children.Add(K.Props([(Loc.T("kms.col.spec"), Spec(), true), (Loc.T("kms.col.usage"), Use(), true), (Loc.T("kms.alias.name"), alias.Text.Trim().Length == 0 ? "-" : KmsOps.AliasName(alias.Text.Trim()), true), (Loc.T("kit.description"), desc.Text, true), (Loc.T("kms.tab.policy"), custom.IsChecked == true ? Loc.T("kms.w.custom") : Loc.T("kms.policy.default"), false)], 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("kit.review"), Loc.T("kit.reviewHelp"))); host.Children.Add(review); host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium)); host.Children.Add(tags);
            return host;
        }
        Wizard(Loc.T("kms.create"), [new(Loc.T("kms.w.type"), StepType, ValidType), new(Loc.T("kms.w.label"), StepLabel, ValidLabel), new(Loc.T("kms.w.policy"), StepPolicy, ValidPolicy), new(Loc.T("kms.w.review"), StepReview)], Loc.T("kms.create"), async () =>
        {
            try
            {
                var key = await Ops.CreateAsync(desc.Text, Spec(), Use(), custom.IsChecked == true ? K.Compact(policy.Text) : null, tags.Tags, alias.Text.Trim().Length == 0 ? null : alias.Text.Trim());
                Say("good", Loc.T("kms.created", key.Id));
                _ = ReloadAndSelect(key.Id);
                return null;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadAndSelect(string id)
    {
        if (_keys is null) { if (CurrentSection != "keys") Go("keys"); return; }
        await _keys.ReloadAsync(false);
        _keys.Table.Activate(id);
    }
}
