using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;

namespace LocalCloud.Desktop.Pages.S3;

public sealed partial class S3Page
{
    private string _versionPrefix = "";

    // ---- versions -------------------------------------------------------------------------------------------

    private FrameworkElement VersionsSection()
    {
        var bucket = _bucket!;
        Column<VersionItem>[] columns =
        [
            new("key", Loc.T("s3.col.name"), v => v.Key, 0, IsLink: true),
            new("version", Loc.T("s3.versionId"), v => v.VersionId, 280, Mono: true),
            new("kind", Loc.T("kit.type"), v => v.DeleteMarker ? Loc.T("s3.deleteMarker") : Loc.T("s3.version"), 140, LiteralText: false),
            new("latest", Loc.T("s3.latest"), v => v.Latest ? Loc.T("kit.yes") : "", 90, LiteralText: false),
            new("size", Loc.T("s3.col.size"), v => v.DeleteMarker ? "-" : K.Bytes(v.Size), 100, Mono: true, Sort: v => v.Size),
            new("modified", Loc.T("s3.col.modified"), v => K.Time(v.Modified), 180, Mono: true, Sort: v => v.Modified ?? default),
        ];
        var list = new ListView<VersionItem>(this, Loc.T("s3.nav.versions"), columns, v => v.Key + "\u0001" + v.VersionId, "s3.versions", Loc.T("s3.versions.filter"), Loc.T("s3.versions.empty"), () => Ops.VersionsAsync(bucket, _versionPrefix),
            v => new StackPanel { Margin = new Thickness(16, 12, 48, 12), Children = { Ui.Heading(v.Key), new Border { Height = 8 }, K.Props([(Loc.T("s3.versionId"), v.VersionId, true), (Loc.T("kit.type"), v.DeleteMarker ? Loc.T("s3.deleteMarker") : Loc.T("s3.version"), false), (Loc.T("s3.col.modified"), K.Time(v.Modified), true), (Loc.T("s3.col.size"), v.DeleteMarker ? "-" : K.Bytes(v.Size), true)], 4) } });
        list.Table.BulkActions.Add(new(Loc.T("s3.act.restore"), s => _ = RestoreAsync(list, s[0]), Single: true));
        list.Table.BulkActions.Add(new(Loc.T("s3.act.deleteVersion"), s => _ = DeleteVersionsAsync(list, s)));
        OnReload(() => _ = list.ReloadAsync(true));
        _ = list.ReloadAsync(false);
        var prefix = K.Line(_versionPrefix, Loc.T("s3.versions.prefix")); prefix.MinWidth = 260;
        var apply = Ui.Action(Loc.T("s3.versions.apply"), () => { _versionPrefix = prefix.Text.Trim(); _ = list.ReloadAsync(false); }, "Outlined", 0xef7a);
        var notice = new Border();
        _ = Task.Run(async () =>
        {
            try { var v = await new S3Ops(Client!).VersioningAsync(bucket); if (v == "Enabled") return; await Application.Current.Dispatcher.InvokeAsync(() => notice.Child = K.Notice("info", Loc.T("s3.versions.off", v), Loc.T("s3.versioning.enable"), () => { _ = Do(() => Ops.SetVersioningAsync(bucket, true), Loc.T("s3.saved", bucket)); notice.Child = null; })); }
            catch (Exception) { }
        });
        var body = new StackPanel { Children = { notice, new Border { Height = 8 }, K.Field(Loc.T("s3.versions.prefix"), Ui.Row(prefix, new Border { Width = 8 }, apply)), list.Split } };
        return Frame(Loc.T("s3.nav.versions"), Loc.T("s3.versions.help"), body, null, null, list.Table.RefreshButton(), list.Table.ActionsButton());
    }

    private async Task RestoreAsync(ListView<VersionItem> list, VersionItem v)
    {
        if (v.DeleteMarker) { Say("warn", Loc.T("s3.restore.marker")); return; }
        if (await Do(() => Ops.RestoreVersionAsync(_bucket!, v.Key, v.VersionId), Loc.T("s3.restored", v.Key))) await list.ReloadAsync(false);
    }

