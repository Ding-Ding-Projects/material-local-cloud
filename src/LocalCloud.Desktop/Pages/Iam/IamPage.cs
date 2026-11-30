using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Iam;

/// <summary>The IAM console: users, groups, roles, managed policies and instance profiles.</summary>
[Page("iam", 33, "iam.title", Icon = 0xe9e0)]
public sealed partial class IamPage : ConsolePage
{
    private readonly Dictionary<string, List<IamEntry>> _lists = [];
    private string _tab = "summary";
    private ListView<IamEntry>? _view;

    public override IReadOnlyDictionary<string, Str> Strings => IamStrings.All;
    protected override string DefaultSection => "users";
    protected override string ProductKey => "iam.title";
    private IamOps Ops => new(Client ?? throw new InvalidOperationException(Loc.T("kit.stopped")));

    private int? Count(string key) => _lists.TryGetValue(key, out var l) ? l.Count : null;

    protected override IReadOnlyList<NavGroup> Groups() =>
    [
        new(Loc.T("iam.group.access"),
        [
            new("users", Loc.T("iam.nav.users"), Count("users")), new("groups", Loc.T("iam.nav.groups"), Count("groups")), new("roles", Loc.T("iam.nav.roles"), Count("roles")),
            new("policies", Loc.T("iam.nav.policies"), Count("policies")), new("profiles", Loc.T("iam.nav.profiles"), Count("profiles")),
        ]),
    ];

    protected override FrameworkElement Section(string key) => key switch
    {
        "groups" => EntitySection(IamKind.Group, "groups"),
        "roles" => EntitySection(IamKind.Role, "roles"),
        "policies" => PoliciesSection(),
        "profiles" => ProfilesSection(),
        _ => EntitySection(IamKind.User, "users"),
    };

    private static string KindKey(IamKind kind) => kind switch { IamKind.User => "users", IamKind.Group => "groups", _ => "roles" };

    private void Remember(string key, IReadOnlyList<IamEntry> list) { _lists[key] = list.ToList(); NavChanged?.Invoke(); }

    /// <summary>Loads a list the pickers need when the page has not shown it yet.</summary>
    private async Task EnsureAsync(string key)
    {
        if (_lists.ContainsKey(key) || Client is null) return;
        try
        {
            _lists[key] = key switch { "users" => await Ops.UsersAsync(), "groups" => await Ops.GroupsAsync(), "roles" => await Ops.RolesAsync(), "policies" => await Ops.PoliciesAsync(), _ => await Ops.InstanceProfilesAsync() };
        }
        catch (Exception e) when (e is not OperationCanceledException) { Say("bad", Describe(e)); }
    }

    // ---- users, groups, roles ---------------------------------------------------------------------------------

