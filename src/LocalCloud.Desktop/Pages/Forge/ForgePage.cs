using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Pages.Forge;

[Page("forge", 440, "forge.page", Icon = 0xe2c3, Group = "system")]
public sealed class ForgePage : PageBase
{
    private string _folder = "", _account = "", _owner = "", _name = "", _upstream = "";
    private bool _public;
    private PublishRoute _route = PublishRoute.CreateNew;
    private IReadOnlyList<ForgeAccount> _accounts = [];
    public override IReadOnlyDictionary<string, Str> Strings => ForgeStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        _accounts = ForgeAccounts.List();
        if (_account.Length == 0) _account = _accounts.FirstOrDefault(a => a.Active)?.Login ?? _accounts.FirstOrDefault()?.Login ?? "";
        if (_owner.Length == 0) _owner = _account;
        var message = Ui.Text("", Tokens.Type.Body, "Tx"); AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        void Say(string t, string brush = "Tx") { message.Text = t; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }
        var search = new SearchBox(Loc.T("forge.search"), Loc.T("forge.search"));
        var list = new ListBox { MinHeight = 80, MaxHeight = 220 }; AutomationProperties.SetName(list, Loc.T("forge.accounts"));
        void RenderAccounts()
        {
            list.Items.Clear();
            foreach (var a in _accounts.Where(a => search.Matches(a.Login))) list.Items.Add(a.Login + (a.Active ? " · " + Loc.T("forge.active") : ""));
            if (list.Items.Count == 0) list.Items.Add(Loc.T("forge.noAccounts"));
        }
        search.Changed += RenderAccounts; RenderAccounts();
        string? Selected() => list.SelectedItem is string s ? s.Split(' ')[0] : null;
        var setActive = Ui.Action(Loc.T("forge.setActive"), () => { if (Selected() is { } l && ForgeAccounts.SetActive(l)) { Context.Notify(Loc.T("forge.switched", l), "good"); Context.Rebuild?.Invoke(); } else Say(Loc.T("forge.actionFailed"), "Bad"); }, "Tonal", 0xe877);
        var signOut = Ui.Action(Loc.T("forge.signOut"), () =>
        {
            if (Selected() is not { } l) return;
            var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("forge.signOut")), Ui.Text(Loc.T("forge.signOutAsk", l)),
                Ui.Row(Ui.Action(Loc.T("forge.signOut"), () => { Context.HideDialog(); if (ForgeAccounts.SignOut(l)) { Context.Notify(Loc.T("forge.signedOut", l), "info"); Context.Rebuild?.Invoke(); } else Say(Loc.T("forge.actionFailed"), "Bad"); }, "Filled"), new Border { Width = 8 }, Ui.Action(Loc.T("forge.cancel"), Context.HideDialog, "Quiet"))), "S2", 20);
            card.Width = 440; Context.ShowDialog(card);
        }, "Quiet", 0xe092);
        var refresh = Ui.Action(Loc.T("forge.refresh"), () => Context.Rebuild?.Invoke(), "Quiet", 0xf053);
        var signIn = Ui.Action(Loc.T("forge.signIn"), () => SignInDialog(), "Filled", 0xe899);

        void SignInDialog()
        {
            var code = Ui.Text(Loc.T("forge.login.wait"), Tokens.Type.Title, "Tx", FontWeights.SemiBold); code.Tag = "literal";
            Process? proc = null;
            var link = Ui.Link(Loc.T("forge.login.link"), () => Process.Start(new ProcessStartInfo("https://github.com/login/device") { UseShellExecute = true }));
            var cancel = Ui.Action(Loc.T("forge.login.cancel"), () => { try { if (proc is { HasExited: false }) proc.Kill(true); } catch (InvalidOperationException) { } Context.HideDialog(); }, "Quiet");
            var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("forge.signIn")), code, link, cancel), "S2", 20); card.Width = 480;
            Context.ShowDialog(card);
            proc = ForgeAccounts.StartDeviceLogin(c => Application.Current.Dispatcher.BeginInvoke(() => code.Text = Loc.T("forge.login.code", c)), ok => Application.Current.Dispatcher.BeginInvoke(() => { Context.HideDialog(); Context.Notify(ok ? Loc.T("forge.login.done") : Loc.T("forge.login.failed"), ok ? "good" : "warn"); Context.Rebuild?.Invoke(); }));
        }

        // Publish form.
        var folderText = Ui.Text(_folder.Length == 0 ? "…" : _folder, Tokens.Type.Label, "Dim"); folderText.Tag = "literal";
        var browse = Ui.Action(Loc.T("forge.browse"), () => { var d = new OpenFolderDialog { Title = Loc.T("forge.folder") }; if (d.ShowDialog() == true) { _folder = d.FolderName; folderText.Text = _folder; if (_name.Length == 0) _name = new DirectoryInfo(_folder).Name; Context.Rebuild?.Invoke(); } }, "Tonal", 0xe2c8);
        var accountBox = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left }; AutomationProperties.SetName(accountBox, Loc.T("forge.account"));
        foreach (var a in _accounts) accountBox.Items.Add(a.Login); accountBox.SelectedItem = _account;
        var ownerBox = new ComboBox { MinWidth = 220, HorizontalAlignment = HorizontalAlignment.Left }; AutomationProperties.SetName(ownerBox, Loc.T("forge.owner"));
        void FillOwners() { ownerBox.Items.Clear(); ownerBox.Items.Add(_account); foreach (var o in ForgeAccounts.Orgs(_account)) ownerBox.Items.Add(o); ownerBox.SelectedItem = ownerBox.Items.Contains(_owner) ? _owner : _account; }
        accountBox.SelectionChanged += (_, _) => { if (accountBox.SelectedItem is string a) { _account = a; _owner = a; } };
        ownerBox.SelectionChanged += (_, _) => { if (ownerBox.SelectedItem is string o) _owner = o; };
        if (_account.Length > 0) FillOwners();
        var nameBox = Ui.Input(_name, Loc.T("forge.name")); nameBox.Tag = "literal"; nameBox.TextChanged += (_, _) => _name = nameBox.Text.Trim();
        var upstream = Ui.Input(_upstream, Loc.T("forge.upstream")); upstream.Tag = "literal"; upstream.TextChanged += (_, _) => _upstream = upstream.Text.Trim();
        var route = Ui.Segments([("create", Loc.T("forge.route.create")), ("link", Loc.T("forge.route.link")), ("fork", Loc.T("forge.route.fork")), ("copy", Loc.T("forge.route.copy"))], ForgePlan.RouteName(_route), v => _route = v switch { "link" => PublishRoute.LinkExisting, "fork" => PublishRoute.Fork, "copy" => PublishRoute.CopyAndPush, _ => PublishRoute.CreateNew }, Loc.T("forge.route"));
        var review = Ui.Action(Loc.T("forge.review"), Review, "Filled", 0xe2c3);

        void Review()
        {
            var req = new PublishRequest(_folder, _account, _owner, _name, _public, _route, _route == PublishRoute.Fork ? _upstream : null);
            if (ForgePlan.Problem(req, _accounts) is { } problem) { Say(Loc.T(problem), "Bad"); return; }
            var steps = ForgePlan.Steps(req, Directory.Exists(Path.Combine(_folder, ".git")));
            var secrets = ForgePlan.SecretFiles(_folder);
            var ackSecrets = new CheckBox { Content = Loc.T("forge.secrets.ack") }; var ackPublic = new CheckBox { Content = Loc.T("forge.publicAck") };
            var typed = Ui.Input("", Loc.T("forge.type")); typed.Tag = "literal";
            var go = Ui.Action(Loc.T("forge.go"), () => { }, "Filled", 0xe877);
            void Gate() => go.IsEnabled = ForgePlan.Confirmed(req, typed.Text, ackPublic.IsChecked == true, secrets, ackSecrets.IsChecked == true);
            typed.TextChanged += (_, _) => Gate(); ackSecrets.Click += (_, _) => Gate(); ackPublic.Click += (_, _) => Gate(); Gate();
            var commands = Ui.Text(string.Join("\n", steps.Select(ForgePlan.Describe)), Tokens.Type.Caption, "Tx", mono: true); commands.Tag = "literal";
            var rows = new List<UIElement> { Ui.Heading(Loc.T("forge.reviewTitle")), Ui.Muted(Loc.T("forge.route.report", Loc.T("forge.route." + ForgePlan.RouteName(_route).Replace("copy-and-push", "copy")))), Ui.Muted(Loc.T("forge.commands")), commands };
            if (secrets.Count > 0) { var sf = Ui.Text(string.Join("\n", secrets), Tokens.Type.Caption, "Warn", mono: true); sf.Tag = "literal"; rows.Add(Ui.Text(Loc.T("forge.secrets"), Tokens.Type.Body, "Warn", FontWeights.Medium)); rows.Add(sf); rows.Add(ackSecrets); }
            if (_public) rows.Add(ackPublic);
            rows.Add(typed); rows.Add(Ui.Row(go, new Border { Width = 8 }, Ui.Action(Loc.T("forge.cancel"), Context.HideDialog, "Quiet")));
            var card = Ui.Card(Ui.Scroll(Ui.Column(10, [.. rows])), "S2", 20); card.Width = 640; card.MaxHeight = 640;
            go.Click += async (_, _) =>
            {
                Context.HideDialog();
                if (req.Public && !await SuperConfirmation.ShowAsync(Context, new SuperRequest(Loc.T("forge.superTitle", req.Owner + "/" + req.Name), Loc.T("forge.superWarn"), [(Loc.T("forge.owner"), req.Owner), (Loc.T("forge.name"), req.Name)], () => Task.CompletedTask))) return;
                var op = OperationTracker.Begin("forge-publish", Loc.T("forge.publish") + ": " + req.Owner + "/" + req.Name);
                if (op is null) return;
                ForgePublisher.Outcome? outcome = null;
                await OperationTracker.RunAsync(op, async (o, ct) =>
                {
                    outcome = await Task.Run(() => ForgePublisher.Publish(ForgeAccounts.Runner, req, _accounts), ct);
                    foreach (var l in outcome.Log) o.Log(l);
                    if (!outcome.Ok) throw new IOException(outcome.FailedStep ?? "");
                });
                if (outcome is { Ok: true } oc) Say(Loc.T("forge.done", req.Owner + "/" + req.Name) + " " + Loc.T("forge.route.report", oc.Route), "Good");
                else Say(Loc.T("forge.failed", outcome?.FailedStep ?? op.Error ?? ""), "Bad");
            };
            Context.ShowDialog(card);
        }

        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("forge.accounts"), Ui.Muted(Loc.T("forge.accounts.help")), search, list, Ui.Row(setActive, new Border { Width = 8 }, signOut, new Border { Width = 8 }, refresh), signIn),
            SettingKit.Section(Loc.T("forge.publish"), Ui.Row(browse), folderText,
                SettingKit.Setting("forge.account", "forge.accounts.help", accountBox), SettingKit.Setting("forge.owner", "forge.accounts.help", ownerBox), SettingKit.Setting("forge.name", "forge.accounts.help", nameBox),
                SettingKit.SwitchSetting("forge.public", "forge.public.help", _public, v => _public = v), Ui.Muted(Loc.T("forge.route")), route, upstream, Ui.Row(review), message));
        return Ui.PageFrame(Loc.T("forge.page"), Loc.T("forge.help"), body);
    }
}