    private async Task DeleteVersionsAsync(ListView<VersionItem> list, IReadOnlyList<VersionItem> selected)
    {
        var facts = new List<(string, string)> { (Loc.T("s3.col.name"), _bucket!), (Loc.T("s3.objects.count"), K.Num(selected.Count)) };
        facts.AddRange(selected.Take(3).Select(v => (Loc.T("s3.object"), v.Key + "  " + v.VersionId)));
        var ok = await Destroy(Loc.T("s3.confirm.deleteVersions", selected.Count), Loc.T("s3.confirm.deleteVersionsWarn"), facts, () => Ops.DeleteObjectsAsync(_bucket!, selected.Select(v => (v.Key, (string?)v.VersionId)).ToList()));
        if (ok) { Say("good", Loc.T("s3.objects.deleted", selected.Count)); await list.ReloadAsync(false); }
    }

    // ---- properties -----------------------------------------------------------------------------------------

    private FrameworkElement PropertiesSection()
    {
        var bucket = _bucket!;
        var versionHost = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        var tagHost = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        var siteHost = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        var notifyHost = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        void Versioning(string state)
        {
            versionHost.Children.Clear();
            var enabled = state == "Enabled";
            var seg = Ui.Segments([("Enabled", Loc.T("s3.versioning.enabled")), ("Suspended", Loc.T("s3.versioning.suspended"))], enabled ? "Enabled" : "Suspended", _ => { }, Loc.T("s3.versioning"));
            string choice = enabled ? "Enabled" : "Suspended";
            seg = Ui.Segments([("Enabled", Loc.T("s3.versioning.enabled")), ("Suspended", Loc.T("s3.versioning.suspended"))], choice, v => choice = v, Loc.T("s3.versioning"));
            versionHost.Children.Add(Ui.Muted(Loc.T("s3.versioning.current", state == "Off" ? Loc.T("kit.off") : state))); versionHost.Children.Add(new Border { Height = 8 }); versionHost.Children.Add(seg);
            versionHost.Children.Add(K.Buttons(Ui.Action(Loc.T("kit.save"), async () => { if (await Do(() => Ops.SetVersioningAsync(bucket, choice == "Enabled"), Loc.T("s3.saved", bucket))) Versioning(choice); }, "Filled", 0xe161)));
        }
        void Tags(IEnumerable<(string, string)> tags)
        {
            tagHost.Children.Clear();
            var editor = new TagEditor(tags);
            tagHost.Children.Add(editor); tagHost.Children.Add(new Border { Height = 8 });
            tagHost.Children.Add(Ui.Action(Loc.T("kit.saveTags"), async () => await Do(() => Ops.SetTagsAsync(bucket, null, editor.Tags.ToList()), Loc.T("kit.tagsSaved")), "Filled", 0xe161));
        }
        void Site(WebsiteConfig? site)
        {
            siteHost.Children.Clear();
            var on = K.Check(Loc.T("s3.site.enable"), site is not null); var index = K.Line(site?.Index ?? "index.html", Loc.T("s3.site.index")); var error = K.Line(site?.Error ?? "", Loc.T("s3.site.error"));
            siteHost.Children.Add(Ui.Muted(Loc.T("s3.site.help"))); siteHost.Children.Add(new Border { Height = 8 }); siteHost.Children.Add(on);
            siteHost.Children.Add(K.Field(Loc.T("s3.site.index"), index)); siteHost.Children.Add(K.Field(Loc.T("s3.site.error"), error));
            siteHost.Children.Add(K.Buttons(Ui.Action(Loc.T("kit.save"), async () =>
            {
                if (on.IsChecked == true && index.Text.Trim().Length == 0) { Say("warn", Loc.T("s3.site.bad")); return; }
                await Do(() => Ops.SetWebsiteAsync(bucket, on.IsChecked == true ? new WebsiteConfig(index.Text.Trim(), error.Text.Trim()) : null), Loc.T("s3.saved", bucket));
            }, "Filled", 0xe161)));
        }
        void Notifications(List<NotificationRule> rules)
        {
            notifyHost.Children.Clear();
            notifyHost.Children.Add(Ui.Muted(Loc.T("s3.notify.help")));
            if (rules.Count == 0) notifyHost.Children.Add(Ui.Muted(Loc.T("s3.notify.none")));
            foreach (var r in rules)
            {
                var rule = r;
                var del = Ui.IconButton(0xe872, Loc.T("s3.notify.delete", rule.Id), async () =>
                {
                    var ok = await Destroy(Loc.T("s3.confirm.notify", rule.Id), Loc.T("s3.confirm.notifyWarn"), [(Loc.T("s3.col.name"), bucket), (Loc.T("s3.notify.id"), rule.Id)], () => Ops.SetNotificationsAsync(bucket, rules.Where(x => x.Id != rule.Id).ToList()));
                    if (ok) { Say("good", Loc.T("s3.saved", bucket)); Notifications(rules.Where(x => x.Id != rule.Id).ToList()); }
                });
                notifyHost.Children.Add(Row(rule.Id, $"{rule.Kind}  {rule.Arn}  ·  {string.Join(", ", rule.Events)}" + (rule.Prefix.Length + rule.Suffix.Length > 0 ? $"  ·  {rule.Prefix}*{rule.Suffix}" : ""), del));
            }
            notifyHost.Children.Add(K.Buttons(Ui.Action(Loc.T("s3.notify.create"), () => AddNotification(bucket, rules, Notifications), "Outlined", 0xe145)));
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var ops = new S3Ops(Client!);
                var v = await ops.VersioningAsync(bucket); var t = await ops.TagsAsync(bucket); var w = await ops.WebsiteAsync(bucket); var n = await ops.NotificationsAsync(bucket);
                await Application.Current.Dispatcher.InvokeAsync(() => { Versioning(v); Tags(t.Select(x => (x.Key, x.Value))); Site(w); Notifications(n); });
            }
            catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
        });
        var body = new StackPanel { Children = { Container.Create(Loc.T("s3.versioning"), versionHost), Gap(), Container.Create(Loc.T("kit.tags"), tagHost), Gap(), Container.Create(Loc.T("s3.site"), siteHost), Gap(), Container.Create(Loc.T("s3.notify"), notifyHost) } };
        return Frame(Loc.T("s3.nav.properties"), Loc.T("s3.properties.help"), body);
    }

    private static FrameworkElement Gap() => new Border { Height = 12 };

    private static FrameworkElement Row(string title, string detail, params UIElement[] actions)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        var t = Ui.Text(title, Tokens.Type.Body, "Tx", FontWeights.Medium, mono: true, wrap: false); t.Tag = "literal"; text.Children.Add(t);
        if (detail.Length > 0) { var d = Ui.Text(detail, Tokens.Type.Caption, "Mut", mono: true); d.Tag = "literal"; text.Children.Add(d); }
        var buttons = Ui.Row(actions); Grid.SetColumn(buttons, 1);
        grid.Children.Add(text); grid.Children.Add(buttons);
        return grid;
    }

    private void AddNotification(string bucket, List<NotificationRule> rules, Action<List<NotificationRule>> show)
    {
        var id = K.Line("", Loc.T("s3.notify.id")); var arn = K.Line("", Loc.T("s3.notify.arn")); arn.MinWidth = 420;
        var kind = new Drop([("Queue", "SQS"), ("Topic", "SNS"), ("Function", "Lambda")], "Queue", Loc.T("kit.type"), literal: true);
        var created = K.Check("s3:ObjectCreated:*", true); var removed = K.Check("s3:ObjectRemoved:*", false);
        var prefix = K.Line("", Loc.T("s3.notify.prefix")); var suffix = K.Line("", Loc.T("s3.notify.suffix"));
        var body = new StackPanel { Children = { K.Field(Loc.T("s3.notify.id"), id), K.Field(Loc.T("kit.type"), kind), K.Field(Loc.T("s3.notify.arn"), arn, Loc.T("s3.notify.arnHint")), K.Field(Loc.T("s3.notify.events"), new StackPanel { Children = { created, removed } }), K.Field(Loc.T("s3.notify.prefix"), prefix), K.Field(Loc.T("s3.notify.suffix"), suffix) } };
        Form(Loc.T("s3.notify.create"), body, Loc.T("kit.save"), async () =>
        {
            if (id.Text.Trim().Length == 0 || !arn.Text.Trim().StartsWith("arn:", StringComparison.Ordinal)) return Loc.T("s3.notify.bad");
            var events = new List<string>(); if (created.IsChecked == true) events.Add("s3:ObjectCreated:*"); if (removed.IsChecked == true) events.Add("s3:ObjectRemoved:*");
            if (events.Count == 0) return Loc.T("s3.notify.needEvent");
            var next = rules.Where(r => r.Id != id.Text.Trim()).Append(new NotificationRule(id.Text.Trim(), kind.Value, arn.Text.Trim(), events, prefix.Text.Trim(), suffix.Text.Trim())).ToList();
            await Ops.SetNotificationsAsync(bucket, next);
            Say("good", Loc.T("s3.saved", bucket)); show(next);
            return null;
        }, null, 640);
    }

    // ---- permissions ----------------------------------------------------------------------------------------

    private FrameworkElement PermissionsSection()
    {
        var bucket = _bucket!;
        var pabHost = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        var policyHost = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        var corsHost = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        void Pab(PublicAccess p)
        {
            pabHost.Children.Clear();
            var boxes = new[] { K.Check(Loc.T("s3.pab.acls"), p.BlockAcls), K.Check(Loc.T("s3.pab.ignoreAcls"), p.IgnoreAcls), K.Check(Loc.T("s3.pab.policy"), p.BlockPolicy), K.Check(Loc.T("s3.pab.buckets"), p.RestrictBuckets) };
            pabHost.Children.Add(Ui.Muted(Loc.T("s3.pab.help"))); pabHost.Children.Add(new Border { Height = 8 });
            foreach (var b in boxes) pabHost.Children.Add(b);
            pabHost.Children.Add(K.Buttons(Ui.Action(Loc.T("kit.save"), async () => await Do(() => Ops.SetPublicAccessAsync(bucket, new PublicAccess(boxes[0].IsChecked == true, boxes[1].IsChecked == true, boxes[2].IsChecked == true, boxes[3].IsChecked == true)), Loc.T("s3.saved", bucket)), "Filled", 0xe161)));
        }
        void Policy(string? json)
        {
            policyHost.Children.Clear();
            var editor = new PolicyEditor(Loc.T("s3.policy"), json is null ? "" : K.Pretty(json), PolicyKind.Resource, [(Loc.T("s3.policy.publicRead"), S3Ops.StaticSitePolicy(bucket)), (Loc.T("s3.policy.accountRead"), S3Ops.ReadOnlyPolicy(bucket, Account))], 200);
            policyHost.Children.Add(Ui.Muted(Loc.T("s3.policy.help"))); policyHost.Children.Add(new Border { Height = 8 }); policyHost.Children.Add(editor); policyHost.Children.Add(new Border { Height = 8 });
            policyHost.Children.Add(K.Buttons(
                Ui.Action(Loc.T("s3.policy.save"), async () =>
                {
                    if (editor.Text.Trim().Length == 0) { Say("warn", Loc.T("s3.policy.empty")); return; }
                    if (editor.Check() > 0) { Say("warn", Loc.T("s3.policy.errors")); return; }
                    await Do(() => Ops.SetPolicyAsync(bucket, K.Compact(editor.Text)), Loc.T("s3.saved", bucket));
                }, "Filled", 0xe161),
                Ui.Action(Loc.T("s3.policy.delete"), async () =>
                {
                    var ok = await Destroy(Loc.T("s3.confirm.policy"), Loc.T("s3.confirm.policyWarn"), [(Loc.T("s3.col.name"), bucket)], () => Ops.DeletePolicyAsync(bucket));
                    if (ok) { Say("good", Loc.T("s3.saved", bucket)); Policy(null); }
                }, "Outlined", 0xe872)));
        }
        void Cors(List<CorsRule> rules)
        {
            corsHost.Children.Clear();
            corsHost.Children.Add(Ui.Muted(Loc.T("s3.cors.help")));
            if (rules.Count == 0) corsHost.Children.Add(Ui.Muted(Loc.T("s3.cors.none")));
            for (var i = 0; i < rules.Count; i++)
            {
                var index = i; var r = rules[i];
                var del = Ui.IconButton(0xe872, Loc.T("s3.cors.delete"), async () =>
                {
                    var ok = await Destroy(Loc.T("s3.confirm.cors"), Loc.T("s3.confirm.corsWarn"), [(Loc.T("s3.col.name"), bucket), (Loc.T("s3.cors.origins"), string.Join(", ", r.Origins))], () => Ops.SetCorsAsync(bucket, rules.Where((_, n) => n != index).ToList()));
                    if (ok) { Say("good", Loc.T("s3.saved", bucket)); Cors(rules.Where((_, n) => n != index).ToList()); }
                });
                corsHost.Children.Add(Row(string.Join(", ", r.Origins), string.Join(", ", r.Methods) + (r.Headers.Count > 0 ? "  ·  " + string.Join(", ", r.Headers) : "") + (r.MaxAge is { } a ? $"  ·  {a} s" : ""), del));
            }
            corsHost.Children.Add(K.Buttons(Ui.Action(Loc.T("s3.cors.create"), () => AddCors(bucket, rules, Cors), "Outlined", 0xe145)));
        }
        _ = Task.Run(async () =>
        {
            try
            {
                var ops = new S3Ops(Client!);
                var p = await ops.PublicAccessAsync(bucket); var pol = await ops.PolicyAsync(bucket); var c = await ops.CorsAsync(bucket);
                await Application.Current.Dispatcher.InvokeAsync(() => { Pab(p); Policy(pol); Cors(c); });
            }
            catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
        });
        var body = new StackPanel { Children = { Container.Create(Loc.T("s3.publicAccess"), pabHost), Gap(), Container.Create(Loc.T("s3.policy"), policyHost), Gap(), Container.Create(Loc.T("s3.cors"), corsHost) } };
        return Frame(Loc.T("s3.nav.permissions"), Loc.T("s3.permissions.help"), body);
    }

    private void AddCors(string bucket, List<CorsRule> rules, Action<List<CorsRule>> show)
    {
        var origins = K.Line("*", Loc.T("s3.cors.origins")); origins.MinWidth = 320;
        var methods = new[] { "GET", "PUT", "POST", "DELETE", "HEAD" }.Select(m => (M: m, Box: K.Check(m, m is "GET"))).ToList();
        var methodRow = new WrapPanel(); foreach (var m in methods) { m.Box.Margin = new Thickness(0, 0, 14, 0); methodRow.Children.Add(m.Box); }
        var headers = K.Line("*", Loc.T("s3.cors.headers")); var expose = K.Line("", Loc.T("s3.cors.expose")); var age = K.Line("3000", Loc.T("s3.cors.maxAge"));
        var body = new StackPanel { Children = { K.Field(Loc.T("s3.cors.origins"), origins, Loc.T("s3.cors.commaHint")), K.Field(Loc.T("s3.cors.methods"), methodRow), K.Field(Loc.T("s3.cors.headers"), headers, Loc.T("s3.cors.commaHint")), K.Field(Loc.T("s3.cors.expose"), expose), K.Field(Loc.T("s3.cors.maxAge"), age) } };
        Form(Loc.T("s3.cors.create"), body, Loc.T("kit.save"), async () =>
        {
            static List<string> Split(string t) => t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var o = Split(origins.Text); var m = methods.Where(x => x.Box.IsChecked == true).Select(x => x.M).ToList();
            if (o.Count == 0 || m.Count == 0) return Loc.T("s3.cors.bad");
            int? maxAge = int.TryParse(age.Text.Trim(), out var a) ? a : null;
            var next = rules.Append(new CorsRule(o, m, Split(headers.Text), Split(expose.Text), maxAge)).ToList();
            await Ops.SetCorsAsync(bucket, next);
            Say("good", Loc.T("s3.saved", bucket)); show(next);
            return null;
        }, null, 640);
    }

    // ---- management -----------------------------------------------------------------------------------------

    private FrameworkElement ManagementSection()
    {
        var bucket = _bucket!;
        var host = new StackPanel { Children = { Ui.Muted(Loc.T("tbl.loading")) } };
        void Render(List<LifecycleRule> rules)
        {
            host.Children.Clear();
            host.Children.Add(Ui.Muted(Loc.T("s3.life.help")));
            if (rules.Count == 0) host.Children.Add(Ui.Muted(Loc.T("s3.life.none")));
            for (var i = 0; i < rules.Count; i++)
            {
                var index = i; var r = rules[i];
                var detail = (r.Prefix.Length == 0 ? "*" : r.Prefix) + "  ·  " + (r.Enabled ? Loc.T("kit.on") : Loc.T("kit.off")) + (r.ExpireDays is { } e ? "  ·  " + Loc.T("s3.life.expiresIn", e) : "") + (r.NoncurrentDays is { } n ? "  ·  " + Loc.T("s3.life.oldIn", n) : "") + (r.AbortUploadDays is { } a ? "  ·  " + Loc.T("s3.life.abortIn", a) : "");
                var del = Ui.IconButton(0xe872, Loc.T("s3.life.delete", r.Id), async () =>
                {
                    var ok = await Destroy(Loc.T("s3.confirm.rule", r.Id), Loc.T("s3.confirm.ruleWarn"), [(Loc.T("s3.col.name"), bucket), (Loc.T("s3.life.id"), r.Id)], () => Ops.SetLifecycleAsync(bucket, rules.Where((_, k) => k != index).ToList()));
                    if (ok) { Say("good", Loc.T("s3.saved", bucket)); Render(rules.Where((_, k) => k != index).ToList()); }
                });
                var toggle = Ui.Action(r.Enabled ? Loc.T("s3.life.disable") : Loc.T("s3.life.enable"), async () =>
                {
                    var next = rules.Select((x, k) => k == index ? x with { Enabled = !x.Enabled } : x).ToList();
                    if (await Do(() => Ops.SetLifecycleAsync(bucket, next), Loc.T("s3.saved", bucket))) Render(next);
                }, "Quiet");
                host.Children.Add(Row(r.Id, detail, toggle, del));
            }
            host.Children.Add(K.Buttons(Ui.Action(Loc.T("s3.life.create"), () => AddRule(bucket, rules, Render), "Outlined", 0xe145)));
        }
        _ = Task.Run(async () =>
        {
            try { var rules = await new S3Ops(Client!).LifecycleAsync(bucket); await Application.Current.Dispatcher.InvokeAsync(() => Render(rules)); }
            catch (Exception e) when (e is not OperationCanceledException) { await Application.Current.Dispatcher.InvokeAsync(() => Say("bad", Describe(e))); }
        });
        return Frame(Loc.T("s3.nav.management"), Loc.T("s3.management.help"), Container.Create(Loc.T("s3.life"), host));
    }

    private void AddRule(string bucket, List<LifecycleRule> rules, Action<List<LifecycleRule>> show)
    {
        var id = K.Line("", Loc.T("s3.life.id")); var prefix = K.Line("", Loc.T("s3.life.prefix"));
        var expire = K.Line("30", Loc.T("s3.life.expire")); var old = K.Line("", Loc.T("s3.life.old")); var abort = K.Line("7", Loc.T("s3.life.abort"));
        var body = new StackPanel { Children = { K.InfoCard(Loc.T("s3.life.create"), Loc.T("s3.life.info")), K.Field(Loc.T("s3.life.id"), id), K.Field(Loc.T("s3.life.prefix"), prefix, Loc.T("s3.life.prefixHint")), K.Field(Loc.T("s3.life.expire"), expire, Loc.T("s3.life.blank")), K.Field(Loc.T("s3.life.old"), old, Loc.T("s3.life.blank")), K.Field(Loc.T("s3.life.abort"), abort, Loc.T("s3.life.blank")) } };
        Form(Loc.T("s3.life.create"), body, Loc.T("kit.save"), async () =>
        {
            static int? Days(string t) => int.TryParse(t.Trim(), out var d) && d > 0 ? d : null;
            if (id.Text.Trim().Length == 0 || rules.Any(r => r.Id == id.Text.Trim())) return Loc.T("s3.life.badId");
            var e = Days(expire.Text); var o = Days(old.Text); var a = Days(abort.Text);
            if (e is null && o is null && a is null) return Loc.T("s3.life.needAction");
            var next = rules.Append(new LifecycleRule(id.Text.Trim(), prefix.Text.Trim(), true, e, o, a)).ToList();
            await Ops.SetLifecycleAsync(bucket, next);
            Say("good", Loc.T("s3.saved", bucket)); show(next);
            return null;
        }, null, 640);
    }
}