    private FrameworkElement EntitySection(IamKind kind, string key)
    {
        var k = kind.ToString().ToLowerInvariant();
        var columns = new List<Column<IamEntry>>
        {
            new("name", Loc.T("iam.col.name"), e => e.Name, 0, IsLink: true),
            new("path", Loc.T("iam.col.path"), e => e.Path, 150, Mono: true),
            new("created", Loc.T("kit.created"), e => e.Created, 200, Mono: true, Sort: e => e.Created),
            new("id", Loc.T("iam.col.id"), e => e.Id, 200, Mono: true, Default: false),
            new("arn", Loc.T("kit.arn"), e => e.Arn, 0, Mono: true, Default: false),
        };
        if (kind == IamKind.Role) columns.Insert(1, new("desc", Loc.T("kit.description"), e => e.Extra, 0, LiteralText: true, Default: true));
        _view = new ListView<IamEntry>(this, Loc.T("iam.nav." + key), columns, e => e.Name, "iam." + key, Loc.T("iam.filter." + key), Loc.T("iam.empty." + key), async () =>
        {
            var list = await Ops.ListAsync(kind); return list;
        }, e => Details(kind, e));
        var view = _view;
        view.Loaded += l => Remember(key, l);
        view.Table.EmptyAction = (Loc.T("iam.create." + key), () => Create(kind));
        view.Table.BulkActions.Add(new(Loc.T("iam.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        view.Table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteEntities(kind, view, s)));
        OnReload(() => _ = view.ReloadAsync(true));
        _ = view.ReloadAsync(false);
        var create = Ui.Action(Loc.T("iam.create." + key), () => Create(kind), "Filled", 0xe145);
        _ = k;
        return Frame(Loc.T("iam.nav." + key), Loc.T("iam.help." + key), view.Split, null, () => Show(Loc.T("iam.title"), Ui.Text(Loc.T("iam.help." + key))), view.Table.RefreshButton(), view.Table.ActionsButton(), create);
    }

    private async Task DeleteEntities(IamKind kind, ListView<IamEntry> view, IReadOnlyList<IamEntry> selected)
    {
        var title = Loc.T("iam.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture));
        var facts = selected.Select(e => (Loc.T("iam.col.name"), e.Name)).Append((Loc.T("kit.type"), Loc.T("iam.kind." + kind.ToString().ToLowerInvariant()))).ToList();
        var ok = await Destroy(title, Loc.T("iam.confirm.deleteWarn"), facts, async () => { foreach (var e in selected) await Ops.DeleteAsync(kind, e.Name); });
        if (ok) { Say("good", Loc.T("iam.deleted", string.Join(", ", selected.Select(e => e.Name)))); await view.ReloadAsync(false); }
    }

    private FrameworkElement Details(IamKind kind, IamEntry e)
    {
        var name = Ui.Heading(e.Name); name.Tag = "literal";
        var tabs = new List<(string, string, Func<FrameworkElement>)>
        {
            ("summary", Loc.T("iam.tab.summary"), () => SummaryTab(kind, e)),
            ("permissions", Loc.T("iam.tab.permissions"), () => PermissionsTab(kind, e)),
        };
        if (kind == IamKind.User) { tabs.Add(("groups", Loc.T("iam.tab.groups"), () => UserGroupsTab(e))); tabs.Add(("keys", Loc.T("iam.tab.keys"), () => KeysTab(e))); }
        if (kind == IamKind.Group) tabs.Add(("members", Loc.T("iam.tab.members"), () => MembersTab(e)));
        if (kind == IamKind.Role) tabs.Add(("trust", Loc.T("iam.tab.trust"), () => TrustTab(e)));
        if (kind != IamKind.Group) tabs.Add(("tags", Loc.T("kit.tags"), () => TagsTab(kind, e)));
        var strip = new TabStrip(tabs, tabs.Any(t => t.Item1 == _tab) ? _tab : "summary");
        strip.Changed += t => _tab = t;
        var root = new StackPanel { Margin = new Thickness(16, 12, 48, 16) };
        root.Children.Add(name); root.Children.Add(new Border { Height = 8 }); root.Children.Add(strip);
        return Ui.Scroll(root);
    }

    private FrameworkElement SummaryTab(IamKind kind, IamEntry e)
    {
        var rows = new List<(string, string, bool)> { (Loc.T("iam.col.path"), e.Path, true), (Loc.T("kit.created"), e.Created, true), (Loc.T("iam.col.id"), e.Id, true) };
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        host.Children.Add(K.Copyable(Loc.T("kit.arn"), e.Arn, Context));
        host.Children.Add(K.Props(rows, 3));
        if (kind == IamKind.Role)
        {
            var edit = Ui.Action(Loc.T("iam.role.edit"), () => EditRole(e), "Outlined", 0xe9a2);
            if (e.Extra.Length > 0) host.Children.Add(K.Props([(Loc.T("kit.description"), e.Extra, true)], 1));
            host.Children.Add(K.Buttons(edit));
        }
        return host;
    }

    private void EditRole(IamEntry role)
    {
        var description = K.Line(role.Extra, Loc.T("kit.description")); var session = K.Line("3600", Loc.T("iam.role.session"));
        var body = new StackPanel { Children = { K.Field(Loc.T("kit.description"), description), K.Field(Loc.T("iam.role.session"), session, "3600 - 43200") } };
        Form(Loc.T("iam.role.edit"), body, Loc.T("kit.save"), async () =>
        {
            if (!int.TryParse(session.Text.Trim(), out var s) || s is < 3600 or > 43200) return Loc.T("iam.role.sessionBad");
            await Ops.UpdateRoleAsync(role.Name, description.Text, s);
            Say("good", Loc.T("iam.saved", role.Name));
            return null;
        }, () => _ = _view!.ReloadAndReopenAsync());
    }

    private FrameworkElement TagsTab(IamKind kind, IamEntry e)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Render(IEnumerable<(string, string)> tags)
        {
            host.Children.Clear();
            var editor = new TagEditor(tags);
            host.Children.Add(editor); host.Children.Add(new Border { Height = 8 });
            host.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(kind, e.Name, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161));
        }
        Render([]);
        _ = Task.Run(async () =>
        {
            try { var t = await new IamOps(Client!).TagsAsync(kind, e.Name); await Application.Current.Dispatcher.InvokeAsync(() => Render(t.Select(x => (x.Key, x.Value)))); }
            catch (Exception) { }
        });
        return host;
    }

    // ---- permissions ----------------------------------------------------------------------------------------

    private FrameworkElement PermissionsTab(IamKind kind, IamEntry e)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var ops = new IamOps(Client!);
                    var attached = await ops.AttachedAsync(kind, e.Name);
                    var inline = await ops.InlineNamesAsync(kind, e.Name);
                    var boundary = kind == IamKind.Group ? null : await ops.BoundaryAsync(kind, e.Name);
                    await EnsureAsync("policies");
                    await Application.Current.Dispatcher.InvokeAsync(() => Render(attached, inline, boundary));
                }
                catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
            });
        }
        void Render(List<PolicyRef> attached, List<string> inline, string? boundary)
        {
            host.Children.Clear();
            host.Children.Add(Ui.Text(Loc.T("iam.perm.managed"), Tokens.Type.Body, "Tx", FontWeights.Medium));
            if (attached.Count == 0) host.Children.Add(Ui.Muted(Loc.T("iam.perm.noManaged")));
            foreach (var p in attached)
            {
                var policy = p;
                host.Children.Add(Row(policy.Name, policy.Arn, Ui.IconButton(0xe5cd, Loc.T("iam.perm.detach", policy.Name), async () => { if (await Do(() => Ops.DetachAsync(kind, e.Name, policy.Arn), Loc.T("iam.perm.detached", policy.Name))) Load(); })));
            }
            var options = _lists.GetValueOrDefault("policies", []).Where(x => attached.All(a => a.Arn != x.Arn)).Select(x => (x.Arn, x.Name)).ToList();
            if (options.Count > 0)
            {
                var pick = new Drop(options, options[0].Arn, Loc.T("iam.perm.pick"), literal: true, minWidth: 260);
                var add = Ui.Action(Loc.T("iam.perm.attach"), async () => { if (await Do(() => Ops.AttachAsync(kind, e.Name, pick.Value), Loc.T("iam.perm.attached"))) Load(); }, "Outlined", 0xe145);
                host.Children.Add(new Border { Height = 8 }); host.Children.Add(Ui.Row(pick, new Border { Width = 8 }, add));
            }
            host.Children.Add(K.Divider());
            host.Children.Add(Ui.Text(Loc.T("iam.perm.inline"), Tokens.Type.Body, "Tx", FontWeights.Medium));
            if (inline.Count == 0) host.Children.Add(Ui.Muted(Loc.T("iam.perm.noInline")));
            foreach (var n in inline)
            {
                var policyName = n;
                var edit = Ui.IconButton(0xe9a2, Loc.T("kit.edit"), () => EditInline(kind, e, policyName, Load));
                var del = Ui.IconButton(0xe92e, Loc.T("iam.perm.deleteInline", policyName), async () =>
                {
                    var ok = await Destroy(Loc.T("iam.confirm.inline", policyName), Loc.T("iam.confirm.inlineWarn"), [(Loc.T("iam.col.name"), e.Name), (Loc.T("iam.perm.policyName"), policyName)], () => Ops.DeleteInlineAsync(kind, e.Name, policyName));
                    if (ok) { Say("good", Loc.T("iam.perm.inlineDeleted", policyName)); Load(); }
                });
                host.Children.Add(Row(policyName, "", edit, del));
            }
            host.Children.Add(K.Buttons(Ui.Action(Loc.T("iam.perm.addInline"), () => EditInline(kind, e, null, Load), "Outlined", 0xe145)));
            if (kind != IamKind.Group)
            {
                host.Children.Add(K.Divider());
                host.Children.Add(Ui.Text(Loc.T("iam.perm.boundary"), Tokens.Type.Body, "Tx", FontWeights.Medium));
                host.Children.Add(Ui.Muted(Loc.T("iam.perm.boundaryHelp")));
                var current = Ui.Text(boundary ?? Loc.T("kit.none"), Tokens.Type.Body, "Tx", mono: boundary is not null); if (boundary is not null) current.Tag = "literal";
                host.Children.Add(current);
                var all = _lists.GetValueOrDefault("policies", []).Select(x => (x.Arn, x.Name)).ToList();
                if (all.Count > 0)
                {
                    var pick = new Drop(all, boundary ?? all[0].Arn, Loc.T("iam.perm.boundary"), literal: true, minWidth: 260);
                    var set = Ui.Action(Loc.T("iam.perm.setBoundary"), async () => { if (await Do(() => Ops.SetBoundaryAsync(kind, e.Name, pick.Value), Loc.T("iam.saved", e.Name))) Load(); }, "Outlined");
                    var clear = Ui.Action(Loc.T("iam.perm.clearBoundary"), async () => { if (await Do(() => Ops.SetBoundaryAsync(kind, e.Name, null), Loc.T("iam.saved", e.Name))) Load(); }, "Quiet");
                    clear.IsEnabled = boundary is not null;
                    host.Children.Add(new Border { Height = 6 }); host.Children.Add(Ui.Row(pick, new Border { Width = 8 }, set, clear));
                }
            }
        }
        Load();
        host.Children.Add(Ui.Muted(Loc.T("tbl.loading")));
        return host;
    }

    private static FrameworkElement Row(string title, string detail, params UIElement[] actions)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        var t = Ui.Text(title, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); t.Tag = "literal"; text.Children.Add(t);
        if (detail.Length > 0) { var d = Ui.Text(detail, Tokens.Type.Caption, "Mut", mono: true, wrap: false); d.Tag = "literal"; text.Children.Add(d); }
        var buttons = Ui.Row(actions); Grid.SetColumn(buttons, 1);
        grid.Children.Add(text); grid.Children.Add(buttons);
        return grid;
    }

    private void EditInline(IamKind kind, IamEntry e, string? existing, Action reload)
    {
        var name = K.Line(existing ?? "", Loc.T("iam.perm.policyName")); name.IsEnabled = existing is null;
        var editor = new PolicyEditor(Loc.T("iam.perm.inline"), IamOps.DefaultPolicy, PolicyKind.Identity, [(Loc.T("iam.tpl.readS3"), IamOps.DefaultPolicy), (Loc.T("iam.tpl.allSqs"), "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"sqs:*\",\"Resource\":\"*\"}]}")], 220);
        editor.Text = K.Pretty(IamOps.DefaultPolicy);
        if (existing is not null) _ = Task.Run(async () => { try { var d = await new IamOps(Client!).InlineAsync(kind, e.Name, existing); await Application.Current.Dispatcher.InvokeAsync(() => editor.Text = K.Pretty(d)); } catch (Exception) { } });
        var body = new StackPanel { Children = { K.Field(Loc.T("iam.perm.policyName"), name), editor } };
        Form(Loc.T(existing is null ? "iam.perm.addInline" : "kit.edit"), body, Loc.T("kit.save"), async () =>
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(name.Text.Trim(), @"^[\w+=,.@-]{1,128}$")) return Loc.T("iam.nameBad");
            if (editor.Check() > 0) return Loc.T("iam.policy.errors");
            await Ops.PutInlineAsync(kind, e.Name, name.Text.Trim(), K.Compact(editor.Text));
            Say("good", Loc.T("iam.saved", e.Name));
            return null;
        }, reload, 700);
    }

    // ---- user: groups and access keys ---------------------------------------------------------------------

    private FrameworkElement UserGroupsTab(IamEntry u)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var mine = await new IamOps(Client!).GroupsForUserAsync(u.Name);
                await EnsureAsync("groups");
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    if (mine.Count == 0) host.Children.Add(Ui.Muted(Loc.T("iam.groups.none")));
                    foreach (var g in mine) { var group = g; host.Children.Add(Row(g, "", Ui.IconButton(0xe5cd, Loc.T("iam.groups.leave", g), async () => { if (await Do(() => Ops.RemoveFromGroupAsync(u.Name, group), Loc.T("iam.groups.left", group))) Load(); }))); }
                    var options = _lists.GetValueOrDefault("groups", []).Where(x => !mine.Contains(x.Name)).Select(x => (x.Name, x.Name)).ToList();
                    if (options.Count > 0)
                    {
                        var pick = new Drop(options, options[0].Item1, Loc.T("iam.groups.pick"), literal: true, minWidth: 220);
                        var add = Ui.Action(Loc.T("iam.groups.join"), async () => { if (await Do(() => Ops.AddToGroupAsync(u.Name, pick.Value), Loc.T("iam.groups.joined", pick.Value))) Load(); }, "Outlined", 0xe145);
                        host.Children.Add(new Border { Height = 10 }); host.Children.Add(Ui.Row(pick, new Border { Width = 8 }, add));
                    }
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return host;
    }

    private FrameworkElement KeysTab(IamEntry u)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var keys = await new IamOps(Client!).AccessKeysAsync(u.Name);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    host.Children.Add(Ui.Muted(Loc.T("iam.keys.help")));
                    if (keys.Count == 0) host.Children.Add(Ui.Muted(Loc.T("iam.keys.none")));
                    foreach (var k in keys)
                    {
                        var key = k;
                        var toggle = Ui.Action(key.Status == "Active" ? Loc.T("iam.keys.deactivate") : Loc.T("iam.keys.activate"), async () => { if (await Do(() => Ops.SetAccessKeyStatusAsync(u.Name, key.Id, key.Status != "Active"), Loc.T("iam.saved", u.Name))) Load(); }, "Outlined");
                        var del = Ui.IconButton(0xe92e, Loc.T("iam.keys.delete", key.Id), async () =>
                        {
                            var ok = await Destroy(Loc.T("iam.confirm.key", key.Id), Loc.T("iam.confirm.keyWarn"), [(Loc.T("iam.col.name"), u.Name), (Loc.T("iam.keys.id"), key.Id)], () => Ops.DeleteAccessKeyAsync(u.Name, key.Id));
                            if (ok) { Say("good", Loc.T("iam.keys.deleted", key.Id)); Load(); }
                        });
                        host.Children.Add(Row(key.Id, key.Status + "  ·  " + key.Created, toggle, del));
                    }
                    host.Children.Add(new Border { Height = 8 });
                    host.Children.Add(K.Buttons(Ui.Action(Loc.T("iam.keys.create"), async () =>
                    {
                        NewAccessKey? made = null;
                        if (!await Do(async () => made = await Ops.CreateAccessKeyAsync(u.Name))) return;
                        ShowSecret(u.Name, made!); Load();
                    }, "Filled", 0xe145)));
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return host;
    }

    private void ShowSecret(string user, NewAccessKey key)
    {
        var id = K.Line(key.Id, Loc.T("iam.keys.id")); id.IsReadOnly = true;
        var secret = K.Line(key.Secret, Loc.T("iam.keys.secret")); secret.IsReadOnly = true;
        var copyId = Ui.Action(Loc.T("kit.copy", Loc.T("iam.keys.id")), () => Ui.CopyToClipboard(key.Id), "Outlined", 0xe14d);
        var copySecret = Ui.Action(Loc.T("kit.copy", Loc.T("iam.keys.secret")), () => Ui.CopyToClipboard(key.Secret), "Outlined", 0xe14d);
        Show(Loc.T("iam.keys.created", user), new StackPanel { Children = { K.Notice("warn", Loc.T("iam.keys.once")), new Border { Height = 12 }, K.Field(Loc.T("iam.keys.id"), id), K.Field(Loc.T("iam.keys.secret"), secret), K.Buttons(copyId, copySecret) } }, 600);
    }

    // ---- group members and role trust -----------------------------------------------------------------------

    private FrameworkElement MembersTab(IamEntry g)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var members = await new IamOps(Client!).MembersAsync(g.Name);
                await EnsureAsync("users");
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    if (members.Count == 0) host.Children.Add(Ui.Muted(Loc.T("iam.members.none")));
                    foreach (var m in members) { var user = m; host.Children.Add(Row(m, "", Ui.IconButton(0xe5cd, Loc.T("iam.members.remove", m), async () => { if (await Do(() => Ops.RemoveFromGroupAsync(user, g.Name), Loc.T("iam.members.removed", user))) Load(); }))); }
                    var options = _lists.GetValueOrDefault("users", []).Where(x => !members.Contains(x.Name)).Select(x => (x.Name, x.Name)).ToList();
                    if (options.Count > 0)
                    {
                        var pick = new Drop(options, options[0].Item1, Loc.T("iam.members.pick"), literal: true, minWidth: 220);
                        var add = Ui.Action(Loc.T("iam.members.add"), async () => { if (await Do(() => Ops.AddToGroupAsync(pick.Value, g.Name), Loc.T("iam.members.added", pick.Value))) Load(); }, "Outlined", 0xe145);
                        host.Children.Add(new Border { Height = 10 }); host.Children.Add(Ui.Row(pick, new Border { Width = 8 }, add));
                    }
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return host;
    }

    private FrameworkElement TrustTab(IamEntry role)
    {
        var editor = new PolicyEditor(Loc.T("iam.tab.trust"), "", PolicyKind.Trust, TrustTemplates(), 220);
        _ = Task.Run(async () =>
        {
            try { var t = await new IamOps(Client!).TrustAsync(role.Name); await Application.Current.Dispatcher.InvokeAsync(() => editor.Text = K.Pretty(t)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        var save = Ui.Action(Loc.T("iam.trust.save"), async () =>
        {
            if (editor.Check() > 0) { Say("warn", Loc.T("iam.policy.errors")); return; }
            await Do(() => Ops.SetTrustAsync(role.Name, K.Compact(editor.Text)), Loc.T("iam.saved", role.Name));
        }, "Filled", 0xe161);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { Ui.Muted(Loc.T("iam.trust.help")), new Border { Height = 8 }, editor, new Border { Height = 8 }, K.Buttons(save) } };
    }

    private List<(string, string)> TrustTemplates() =>
    [
        (Loc.T("iam.trust.account"), IamOps.DefaultTrust(Account)), ("EC2", IamOps.ServiceTrust("ec2.amazonaws.com")), ("Lambda", IamOps.ServiceTrust("lambda.amazonaws.com")),
    ];
}
