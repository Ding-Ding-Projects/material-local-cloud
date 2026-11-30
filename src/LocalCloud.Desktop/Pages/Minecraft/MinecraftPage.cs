using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using LocalCloud.Desktop.Theme.Controls;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Pages.Minecraft;

[Page("minecraft", 450, "mc.page", Icon = 0xe1db, Group = "system")]
public sealed class MinecraftPage : PageBase
{
    private string? _selected;
    private IReadOnlyList<GameVersion> _versions = [];
    private bool _releasesOnly = true;
    private Action? _handler;
    private TextBox? _console;
    public override IReadOnlyDictionary<string, Str> Strings => MinecraftStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var message = Ui.Text("", Tokens.Type.Body, "Tx"); AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        void Say(string t, string brush = "Tx") { message.Text = t; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }
        var javaPath = s.GetString("mc.java", "java");
        var javaState = Ui.Muted("");
        void CheckJava() { var v = JavaProbe.Version(javaPath); javaState.Text = v is null ? Loc.T("mc.java.missing") : Loc.T("mc.java.found", v); }
        CheckJava();
        var javaBox = Ui.Input(javaPath, Loc.T("mc.java.path")); javaBox.Tag = "literal"; javaBox.FontFamily = Tokens.Mono;
        javaBox.LostFocus += (_, _) => { s.Set("mc.java", javaBox.Text.Trim().Length == 0 ? "java" : javaBox.Text.Trim()); javaPath = s.GetString("mc.java", "java"); CheckJava(); };

        var list = new StackPanel();
        var detail = new StackPanel();
        var newName = Ui.Input("", Loc.T("mc.new")); newName.Tag = "literal";

        void RenderList()
        {
            list.Children.Clear();
            var servers = MinecraftFeature.Servers();
            if (servers.Count == 0) list.Children.Add(Ui.Muted(Loc.T("mc.none")));
            foreach (var n in servers)
            {
                var name = n; var p = MinecraftFeature.Process(name);
                var open = Ui.Action(Loc.T("mc.select") + ": " + name, () => { _selected = name; RenderDetail(); }, name == _selected ? "Filled" : "Tonal", 0xe1db);
                list.Children.Add(Ui.Row(open, new Border { Width = 8 }, Ui.Pill(Loc.T("mc.state." + p.State), p.State == GameServerState.Running ? "GoodC" : p.State == GameServerState.Crashed ? "BadC" : "S3", p.State == GameServerState.Running ? "Good" : p.State == GameServerState.Crashed ? "Bad" : "Mut")));
            }
        }

