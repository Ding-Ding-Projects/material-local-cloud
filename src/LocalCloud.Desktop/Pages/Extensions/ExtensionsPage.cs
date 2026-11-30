using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Pages.Extensions;

[Page("extensions", 430, "ext.page", Icon = 0xe87b, Group = "system")]
public sealed class ExtensionsPage : PageBase
{
    private Action? _handler;
    public override IReadOnlyDictionary<string, Str> Strings => ExtensionsStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var list = new StackPanel(); var count = Ui.Muted(""); var message = Ui.Text("", Tokens.Type.Body, "Tx");
        void Say(string t, string brush = "Tx") { message.Text = t; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }

        void Review(ExtensionManifest m, string folder)
        {
            var boxes = new List<(string Perm, CheckBox Box)>();
            var rows = new List<UIElement> { Ui.Heading(Loc.T("ext.review", m.Name)), Ui.Text(Loc.T("ext.review.help")) };
            if (m.Permissions.Count == 0) rows.Add(Ui.Muted(Loc.T("ext.review.none")));
            foreach (var p in m.Permissions)
            {
                var cb = new CheckBox { Content = Loc.T("ext.perm." + p), IsChecked = true, Margin = new Thickness(0, 4, 0, 4) }; AutomationProperties.SetName(cb, Loc.T("ext.perm." + p));
                boxes.Add((p, cb)); rows.Add(cb);
            }
            rows.Add(Ui.Row(Ui.Action(Loc.T("ext.review.go"), () => { ExtensionsFeature.Enable(s, m, folder, boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Perm)); Context.HideDialog(); Render(); }, "Filled", 0xe877), new Border { Width = 8 }, Ui.Action(Loc.T("ext.cancel"), Context.HideDialog, "Quiet")));
            var card = Ui.Card(Ui.Column(10, [.. rows]), "S2", 20); card.Width = 520; Context.ShowDialog(card);
        }

        void RemoveAsk(ExtensionManifest m)
        {
            var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("ext.remove") + ": " + m.Name), Ui.Text(Loc.T("ext.removeAsk", m.Name)),
                Ui.Row(Ui.Action(Loc.T("ext.remove"), () => { ExtensionsFeature.Remove(s, m.Id); Context.HideDialog(); Context.Notify(Loc.T("ext.removed"), "info"); Render(); }, "Filled", 0xe92e), new Border { Width = 8 }, Ui.Action(Loc.T("ext.cancel"), Context.HideDialog, "Quiet"))), "S2", 20);
            card.Width = 460; Context.ShowDialog(card);
        }

        void Render()
        {
            list.Children.Clear();
            var items = ExtensionsFeature.Installed();
            count.Text = Loc.T("ext.count", items.Count);
            if (items.Count == 0) list.Children.Add(Ui.Muted(Loc.T("ext.none")));
            foreach (var (m, folder) in items)
            {
                var mm = m; var ff = folder;
                var run = ExtensionsFeature.Get(m.Id);
                var enabled = ExtensionsFeature.IsEnabled(s, m.Id);
                var state = run?.State ?? ExtensionState.Stopped;
                var head = Ui.Row(Ui.Text(m.Name, Tokens.Type.Body, "Tx", FontWeights.SemiBold, wrap: false), new Border { Width = 8 }, Ui.Pill(m.Version, "S3", "Mut"), new Border { Width = 8 }, Ui.Pill(Loc.T("ext.state." + state), state == ExtensionState.Running ? "GoodC" : state is ExtensionState.Failed or ExtensionState.Exited ? "BadC" : "S3", state == ExtensionState.Running ? "Good" : state is ExtensionState.Failed or ExtensionState.Exited ? "Bad" : "Mut"));
                var rows = new List<UIElement> { head };
                if (m.Description.Length > 0) { var d = Ui.Text(m.Description, Tokens.Type.Label, "Dim"); d.Tag = "literal"; rows.Add(d); }
                rows.Add(Ui.Muted(Loc.T("ext.asks", m.Permissions.Count == 0 ? Loc.T("ext.noperm") : string.Join(", ", m.Permissions))));
                if (enabled) rows.Add(Ui.Muted(Loc.T("ext.granted", ExtensionsFeature.Granted(s, m.Id) is { Count: > 0 } g ? string.Join(", ", g) : Loc.T("ext.noperm"))));
                if (run?.LastError is { } err) rows.Add(Ui.Text(Loc.T("ext.error", err), Tokens.Type.Label, "Bad"));
                if (run?.ExitCode is { } code) rows.Add(Ui.Muted(Loc.T("ext.exit", code)));
                var buttons = Ui.Row(
                    enabled ? Ui.Action(Loc.T("ext.disable"), () => { ExtensionsFeature.Disable(s, mm.Id); Render(); }, "Tonal", 0xe047) : Ui.Action(Loc.T("ext.enable"), () => Review(mm, ff), "Filled", 0xe037), new Border { Width = 8 },
                    enabled ? Ui.Action(Loc.T("ext.restart"), () => { ExtensionsFeature.Enable(s, mm, ff, ExtensionsFeature.Granted(s, mm.Id) ?? []); Render(); }, "Quiet", 0xf053) : new Border(), new Border { Width = 8 },
                    Ui.Action(Loc.T("ext.remove"), () => RemoveAsk(mm), "Quiet", 0xe92e));
                rows.Add(buttons);
                if (run is not null && run.Log.Count > 0) { var log = Ui.Text(string.Join("\n", run.Log.TakeLast(6)), Tokens.Type.Caption, "Mut", mono: true); log.Tag = "literal"; rows.Add(Ui.Muted(Loc.T("ext.log"))); rows.Add(log); }
                var card = Ui.Card(Ui.Column(6, [.. rows]), "S2", 12); card.Margin = new Thickness(0, 8, 0, 0);
                list.Children.Add(card);
            }
        }

        var install = Ui.Action(Loc.T("ext.install"), () =>
        {
            var dialog = new OpenFolderDialog { Title = Loc.T("ext.install") };
            if (dialog.ShowDialog() != true) return;
            var err = ExtensionsFeature.Install(dialog.FolderName);
            if (err is null) { var (m, _) = ManifestRules.Parse(File.ReadAllText(Path.Combine(dialog.FolderName, "extension.json")), dialog.FolderName); Say(Loc.T("ext.installed.ok", m?.Name ?? ""), "Good"); Render(); }
            else Say(Loc.Has("ext.err." + err) ? Loc.T("ext.err." + err) : err, "Bad");
        }, "Filled", 0xe2c8);
        var open = Ui.Action(Loc.T("ext.openFolder"), () => SupportDeskFeature.OpenFolder(ExtensionsFeature.Root), "Tonal", 0xe2c8);
        if (_handler is not null) ExtensionsFeature.Changed -= _handler;
        _handler = () => Application.Current?.Dispatcher.BeginInvoke(Render);
        ExtensionsFeature.Changed += _handler;
        Render();
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("ext.installed"), count, Ui.Row(install, new Border { Width = 8 }, open), message, list),
            SettingKit.Section(Loc.T("ext.format"), Ui.Text(Loc.T("ext.format.text"))));
        return Ui.PageFrame(Loc.T("ext.page"), Loc.T("ext.help"), body);
    }
}
