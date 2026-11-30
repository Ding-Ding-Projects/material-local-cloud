using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Ollama;

[Page("ollama", 80, "ol.title", Icon = 0xe14d, Group = "tools")]
public sealed class OllamaPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => OllamaStrings.All;
    private CancellationTokenSource? _cts;

    public override FrameworkElement Build()
    {
        var address = Ui.Input(Context.Settings.GetString("ollama.address", "127.0.0.1:11434"), Loc.T("ol.address"), Loc.T("ol.addressHint")); address.Tag = "literal"; address.Width = 260; address.HorizontalAlignment = HorizontalAlignment.Left;
        var status = FeatureUi.Status(); var models = new ListBox { MinHeight = 140, MaxHeight = 260 }; var running = FeatureUi.Area(Loc.T("ol.running"), "", 60, true);
        var details = FeatureUi.Area(Loc.T("ol.details"), "", 120, true); var pullName = Ui.Input("", Loc.T("ol.pullName")); pullName.Tag = "literal"; pullName.Width = 260;
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1 }; System.Windows.Automation.AutomationProperties.SetName(bar, Loc.T("ol.progress"));
        var prompt = FeatureUi.Area(Loc.T("ol.prompt"), "", 60); var reply = FeatureUi.Area(Loc.T("ol.reply"), "", 120, true);
        System.Windows.Automation.AutomationProperties.SetName(models, Loc.T("ol.models"));
        var items = new List<OllamaModel>();
        OllamaClient Client() { var c = OllamaClient.FromAddress(address.Text); Context.Settings.Set("ollama.address", address.Text); return c; }
        OllamaModel? Selected() => models.SelectedIndex >= 0 && models.SelectedIndex < items.Count ? items[models.SelectedIndex] : null;
        async Task Guard(Func<OllamaClient, Task> work)
        {
            try { using var c = Client(); await work(c); }
            catch (ArgumentException e) { status.Text = e.Message; }
            catch (HttpRequestException e) { status.Text = Loc.T("ol.cannot", e.Message); }
            catch (OperationCanceledException) { status.Text = Loc.T("ol.cancelled"); }
            catch (InvalidDataException e) { status.Text = e.Message; }
        }
        async Task Refresh() => await Guard(async c =>
        {
            var v = await c.VersionAsync(); items = (await c.ModelsAsync()).ToList(); models.Items.Clear();
            foreach (var m in items) models.Items.Add(m.Name + "  " + OllamaClient.FormatSize(m.Size) + "  " + m.Parameters + " " + m.Quantization);
            running.Text = string.Join("\n", (await c.RunningAsync()).Select(r => r.Name + "  " + OllamaClient.FormatSize(r.Size) + " (GPU " + OllamaClient.FormatSize(r.SizeVram) + ")"));
            status.Text = Loc.T("ol.connected", v, items.Count);
        });
        var refresh = Ui.Action(Loc.T("ol.refresh"), async () => await Refresh(), "Tonal");
        var show = Ui.Action(Loc.T("ol.show"), async () => { if (Selected() is { } m) await Guard(async c => details.Text = await c.ShowAsync(m.Name)); }, "Outlined");
        var unload = Ui.Action(Loc.T("ol.unload"), async () => { if (Selected() is { } m) await Guard(async c => { await c.UnloadAsync(m.Name); status.Text = Loc.T("ol.unloaded", m.Name); }); }, "Outlined");
        var delete = Ui.Action(Loc.T("ol.delete"), () =>
        {
            if (Selected() is not { } m) return;
            var yes = Ui.Action(Loc.T("ol.deleteYes", m.Name), async () => { Context.HideDialog(); await Guard(async c => { await c.DeleteAsync(m.Name); status.Text = Loc.T("ol.deleted", m.Name); }); await Refresh(); }, "Filled");
            var no = Ui.Action(Loc.T("ol.keep"), Context.HideDialog, "Outlined");
            Context.ShowDialog(Ui.Card(Ui.Column(12, Ui.Heading(Loc.T("ol.deleteTitle", m.Name)), Ui.Text(Loc.T("ol.deleteBody", OllamaClient.FormatSize(m.Size))), FeatureUi.Buttons(no, yes)), "S1", 20));
        }, "Quiet");
        var pull = Ui.Action(Loc.T("ol.pull"), async () =>
        {
            _cts = new CancellationTokenSource(); bar.Value = 0;
            await Guard(async c =>
            {
                await foreach (var p in c.PullAsync(pullName.Text.Trim(), _cts.Token)) { bar.Value = p.Fraction; status.Text = p.Status + (p.Total > 0 ? " " + OllamaClient.FormatSize(p.Completed) + " / " + OllamaClient.FormatSize(p.Total) : ""); }
                status.Text = Loc.T("ol.pulled", pullName.Text.Trim());
            });
            await Refresh();
        }, "Filled");
        var cancel = Ui.Action(Loc.T("ol.cancel"), () => _cts?.Cancel(), "Quiet");
        var chat = Ui.Action(Loc.T("ol.send"), async () =>
        {
            if (Selected() is not { } m) { status.Text = Loc.T("ol.pick"); return; }
            _cts = new CancellationTokenSource(); reply.Text = "";
            await Guard(async c => { await foreach (var piece in c.ChatAsync(m.Name, prompt.Text, _cts.Token)) reply.Text += piece; });
        }, "Filled");
        var body = new StackPanel
        {
            Children =
            {
                Ui.Muted(Loc.T("ol.local")), FeatureUi.Buttons(address, refresh), status,
                Ui.Heading(Loc.T("ol.models")), models, FeatureUi.Buttons(show, unload, delete), FeatureUi.Field(Loc.T("ol.details"), details), FeatureUi.Field(Loc.T("ol.running"), running),
                Ui.Heading(Loc.T("ol.pullTitle")), FeatureUi.Buttons(pullName, pull, cancel), bar,
                Ui.Heading(Loc.T("ol.chat")), prompt, FeatureUi.Buttons(chat, Ui.Action(Loc.T("ol.cancel"), () => _cts?.Cancel(), "Quiet")), reply,
            },
        };
        return Ui.PageFrame(Loc.T("ol.title"), Loc.T("ol.help"), body);
    }
}