        void RenderDetail()
        {
            detail.Children.Clear();
            if (_selected is null) return;
            var name = _selected; var folder = MinecraftFeature.Folder(name); var proc = MinecraftFeature.Process(name);
            var jar = Path.Combine(folder, "server.jar");
            // ---- jar
            var jarCard = new List<UIElement> { Ui.Heading(Loc.T("mc.jar") + " · " + name) };
            var hash = MinecraftFeature.JarHash(name);
            jarCard.Add(Ui.Muted(File.Exists(jar) ? Loc.T("mc.jar.hash", hash ?? FileHash.Sha1(jar)) : Loc.T("mc.jar.none")));
            jarCard.Add(Ui.Row(Ui.Action(Loc.T("mc.jar.file"), () =>
            {
                var d = new OpenFileDialog { Filter = "Java archive|*.jar", CheckFileExists = true }; if (d.ShowDialog() != true) return;
                var (err, sha) = MinecraftFeature.AddJar(name, d.FileName); if (err is not null) Say(Loc.T("mc.err." + err), "Bad"); else { Say(Loc.T("mc.jar.added"), "Good"); RenderDetail(); }
            }, "Tonal", 0xe2c8), new Border { Width = 8 }, Ui.Action(Loc.T("mc.folder"), () => SupportDeskFeature.OpenFolder(folder), "Quiet", 0xe2c8)));
            jarCard.Add(SettingKit.SwitchSetting("mc.allow", "mc.allow.help", s.GetBool("mc.allowDownload", false), v => { s.Set("mc.allowDownload", v); RenderDetail(); }));
            if (s.GetBool("mc.allowDownload", false)) jarCard.Add(VersionPicker(name));
            detail.Children.Add(SettingKit.Section(Loc.T("mc.jar"), [.. jarCard.Skip(1)]));
            // ---- run
            var eula = new CheckBox { Content = Loc.T("mc.eula"), IsChecked = MinecraftFeature.EulaAccepted(name) }; AutomationProperties.SetName(eula, Loc.T("mc.eula"));
            eula.Click += (_, _) => MinecraftFeature.AcceptEula(name, eula.IsChecked == true);
            var memory = Ui.Input(s.GetInt("mc.memory." + name, 2048).ToString(), Loc.T("mc.memory")); memory.Width = 100; memory.HorizontalAlignment = HorizontalAlignment.Left; memory.Tag = "literal";
            var memError = Ui.Text("", Tokens.Type.Caption, "Bad");
            memory.TextChanged += (_, _) => { var ok = int.TryParse(memory.Text, out var mb) && LaunchRules.MemoryProblem(mb) is null; memError.Text = ok ? "" : Loc.T("mc.err.memory"); if (ok) s.Set("mc.memory." + name, mb); };
            var state = Ui.Pill(Loc.T("mc.state." + proc.State), "S3", "Tx"); var uptime = Ui.Muted(proc.Uptime > TimeSpan.Zero ? Loc.T("mc.uptime", proc.Uptime.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)) : "");
            var start = Ui.Action(Loc.T("mc.start"), () =>
            {
                if (JavaProbe.Version(javaPath) is null) { Say(Loc.T("mc.needJava"), "Bad"); return; }
                if (!File.Exists(jar)) { Say(Loc.T("mc.needJar"), "Bad"); return; }
                if (!MinecraftFeature.EulaAccepted(name)) { Say(Loc.T("mc.needEula"), "Warn"); return; }
                var (prog, args) = LaunchRules.Command(javaPath, s.GetInt("mc.memory." + name, 2048), "server.jar");
                proc.Start(prog, args, folder);
            }, "Filled", 0xe037);
            var stop = Ui.Action(Loc.T("mc.stop"), () => _ = proc.StopAsync(), "Tonal", 0xe047);
            var console = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Tokens.Mono, FontSize = 12, Tag = "literal", Text = string.Join(Environment.NewLine, proc.Console.TakeLast(300)) };
            AutomationProperties.SetName(console, Loc.T("mc.console")); console.ScrollToEnd(); _console = console;
            var input = Ui.Input("", Loc.T("mc.console.input")); input.Tag = "literal"; input.FontFamily = Tokens.Mono;
            void Send() { if (proc.Send(input.Text)) input.Clear(); }
            input.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Send(); };
            detail.Children.Add(SettingKit.Section(Loc.T("mc.run"), eula, Ui.Muted(Loc.T("mc.eula.help")), Ui.Link(Loc.T("mc.eula.open"), () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://aka.ms/MinecraftEULA") { UseShellExecute = true })),
                SettingKit.Setting("mc.memory", "mc.memory.help", memory), memError, Ui.Row(start, new Border { Width = 8 }, stop, new Border { Width = 12 }, state, new Border { Width = 8 }, uptime), console, Ui.Row(input, new Border { Width = 8 }, Ui.Action(Loc.T("mc.console.send"), Send, "Tonal", 0xe163))));
            // ---- properties
            detail.Children.Add(SettingKit.Section(Loc.T("mc.properties"), PropertiesEditor(name, folder, Say)));
            // ---- backups
            detail.Children.Add(SettingKit.Section(Loc.T("mc.backups"), BackupsPanel(name, folder, proc, Say)));
            detail.Children.Add(Ui.Action(Loc.T("mc.delete"), async () =>
            {
                var size = FolderRules.SizeOf(folder);
                await SuperConfirmation.ShowAsync(Context, new SuperRequest(Loc.T("mc.deleteTitle", name), Loc.T("mc.deleteWarn"), [(Loc.T("mc.servers"), name), ("Folder", folder), ("Bytes", size.ToString("N0", CultureInfo.InvariantCulture))], () => { MinecraftFeature.Remove(name); _selected = null; Application.Current.Dispatcher.BeginInvoke(() => { RenderList(); RenderDetail(); }); return Task.CompletedTask; }));
            }, "Quiet", 0xe92e));
        }

        FrameworkElement VersionPicker(string name)
        {
            var host = new StackPanel(); var search = new SearchBox(Loc.T("mc.versions.search"), Loc.T("mc.versions.search")); var vlist = new StackPanel(); var count = Ui.Muted("");
            void RenderVersions()
            {
                vlist.Children.Clear();
                var shown = _versions.Where(v => (!_releasesOnly || v.Type == "release") && search.Matches(v.Id)).Take(40).ToList();
                count.Text = Loc.T("mc.versions.count", _versions.Count(v => !_releasesOnly || v.Type == "release"));
                foreach (var v in shown) { var ver = v; vlist.Children.Add(Ui.Action(v.Id + " · " + v.Type, () => _ = Pick(name, ver), "Tonal", 0xe2c4)); }
            }
            search.Changed += RenderVersions;
            var releases = Ui.Switch(Loc.T("mc.versions.releases"), _releasesOnly, v => { _releasesOnly = v; RenderVersions(); });
            var load = Ui.Action(Loc.T("mc.versions.load"), async () =>
            {
                try { _versions = VersionManifest.ParseList(await MinecraftFeature.FetchAsync(VersionManifest.ManifestUrl, CancellationToken.None)); if (_versions.Count == 0) Say(Loc.T("mc.versions.fail"), "Bad"); RenderVersions(); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Say(Loc.T("mc.versions.fail"), "Bad"); }
            }, "Tonal", 0xf053);
            host.Children.Add(Ui.Row(load, new Border { Width = 8 }, releases)); host.Children.Add(search); host.Children.Add(count); host.Children.Add(Ui.Scroll(vlist)); ((ScrollViewer)host.Children[^1]).MaxHeight = 220;
            RenderVersions();
            return host;
        }

        async Task Pick(string name, GameVersion v)
        {
            try
            {
                var dl = VersionManifest.ParseServer(await MinecraftFeature.FetchAsync(v.Url, CancellationToken.None));
                if (dl is null) { Say(Loc.T("mc.versions.noserver"), "Warn"); return; }
                var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("mc.download.title", v.Id)), Ui.Text(Loc.T("mc.download.facts", new Uri(dl.Url).Host, dl.Size.ToString("N0", CultureInfo.InvariantCulture), dl.Sha1)),
                    Ui.Row(Ui.Action(Loc.T("mc.download.go"), async () =>
                    {
                        Context.HideDialog();
                        var op = OperationTracker.Begin("mc-download", Loc.T("mc.download.title", v.Id)); if (op is null) return;
                        string? result = null;
                        await OperationTracker.RunAsync(op, async (o, ct) => { result = await MinecraftFeature.DownloadAsync(name, dl, new Progress<double>(p => o.Progress = p), ct); if (result is not null) throw new IOException(result); });
                        Say(result is null ? Loc.T("mc.download.done", v.Id) : Loc.T(result == "hash" ? "mc.download.hash" : "mc.download.network"), result is null ? "Good" : "Bad"); RenderDetail();
                    }, "Filled", 0xe2c4), new Border { Width = 8 }, Ui.Action(Loc.T("mc.cancel"), Context.HideDialog, "Quiet"))), "S2", 20);
                card.Width = 560; Context.ShowDialog(card);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Say(Loc.T("mc.versions.fail"), "Bad"); }
        }

        FrameworkElement PropertiesEditor(string name, string folder, Action<string, string> say)
        {
            var file = Path.Combine(folder, "server.properties");
            var host = new StackPanel { Children = { Ui.Muted(Loc.T("mc.properties.help")) } };
            if (!File.Exists(file))
            {
                host.Children.Add(Ui.Action(Loc.T("mc.properties.defaults"), () => { File.WriteAllText(file, string.Join("\n", PropertyRules.Common.Select(r => r.Key + "=" + r.Default)) + "\n"); RenderDetail(); }, "Tonal", 0xe145));
                return host;
            }
            var props = new PropertiesFile(File.ReadAllText(file));
            var editors = new List<(PropertyRule Rule, Func<string> Get, TextBlock Err)>();
            foreach (var r in PropertyRules.Common)
            {
                var rule = r; var current = props.Get(rule.Key) ?? rule.Default;
                var err = Ui.Text("", Tokens.Type.Caption, "Bad"); FrameworkElement ctl; Func<string> get;
                if (rule.Kind == "bool") { var sw = new CheckBox { Content = rule.Key, IsChecked = current == "true" }; AutomationProperties.SetName(sw, rule.Key); ctl = sw; get = () => sw.IsChecked == true ? "true" : "false"; }
                else if (rule.Kind == "choice") { var cb = new ComboBox { MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Left }; AutomationProperties.SetName(cb, rule.Key); foreach (var c in rule.Choices!) cb.Items.Add(c); cb.SelectedItem = current; ctl = Ui.Column(2, Ui.Muted(rule.Key), cb); get = () => cb.SelectedItem as string ?? rule.Default; }
                else { var tb = Ui.Input(current, rule.Key); tb.Tag = "literal"; ctl = Ui.Column(2, Ui.Muted(rule.Key), tb); get = () => tb.Text; tb.TextChanged += (_, _) => err.Text = PropertyRules.Check(rule, tb.Text) is { } e ? Loc.T("mc.err." + e) : ""; }
                host.Children.Add(ctl); host.Children.Add(err); editors.Add((rule, get, err));
            }
            host.Children.Add(Ui.Action(Loc.T("mc.properties.save"), () =>
            {
                foreach (var (rule, get, err) in editors) if (PropertyRules.Check(rule, get()) is { } e) { err.Text = Loc.T("mc.err." + e); say(Loc.T("mc.err." + e), "Bad"); return; }
                File.Copy(file, file + ".bak", true);
                foreach (var (rule, get, _) in editors) props.Set(rule.Key, get());
                File.WriteAllText(file, props.ToString()); say(Loc.T("mc.properties.saved"), "Good");
            }, "Filled", 0xe161));
            var search = new SearchBox(Loc.T("mc.advanced.search"), Loc.T("mc.advanced.search")); var all = new StackPanel();
            void Render() { all.Children.Clear(); foreach (var (k, v) in props.Entries.Where(e => search.Matches(e.Key + "=" + e.Value))) { var t = Ui.Text(k + "=" + v, Tokens.Type.Caption, "Dim", mono: true); t.Tag = "literal"; all.Children.Add(t); } }
            search.Changed += Render; Render();
            host.Children.Add(new Expander { Header = Loc.T("mc.advanced"), Content = Ui.Column(6, search, all), Margin = new Thickness(0, 8, 0, 0) });
            return host;
        }

        FrameworkElement BackupsPanel(string name, string folder, GameServerProcess proc, Action<string, string> say)
        {
            var host = new StackPanel();
            host.Children.Add(Ui.Action(Loc.T("mc.backups.make"), async () =>
            {
                try
                {
                    var running = proc.State == GameServerState.Running;
                    if (running) { proc.Send("save-off"); proc.Send("save-all flush"); await Task.Delay(3000); }
                    var file = await Task.Run(() => WorldBackups.Make(folder));
                    if (running) proc.Send("save-on");
                    say(Loc.T("mc.backups.made", Path.GetFileName(file)), "Good"); RenderDetail();
                }
                catch (DirectoryNotFoundException) { say(Loc.T("mc.backups.noworld"), "Warn"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { say(e.Message, "Bad"); }
            }, "Filled", 0xe161));
            var backups = WorldBackups.List(folder);
            if (backups.Count == 0) host.Children.Add(Ui.Muted(Loc.T("mc.backups.none")));
            foreach (var b in backups)
            {
                var bk = b; var ok = WorldBackups.Verify(bk);
                var row = Ui.Column(4, Ui.Text(Path.GetFileName(bk.File) + " · " + bk.Bytes.ToString("N0", CultureInfo.InvariantCulture) + " B", Tokens.Type.Body, "Tx"), Ui.Muted(ok ? Loc.T("mc.backups.verify") : Loc.T("mc.backups.bad")),
                    Ui.Row(Ui.Action(Loc.T("mc.backups.restore"), () =>
                    {
                        if (proc.State is not (GameServerState.Stopped or GameServerState.Crashed)) { say(Loc.T("mc.backups.stopFirst"), "Warn"); return; }
                        var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("mc.backups.restore")), Ui.Text(Loc.T("mc.backups.restoreAsk", Path.GetFileName(bk.File))),
                            Ui.Row(Ui.Action(Loc.T("mc.backups.restore"), () => { Context.HideDialog(); try { var moved = WorldBackups.Restore(folder, bk); say(Loc.T("mc.backups.restored", moved is null ? "-" : Path.GetFileName(moved)), "Good"); } catch (Exception e) when (e is InvalidDataException or IOException) { say(e.Message, "Bad"); } RenderDetail(); }, "Filled"), new Border { Width = 8 }, Ui.Action(Loc.T("mc.cancel"), Context.HideDialog, "Quiet"))), "S2", 20);
                        card.Width = 480; Context.ShowDialog(card);
                    }, "Tonal", 0xe8b3), new Border { Width = 8 }, Ui.Action(Loc.T("mc.backups.delete"), () => { WorldBackups.Delete(bk); RenderDetail(); }, "Quiet", 0xe92e)));
                var card2 = Ui.Card(row, "S2", 10); card2.Margin = new Thickness(0, 6, 0, 0); host.Children.Add(card2);
            }
            return host;
        }

        var create = Ui.Action(Loc.T("mc.create"), () =>
        {
            var err = MinecraftFeature.Create(newName.Text.Trim());
            if (err is not null) { Say(Loc.T("mc.err." + err), "Bad"); return; }
            _selected = newName.Text.Trim(); Say(Loc.T("mc.created", _selected), "Good"); newName.Clear(); RenderList(); RenderDetail();
        }, "Filled", 0xe145);
        if (_handler is not null) MinecraftFeature.Changed -= _handler;
        _handler = () => Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            RenderList();
            // Only the console text moves while the server runs, so a half-typed command or setting is never thrown away.
            if (_console is not null && _selected is not null) { _console.Text = string.Join(Environment.NewLine, MinecraftFeature.Process(_selected).Console.TakeLast(300)); _console.ScrollToEnd(); }
        });
        MinecraftFeature.Changed += _handler;
        RenderList(); RenderDetail();
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("mc.java"), javaState, SettingKit.Setting("mc.java.path", "mc.java.path.help", javaBox), Ui.Action(Loc.T("mc.java.check"), CheckJava, "Tonal", 0xf053)),
            SettingKit.Section(Loc.T("mc.servers"), list, newName, Ui.Row(create), message), detail);
        return Ui.PageFrame(Loc.T("mc.page"), Loc.T("mc.help"), body);
    }

}
