using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.Iam;

public sealed partial class IamPage
{
    private static readonly Regex NamePattern = new(@"^[\w+=,.@-]{1,64}$", RegexOptions.Compiled);

    // ---- create user, group or role -------------------------------------------------------------------------

    private async void Create(IamKind kind)
    {
        await EnsureAsync("policies");
        if (kind == IamKind.User) await EnsureAsync("groups");
        var key = KindKey(kind);
        var name = K.Line("", Loc.T("iam.col.name")); name.MinWidth = 280;
        var path = K.Line("/", Loc.T("iam.col.path"));
        var description = K.Line("", Loc.T("kit.description")); var session = K.Line("3600", Loc.T("iam.role.session"));
        var trustPick = new Drop(TrustTemplates().Select(t => (t.Item2, t.Item1)).ToList(), IamOps.DefaultTrust(Account), Loc.T("iam.trust.template"), minWidth: 220);
        var trust = new PolicyEditor(Loc.T("iam.tab.trust"), K.Pretty(IamOps.DefaultTrust(Account)), PolicyKind.Trust, null, 150);
        trustPick.Changed += v => trust.Text = K.Pretty(v);
        var makeKey = K.Check(Loc.T("iam.w.makeKey"), false);
        var policies = _lists.GetValueOrDefault("policies", []).Take(60).Select(p => (Entry: p, Box: K.Check(p.Name, false))).ToList();
        var groups = _lists.GetValueOrDefault("groups", []).Select(g => (Entry: g, Box: K.Check(g.Name, false))).ToList();
        var tags = new TagEditor(); var review = new StackPanel();

        FrameworkElement StepDetails()
        {
            var panel = new StackPanel { Children = { K.InfoCard(Loc.T("iam.w.details"), Loc.T("iam.w.info." + key)), K.Field(Loc.T("iam.col.name"), name, Loc.T("iam.w.nameHint")), K.Field(Loc.T("iam.col.path"), path, Loc.T("iam.w.pathHint")) } };
            if (kind == IamKind.Role)
            {
                panel.Children.Add(K.Field(Loc.T("iam.trust.template"), trustPick)); panel.Children.Add(trust);
                panel.Children.Add(new Border { Height = 12 }); panel.Children.Add(K.Field(Loc.T("kit.description"), description)); panel.Children.Add(K.Field(Loc.T("iam.role.session"), session, "3600 - 43200"));
            }
            if (kind == IamKind.User) panel.Children.Add(makeKey);
            return panel;
        }
        string? ValidDetails()
        {
            if (!NamePattern.IsMatch(name.Text.Trim())) return Loc.T("iam.nameBad");
            if (_lists.GetValueOrDefault(key, []).Any(e => e.Name == name.Text.Trim())) return Loc.T("iam.w.nameUsed");
            if (!Regex.IsMatch(path.Text.Trim(), @"^/([\x21-\x7e]+/)?$")) return Loc.T("iam.w.pathBad");
            if (kind != IamKind.Role) return null;
            if (!int.TryParse(session.Text.Trim(), out var s) || s is < 3600 or > 43200) return Loc.T("iam.role.sessionBad");
            return trust.Check() > 0 ? Loc.T("iam.policy.errors") : null;
        }
        FrameworkElement StepPermissions()
        {
            var panel = new StackPanel { Children = { K.InfoCard(Loc.T("iam.w.permissions"), Loc.T("iam.w.permissionsInfo")), Ui.Text(Loc.T("iam.perm.managed"), Tokens.Type.Body, "Tx", FontWeights.Medium) } };
            if (policies.Count == 0) panel.Children.Add(Ui.Muted(Loc.T("iam.perm.noManaged")));
            foreach (var p in policies) panel.Children.Add(p.Box);
            if (kind == IamKind.User)
            {
                panel.Children.Add(K.Divider()); panel.Children.Add(Ui.Text(Loc.T("iam.tab.groups"), Tokens.Type.Body, "Tx", FontWeights.Medium));
                if (groups.Count == 0) panel.Children.Add(Ui.Muted(Loc.T("iam.groups.none")));
                foreach (var g in groups) panel.Children.Add(g.Box);
            }
            return panel;
        }
        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) =>
            {
                if (!host.IsVisible) return;
                review.Children.Clear();
                var chosen = policies.Where(p => p.Box.IsChecked == true).Select(p => p.Entry.Name).ToList();
                var rows = new List<(string, string, bool)> { (Loc.T("iam.col.name"), name.Text.Trim(), true), (Loc.T("iam.col.path"), path.Text.Trim(), true), (Loc.T("iam.perm.managed"), chosen.Count == 0 ? Loc.T("kit.none") : string.Join(", ", chosen), chosen.Count > 0) };
                if (kind == IamKind.User) rows.Add((Loc.T("iam.tab.groups"), groups.Any(g => g.Box.IsChecked == true) ? string.Join(", ", groups.Where(g => g.Box.IsChecked == true).Select(g => g.Entry.Name)) : Loc.T("kit.none"), true));
                if (kind == IamKind.Role) rows.Add((Loc.T("iam.role.session"), session.Text.Trim(), true));
                review.Children.Add(K.Props(rows, 2));
            };
            host.Children.Add(K.InfoCard(Loc.T("kit.review"), Loc.T("kit.reviewHelp"))); host.Children.Add(review);
            if (kind != IamKind.Group) { host.Children.Add(K.Divider()); host.Children.Add(Ui.Text(Loc.T("kit.tags"), Tokens.Type.Body, "Tx", FontWeights.Medium)); host.Children.Add(tags); }
            return host;
        }

        Wizard(Loc.T("iam.create." + key),
        [
            new(Loc.T("iam.w.details"), StepDetails, ValidDetails), new(Loc.T("iam.w.permissions"), StepPermissions), new(Loc.T("kit.review"), StepReview),
        ], Loc.T("kit.create"), async () =>
        {
            var n = name.Text.Trim();
            try
            {
                switch (kind)
                {
                    case IamKind.User: await Ops.CreateUserAsync(n, path.Text.Trim()); break;
                    case IamKind.Group: await Ops.CreateGroupAsync(n, path.Text.Trim()); break;
                    default: await Ops.CreateRoleAsync(n, K.Compact(trust.Text), description.Text, int.Parse(session.Text.Trim(), CultureInfo.InvariantCulture), path.Text.Trim()); break;
                }
                foreach (var p in policies.Where(p => p.Box.IsChecked == true)) await Ops.AttachAsync(kind, n, p.Entry.Arn);
                if (kind == IamKind.User) foreach (var g in groups.Where(g => g.Box.IsChecked == true)) await Ops.AddToGroupAsync(n, g.Entry.Name);
                if (kind != IamKind.Group && tags.Tags.Count > 0) await Ops.SetTagsAsync(kind, n, tags.Tags.ToList());
                Say("good", Loc.T("iam.created", n));
                _ = ReloadAndSelect(n);
                if (kind == IamKind.User && makeKey.IsChecked == true) { var made = await Ops.CreateAccessKeyAsync(n); Application.Current.Dispatcher.BeginInvoke(() => ShowSecret(n, made)); }
                return null;
            }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadAndSelect(string name)
    {
        if (_view is null) return;
        await _view.ReloadAsync(false);
        _view.Table.Activate(name);
    }

    // ---- managed policies -----------------------------------------------------------------------------------

    private FrameworkElement PoliciesSection()
    {
        Column<IamEntry>[] columns =
        [
            new("name", Loc.T("iam.col.name"), e => e.Name, 0, IsLink: true),
            new("kind", Loc.T("kit.type"), e => e.Arn.Contains(":aws:policy/", StringComparison.Ordinal) ? Loc.T("iam.policy.builtin") : Loc.T("iam.policy.custom"), 130, LiteralText: false),
            new("attached", Loc.T("iam.col.attached"), e => e.Extra, 110, Mono: true, Sort: e => int.TryParse(e.Extra, out var n) ? n : 0),
            new("created", Loc.T("kit.created"), e => e.Created, 200, Mono: true, Default: false),
            new("arn", Loc.T("kit.arn"), e => e.Arn, 0, Mono: true, Default: false),
        ];
        var view = _view = new ListView<IamEntry>(this, Loc.T("iam.nav.policies"), columns, e => e.Arn, "iam.policies", Loc.T("iam.filter.policies"), Loc.T("iam.empty.policies"), async () => (await Ops.PoliciesAsync()).OrderBy(e => e.Arn.Contains(":aws:policy/", StringComparison.Ordinal)).ThenBy(e => e.Name, StringComparer.Ordinal).ToList(), PolicyDetails);
        view.Loaded += l => Remember("policies", l);
        view.Table.EmptyAction = (Loc.T("iam.create.policies"), CreatePolicy);
        view.Table.BulkActions.Add(new(Loc.T("iam.act.copyArn"), s => { Ui.CopyToClipboard(s[0].Arn); Context.Notify(Loc.T("kit.copied", Loc.T("kit.arn")), "good"); }, Single: true));
        view.Table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeletePolicies(view, s)));
        OnReload(() => _ = view.ReloadAsync(true));
        _ = view.ReloadAsync(false);
        var create = Ui.Action(Loc.T("iam.create.policies"), CreatePolicy, "Filled", 0xe145);
        return Frame(Loc.T("iam.nav.policies"), Loc.T("iam.help.policies"), view.Split, null, null, view.Table.RefreshButton(), view.Table.ActionsButton(), create);
    }

    private async Task DeletePolicies(ListView<IamEntry> view, IReadOnlyList<IamEntry> selected)
    {
        var ok = await Destroy(Loc.T("iam.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("iam.confirm.deletePolicyWarn"),
            selected.Select(e => (Loc.T("iam.col.name"), e.Name)).Append((Loc.T("iam.col.attached"), selected.Sum(e => int.TryParse(e.Extra, out var n) ? n : 0).ToString(CultureInfo.InvariantCulture))).ToList(),
            async () => { foreach (var e in selected) await Ops.DeletePolicyAsync(e.Arn); });
        if (ok) { Say("good", Loc.T("iam.deleted", string.Join(", ", selected.Select(e => e.Name)))); await view.ReloadAsync(false); }
    }

    private FrameworkElement PolicyDetails(IamEntry p)
    {
        var name = Ui.Heading(p.Name); name.Tag = "literal";
        var tabs = new TabStrip(
        [
            ("document", Loc.T("iam.tab.document"), () => PolicyDocumentTab(p)),
            ("versions", Loc.T("iam.tab.versions"), () => PolicyVersionsTab(p)),
        ], _tab is "document" or "versions" ? _tab : "document");
        tabs.Changed += t => _tab = t;
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { name, new Border { Height = 4 }, K.Copyable(Loc.T("kit.arn"), p.Arn, Context), tabs } });
    }

    private FrameworkElement PolicyDocumentTab(IamEntry p)
    {
        var box = K.Code("", Loc.T("iam.tab.document"), 220, readOnly: true);
        _ = Task.Run(async () =>
        {
            try
            {
                var ops = new IamOps(Client!);
                var versions = await ops.VersionsAsync(p.Arn);
                var def = versions.FirstOrDefault(v => v.Default)?.Id ?? "v1";
                var doc = await ops.VersionDocumentAsync(p.Arn, def);
                await Application.Current.Dispatcher.InvokeAsync(() => box.Text = K.Pretty(doc));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        var edit = Ui.Action(Loc.T("iam.policy.newVersion"), () => NewVersion(p, box.Text), "Filled", 0xe3c9);
        var copy = Ui.Action(Loc.T("kit.copy", "JSON"), () => Ui.CopyToClipboard(box.Text), "Outlined", 0xe14d);
        return new StackPanel { Margin = new Thickness(0, 12, 0, 0), Children = { box, new Border { Height = 8 }, K.Buttons(edit, copy), Ui.Muted(Loc.T("iam.policy.attachedHint")) } };
    }

    private void NewVersion(IamEntry p, string current)
    {
        var editor = new PolicyEditor(Loc.T("iam.tab.document"), current, PolicyKind.Identity, null, 240);
        var makeDefault = K.Check(Loc.T("iam.policy.makeDefault"), true);
        Form(Loc.T("iam.policy.newVersion"), new StackPanel { Children = { editor, new Border { Height = 8 }, makeDefault } }, Loc.T("kit.save"), async () =>
        {
            if (editor.Check() > 0) return Loc.T("iam.policy.errors");
            await Ops.NewVersionAsync(p.Arn, K.Compact(editor.Text), makeDefault.IsChecked == true);
            Say("good", Loc.T("iam.saved", p.Name));
            return null;
        }, () => _ = _view!.ReloadAndReopenAsync(), 700);
    }

    private FrameworkElement PolicyVersionsTab(IamEntry p)
    {
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var versions = await new IamOps(Client!).VersionsAsync(p.Arn);
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    foreach (var v in versions)
                    {
                        var version = v;
                        var actions = new List<UIElement>();
                        if (version.Default) actions.Add(Ui.Pill(Loc.T("iam.policy.default"), "GoodC", "Good"));
                        else
                        {
                            actions.Add(Ui.Action(Loc.T("iam.policy.setDefault"), async () => { if (await Do(() => Ops.SetDefaultVersionAsync(p.Arn, version.Id), Loc.T("iam.saved", p.Name))) Load(); }, "Outlined"));
                            actions.Add(Ui.IconButton(0xe872, Loc.T("iam.policy.deleteVersion", version.Id), async () =>
                            {
                                var ok = await Destroy(Loc.T("iam.confirm.version", version.Id), Loc.T("iam.confirm.versionWarn"), [(Loc.T("iam.col.name"), p.Name), (Loc.T("iam.policy.version"), version.Id)], () => Ops.DeleteVersionAsync(p.Arn, version.Id));
                                if (ok) { Say("good", Loc.T("iam.policy.versionDeleted", version.Id)); Load(); }
                            }));
                        }
                        actions.Insert(0, Ui.Action(Loc.T("iam.policy.view"), async () =>
                        {
                            string doc = "";
                            if (await Do(async () => doc = await Ops.VersionDocumentAsync(p.Arn, version.Id))) Show(Loc.T("iam.policy.versionTitle", version.Id), K.Code(K.Pretty(doc), Loc.T("iam.tab.document"), 240, readOnly: true), 620);
                        }, "Quiet"));
                        host.Children.Add(Row(version.Id, version.Created, actions.ToArray()));
                    }
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return host;
    }

    private void CreatePolicy()
    {
        var name = K.Line("", Loc.T("iam.col.name")); name.MinWidth = 280;
        var description = K.Line("", Loc.T("kit.description"));
        var editor = new PolicyEditor(Loc.T("iam.tab.document"), K.Pretty(IamOps.DefaultPolicy), PolicyKind.Identity, [(Loc.T("iam.tpl.readS3"), IamOps.DefaultPolicy), (Loc.T("iam.tpl.allSqs"), "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"sqs:*\",\"Resource\":\"*\"}]}"), (Loc.T("iam.tpl.denyDelete"), "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Deny\",\"Action\":[\"s3:DeleteObject\",\"s3:DeleteBucket\"],\"Resource\":\"*\"}]}")], 260);
        var review = new StackPanel();
        FrameworkElement StepDetails() => new StackPanel { Children = { K.InfoCard(Loc.T("iam.w.details"), Loc.T("iam.w.info.policies")), K.Field(Loc.T("iam.col.name"), name, Loc.T("iam.w.nameHint")), K.Field(Loc.T("kit.description"), description) } };
        string? ValidDetails() => !NamePattern.IsMatch(name.Text.Trim()) ? Loc.T("iam.nameBad") : _lists.GetValueOrDefault("policies", []).Any(e => e.Name == name.Text.Trim() && !e.Arn.Contains(":aws:policy/", StringComparison.Ordinal)) ? Loc.T("iam.w.nameUsed") : null;
        FrameworkElement StepDocument() => new StackPanel { Children = { K.InfoCard(Loc.T("iam.w.document"), Loc.T("iam.w.documentInfo")), editor } };
        string? ValidDocument() => editor.Check() > 0 ? Loc.T("iam.policy.errors") : null;
        FrameworkElement StepReview()
        {
            var host = new StackPanel();
            host.IsVisibleChanged += (_, _) => { if (!host.IsVisible) return; review.Children.Clear(); review.Children.Add(K.Props([(Loc.T("iam.col.name"), name.Text.Trim(), true), (Loc.T("kit.description"), description.Text, true)], 2)); review.Children.Add(K.Code(K.Pretty(editor.Text), Loc.T("iam.tab.document"), 160, readOnly: true)); };
            host.Children.Add(K.InfoCard(Loc.T("kit.review"), Loc.T("kit.reviewHelp"))); host.Children.Add(review);
            return host;
        }
        Wizard(Loc.T("iam.create.policies"), [new(Loc.T("iam.w.details"), StepDetails, ValidDetails), new(Loc.T("iam.w.document"), StepDocument, ValidDocument), new(Loc.T("kit.review"), StepReview)], Loc.T("kit.create"), async () =>
        {
            try { await Ops.CreatePolicyAsync(name.Text.Trim(), K.Compact(editor.Text), description.Text); Say("good", Loc.T("iam.created", name.Text.Trim())); _ = ReloadPolicies(); return null; }
            catch (Exception e) when (e is not OperationCanceledException) { return Describe(e); }
        });
    }

    private async Task ReloadPolicies() { if (_view is not null) await _view.ReloadAsync(false); }

    // ---- instance profiles ----------------------------------------------------------------------------------

    private FrameworkElement ProfilesSection()
    {
        Column<IamEntry>[] columns =
        [
            new("name", Loc.T("iam.col.name"), e => e.Name, 0, IsLink: true), new("created", Loc.T("kit.created"), e => e.Created, 200, Mono: true),
            new("id", Loc.T("iam.col.id"), e => e.Id, 200, Mono: true, Default: false), new("arn", Loc.T("kit.arn"), e => e.Arn, 0, Mono: true, Default: false),
        ];
        var view = _view = new ListView<IamEntry>(this, Loc.T("iam.nav.profiles"), columns, e => e.Name, "iam.profiles", Loc.T("iam.filter.profiles"), Loc.T("iam.empty.profiles"), () => Ops.InstanceProfilesAsync(), ProfileDetails);
        view.Loaded += l => Remember("profiles", l);
        view.Table.EmptyAction = (Loc.T("iam.create.profiles"), CreateProfile);
        view.Table.BulkActions.Add(new(Loc.T("kit.delete"), s => _ = DeleteProfiles(view, s)));
        OnReload(() => _ = view.ReloadAsync(true));
        _ = view.ReloadAsync(false);
        var create = Ui.Action(Loc.T("iam.create.profiles"), CreateProfile, "Filled", 0xe145);
        return Frame(Loc.T("iam.nav.profiles"), Loc.T("iam.help.profiles"), view.Split, null, null, view.Table.RefreshButton(), view.Table.ActionsButton(), create);
    }

    private void CreateProfile()
    {
        var name = K.Line("", Loc.T("iam.col.name")); name.MinWidth = 280;
        Form(Loc.T("iam.create.profiles"), K.Field(Loc.T("iam.col.name"), name, Loc.T("iam.w.nameHint")), Loc.T("kit.create"), async () =>
        {
            if (!NamePattern.IsMatch(name.Text.Trim())) return Loc.T("iam.nameBad");
            await Ops.CreateInstanceProfileAsync(name.Text.Trim());
            Say("good", Loc.T("iam.created", name.Text.Trim()));
            return null;
        }, () => _ = ReloadPolicies());
    }

    private async Task DeleteProfiles(ListView<IamEntry> view, IReadOnlyList<IamEntry> selected)
    {
        var ok = await Destroy(Loc.T("iam.confirm.delete", selected.Count == 1 ? selected[0].Name : selected.Count.ToString(CultureInfo.InvariantCulture)), Loc.T("iam.confirm.deleteWarn"), selected.Select(e => (Loc.T("iam.col.name"), e.Name)).ToList(),
            async () => { foreach (var e in selected) await Ops.DeleteInstanceProfileAsync(e.Name); });
        if (ok) { Say("good", Loc.T("iam.deleted", string.Join(", ", selected.Select(e => e.Name)))); await view.ReloadAsync(false); }
    }

    private FrameworkElement ProfileDetails(IamEntry p)
    {
        var name = Ui.Heading(p.Name); name.Tag = "literal";
        var host = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        void Load() => _ = Task.Run(async () =>
        {
            try
            {
                var roles = await new IamOps(Client!).ProfileRolesAsync(p.Name);
                await EnsureAsync("roles");
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    host.Children.Clear();
                    host.Children.Add(Ui.Text(Loc.T("iam.nav.roles"), Tokens.Type.Body, "Tx", FontWeights.Medium));
                    if (roles.Count == 0) host.Children.Add(Ui.Muted(Loc.T("iam.profile.noRoles")));
                    foreach (var r in roles) { var role = r; host.Children.Add(Row(r, "", Ui.IconButton(0xe5cd, Loc.T("iam.profile.remove", r), async () => { if (await Do(() => Ops.RemoveRoleFromProfileAsync(p.Name, role), Loc.T("iam.saved", p.Name))) Load(); }))); }
                    var options = _lists.GetValueOrDefault("roles", []).Where(x => !roles.Contains(x.Name)).Select(x => (x.Name, x.Name)).ToList();
                    if (options.Count > 0 && roles.Count == 0)
                    {
                        var pick = new Drop(options, options[0].Item1, Loc.T("iam.profile.pick"), literal: true, minWidth: 220);
                        var add = Ui.Action(Loc.T("iam.profile.add"), async () => { if (await Do(() => Ops.AddRoleToProfileAsync(p.Name, pick.Value), Loc.T("iam.saved", p.Name))) Load(); }, "Outlined", 0xe145);
                        host.Children.Add(new Border { Height = 10 }); host.Children.Add(Ui.Row(pick, new Border { Width = 8 }, add));
                    }
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(ex))); }
        });
        Load();
        return Ui.Scroll(new StackPanel { Margin = new Thickness(16, 12, 48, 16), Children = { name, new Border { Height = 4 }, K.Copyable(Loc.T("kit.arn"), p.Arn, Context), host } });
    }
}
