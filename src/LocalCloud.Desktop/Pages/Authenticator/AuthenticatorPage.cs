using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Pages.Authenticator;

[Page("authenticator", 330, "auth.page", Icon = 0xe899, Group = "system")]
public sealed class AuthenticatorPage : PageBase
{
    private sealed record Live(OtpAccount Account, TextBlock Code, TextBlock Next, TextBlock Seconds, ProgressBar Bar);
    private readonly List<Live> _live = [];
    private readonly HashSet<string> _selected = [];
    private DispatcherTimer? _timer;
    public override IReadOnlyDictionary<string, Str> Strings => AuthenticatorStrings.All;

    private void Tick()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var l in _live)
        {
            var r = OtpClock.Read(l.Account, now);
            l.Code.Text = r.Grouped; l.Next.Text = Loc.T("auth.next", r.NextGrouped); l.Seconds.Text = Loc.T("auth.seconds", r.SecondsLeft);
            l.Bar.Maximum = r.Period; l.Bar.Value = r.SecondsLeft;
            Ui.Paint(l.Code, TextBlock.ForegroundProperty, r.Expiring ? "Warn" : "Tx");
        }
    }

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var vault = AuthenticatorFeature.Vault;
        _timer?.Stop(); _live.Clear();
        var search = new SearchBox(Loc.T("auth.search"), Loc.T("auth.search"));
        var list = new StackPanel(); var count = Ui.Muted("");
        var message = Ui.Text("", Tokens.Type.Body, "Tx"); AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        void Say(string text, string brush = "Tx") { message.Text = text; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }
        var clock = AuthenticatorFeature.ClockProblem(DateTimeOffset.UtcNow, AuthenticatorFeature.BuildTime());

        void Render()
        {
            list.Children.Clear(); _live.Clear();
            var items = vault.Accounts.Where(a => search.Matches(a.Label)).ToList();
            count.Text = Loc.T("auth.count", items.Count);
            if (items.Count == 0) list.Children.Add(Ui.Muted(Loc.T("auth.empty")));
            foreach (var group in items.GroupBy(a => a.Issuer.Length == 0 ? "" : a.Issuer))
            {
                if (group.Key.Length > 0) { var g = Ui.Text(group.Key, Tokens.Type.Label, "Mut", FontWeights.Medium); g.Tag = "literal"; g.Margin = new Thickness(0, 10, 0, 2); list.Children.Add(g); }
                foreach (var acc in group)
                {
                    var a = acc;
                    var check = new CheckBox { IsChecked = _selected.Contains(a.Id), Margin = new Thickness(0, 0, 8, 0) }; AutomationProperties.SetName(check, a.Label);
                    check.Click += (_, _) => { if (check.IsChecked == true) _selected.Add(a.Id); else _selected.Remove(a.Id); };
                    var label = Ui.Text(a.Name.Length > 0 ? a.Name : a.Issuer, Tokens.Type.Body, "Tx", FontWeights.Medium); label.Tag = "literal";
                    var code = Ui.Text("", 28, "Tx", FontWeights.SemiBold, mono: true); code.Tag = "literal"; AutomationProperties.SetName(code, Loc.T("auth.code") + " " + a.Label);
                    var next = Ui.Text("", Tokens.Type.Caption, "Mut", mono: true); next.Tag = "literal";
                    var secs = Ui.Muted(""); var bar = new ProgressBar { Height = 4, Margin = new Thickness(0, 4, 0, 0) };
                    AutomationProperties.SetName(secs, Loc.T("auth.seconds", 0));
                    _live.Add(new Live(a, code, next, secs, bar));
                    var rename = Ui.Action(Loc.T("auth.rename"), () => RenameDialog(a), "Quiet", 0xe3c9);
                    var buttons = Ui.Row(
                        Ui.Action(Loc.T("auth.copy"), () => { Ui.CopyToClipboard(OtpClock.Read(a, DateTimeOffset.UtcNow).Code); Say(Loc.T("auth.copied")); }, "Tonal", 0xe14d), new Border { Width = 4 },
                        rename, Ui.IconButton(0xe5d8, Loc.T("auth.up") + ": " + a.Label, () => { vault.Move(a.Id, -1); Render(); }), Ui.IconButton(0xe5db, Loc.T("auth.down") + ": " + a.Label, () => { vault.Move(a.Id, 1); Render(); }),
                        Ui.IconButton(0xe92e, Loc.T("auth.delete") + ": " + a.Label, () => DeleteDialog(a)));
                    var card = Ui.Card(Ui.Column(4, Ui.Row(check, label), code, Ui.Row(secs, new Border { Width = 12 }, next), bar, buttons), "S2", 12); card.Margin = new Thickness(0, 6, 0, 0);
                    list.Children.Add(card);
                }
            }
            Tick();
        }

        void DeleteDialog(OtpAccount a)
        {
            var card = Ui.Card(Ui.Column(12, Ui.Heading(Loc.T("auth.delete") + ": " + a.Label), Ui.Text(Loc.T("auth.deleteAsk", a.Label)),
                Ui.Row(Ui.Action(Loc.T("auth.deleteYes"), () => { vault.Delete(a.Id); _selected.Remove(a.Id); Context.HideDialog(); Context.Notify(Loc.T("auth.deleted"), "info"); Render(); }, "Filled", 0xe92e), new Border { Width = 8 }, Ui.Action(Loc.T("auth.cancel"), Context.HideDialog, "Quiet"))), "S2", 20);
            card.Width = 440; Context.ShowDialog(card);
        }
        void RenameDialog(OtpAccount a)
        {
            var issuer = Ui.Input(a.Issuer, Loc.T("auth.issuer")); var name = Ui.Input(a.Name, Loc.T("auth.name")); issuer.Tag = name.Tag = "literal";
            var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("auth.rename")), issuer, name,
                Ui.Row(Ui.Action(Loc.T("auth.rename"), () => { var e = vault.Rename(a.Id, issuer.Text, name.Text); if (e is null) { Context.HideDialog(); Render(); } }, "Filled"), new Border { Width = 8 }, Ui.Action(Loc.T("auth.cancel"), Context.HideDialog, "Quiet"))), "S2", 20);
            card.Width = 440; Context.ShowDialog(card);
        }
        void Add(OtpAccount? acc, string error)
        {
            if (acc is null) { Say(Loc.T("auth.fail", error), "Bad"); return; }
            if (vault.IsDuplicate(acc)) { Say(Loc.T("auth.dup"), "Warn"); return; }
            var e = vault.Add(acc);
            if (e is not null) { Say(Loc.T("auth.fail", e), "Bad"); return; }
            Say(Loc.T("auth.added", acc.Label), "Good"); Render();
        }

        search.Changed += Render;
        var link = Ui.Input("", Loc.T("auth.add.link")); link.Tag = "literal"; link.FontFamily = Tokens.Mono;
        var addLink = Ui.Action(Loc.T("auth.add.linkBtn"), () => { OtpauthUri.TryParse(link.Text, out var a, out var err); link.Clear(); Add(a, err); }, "Tonal", 0xe145);
        var file = Ui.Action(Loc.T("auth.add.file"), () =>
        {
            var d = new OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff", CheckFileExists = true };
            if (d.ShowDialog() != true) return;
            QrImageImport.TryFromFile(d.FileName, out var a, out var err); Add(a, err);
        }, "Tonal", 0xe3b4);
        var clip = Ui.Action(Loc.T("auth.add.clip"), () => { QrImageImport.TryFromClipboard(out var a, out var err); Add(a, err); }, "Tonal", 0xe14d);
        var camera = Ui.Action(Loc.T("auth.add.camera"), () => CameraDialog(Add), "Tonal", 0xe3b0);
        var issuer = Ui.Input("", Loc.T("auth.issuer")); var acct = Ui.Input("", Loc.T("auth.name")); var secret = Ui.Input("", Loc.T("auth.secret")); issuer.Tag = acct.Tag = secret.Tag = "literal"; secret.FontFamily = Tokens.Mono;
        var algo = "SHA1"; var algoSeg = Ui.Segments(OtpAccountRules.Algorithms.Select(x => (x, x)).ToList(), algo, v => algo = v, Loc.T("auth.algorithm"));
        var digits = Ui.Input("6", Loc.T("auth.digits")); digits.Width = 70; digits.HorizontalAlignment = HorizontalAlignment.Left; var period = Ui.Input("30", Loc.T("auth.period")); period.Width = 70; period.HorizontalAlignment = HorizontalAlignment.Left; digits.Tag = period.Tag = "literal";
        var addManual = Ui.Action(Loc.T("auth.add.manual"), () =>
        {
            if (!int.TryParse(digits.Text, out var dg)) dg = 6; if (!int.TryParse(period.Text, out var pr)) pr = 30;
            OtpAccountRules.TryCreate(issuer.Text, acct.Text, secret.Text, algo, dg, pr, out var a, out var err); if (a is not null) { secret.Clear(); } Add(a, err);
        }, "Filled", 0xe145);

        var pass = new PasswordBox { MinHeight = 36, MaxLength = 256, Width = 300, HorizontalAlignment = HorizontalAlignment.Left }; AutomationProperties.SetName(pass, Loc.T("auth.passphrase"));
        void ExportBackup(IEnumerable<OtpAccount> accounts)
        {
            if (AuthenticatorBackup.PassphraseProblem(pass.Password) is { } p) { Say(p, "Bad"); return; }
            var d = new SaveFileDialog { Filter = "Backup|*.json", FileName = "authenticator-backup.json" }; if (d.ShowDialog() != true) return;
            try { File.WriteAllText(d.FileName, AuthenticatorBackup.Export(accounts, pass.Password)); Say(Loc.T("auth.backup.done", d.FileName), "Good"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message, "Bad"); }
        }
        var export = Ui.Action(Loc.T("auth.backup.export"), () => ExportBackup(vault.Accounts), "Tonal", 0xe161);
        var import = Ui.Action(Loc.T("auth.backup.import"), () =>
        {
            var d = new OpenFileDialog { Filter = "Backup|*.json", CheckFileExists = true }; if (d.ShowDialog() != true) return;
            try { var (added, skipped, err) = vault.AddMany(AuthenticatorBackup.Import(File.ReadAllText(d.FileName), pass.Password)); if (err is not null) Say(err, "Bad"); else { Say(Loc.T("auth.backup.imported", added, skipped), "Good"); Render(); } }
            catch (Exception e) when (e is InvalidDataException or IOException) { Say(e.Message, "Bad"); }
        }, "Tonal", 0xe2c8);
        var plain = Ui.Action(Loc.T("auth.export"), () =>
        {
            var d = new SaveFileDialog { Filter = "JSON|*.json", FileName = "authenticator-list.json" }; if (d.ShowDialog() != true) return;
            try { File.WriteAllText(d.FileName, AuthenticatorFeature.ExportWithoutSecrets(vault.Accounts)); Say(Loc.T("auth.export.done", d.FileName), "Good"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say(e.Message, "Bad"); }
        }, "Quiet", 0xe161);
        var bulk = Ui.Row(Ui.Action(Loc.T("auth.bulkDelete"), () => { foreach (var id in _selected.ToList()) vault.Delete(id); _selected.Clear(); Render(); }, "Quiet", 0xe92e), new Border { Width = 8 }, Ui.Action(Loc.T("auth.bulkBackup"), () => ExportBackup(vault.Accounts.Where(a => _selected.Contains(a.Id)).ToList()), "Tonal", 0xe161));

        Render();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; _timer.Tick += (_, _) => Tick(); _timer.Start();
        var body = Ui.Column(0,
            clock is null ? new Border() : SettingKit.Section(Loc.T("auth.page"), Ui.Text(Loc.T("auth.clock." + clock), Tokens.Type.Body, "Bad", FontWeights.Medium)),
            SettingKit.Section(Loc.T("auth.page"), search, count, message, bulk, list),
            SettingKit.Section(Loc.T("auth.add"), Ui.Muted(Loc.T("auth.add.link")), link, Ui.Row(addLink), new WrapPanel { Children = { file, new Border { Width = 8 }, clip, new Border { Width = 8 }, camera } },
                Ui.Muted(Loc.T("auth.add.manual")), issuer, acct, secret, algoSeg, Ui.Row(digits, new Border { Width = 8 }, period), Ui.Row(addManual)),
            SettingKit.Section(Loc.T("auth.backup"), Ui.Muted(Loc.T("auth.backup.help")), pass, Ui.Row(export, new Border { Width = 8 }, import), Ui.Muted(Loc.T("auth.export.note")), Ui.Row(plain)));
        return Ui.PageFrame(Loc.T("auth.page"), Loc.T("auth.help"), body);
    }

    private void CameraDialog(Action<OtpAccount?, string> add)
    {
        var status = Ui.Text(Loc.T("auth.camera.searching"), Tokens.Type.Body, "Tx"); AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var preview = new Image { MaxHeight = 280, MinHeight = 140, Stretch = System.Windows.Media.Stretch.Uniform }; AutomationProperties.SetName(preview, Loc.T("auth.camera.title"));
        var picker = new ComboBox { MinWidth = 260 }; AutomationProperties.SetName(picker, Loc.T("auth.camera.pick"));
        CameraScan? scan = null; IReadOnlyList<CameraInfo> cams = [];
        scan = new CameraScan((step, bmp) => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (bmp is not null) preview.Source = bmp;
            if (step.Kind == CameraScanKind.Accepted) { Context.HideDialog(); add(step.Account, ""); }
            else if (step.Kind == CameraScanKind.TimedOut) status.Text = Loc.T("auth.camera.fail.Timeout");
            else if (step.Kind is CameraScanKind.Rejected) status.Text = step.Message;
        }));
        async Task Start()
        {
            if (cams.Count == 0) { status.Text = Loc.T("auth.camera.none"); return; }
            var fail = await scan!.StartAsync(cams[Math.Max(0, picker.SelectedIndex)].Id);
            status.Text = fail is { } f ? Loc.T("auth.camera.fail." + f) : Loc.T("auth.camera.searching");
        }
        var start = Ui.Action(Loc.T("auth.camera.start"), () => _ = Start(), "Filled", 0xe3b0);
        _ = CameraScan.ListAsync().ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            cams = t.Result; foreach (var c in cams) picker.Items.Add(c.Name); if (cams.Count > 0) picker.SelectedIndex = 0; else status.Text = Loc.T("auth.camera.none");
        }));
        var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("auth.camera.title")), picker, preview, status, Ui.Row(start, new Border { Width = 8 }, Ui.Action(Loc.T("auth.camera.close"), Context.HideDialog, "Quiet"))), "S2", 20);
        card.Width = 520; Context.ShowDialog(card, () => scan?.Dispose());
    }
}
