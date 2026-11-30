using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Converter;

[Page("converter", 78, "cv.title", Icon = 0xe14d, Group = "tools")]
public sealed class ConverterPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => ConverterStrings.All;
    private CancellationTokenSource? _cts;

    public override FrameworkElement Build()
    {
        var sources = new List<string>();
        var adapter = FeatureUi.Combo(Loc.T("cv.conversion"), ConverterRegistry.Adapters.Select(a => a.From + " -> " + a.To), ConverterRegistry.Adapters[0].From + " -> " + ConverterRegistry.Adapters[0].To);
        adapter.MinWidth = 380;
        var description = Ui.Muted(""); var files = FeatureUi.Area(Loc.T("cv.files"), "", 80, true);
        var enc = FeatureUi.Combo(Loc.T("cv.encoding"), ConverterRegistry.Encodings, "utf-8");
        var quality = new Slider { Minimum = 1, Maximum = 100, Value = 90, Width = 160 }; System.Windows.Automation.AutomationProperties.SetName(quality, Loc.T("cv.quality"));
        var outFolder = Ui.Input(Context.Settings.GetString("converter.out", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Converted")), Loc.T("cv.outFolder")); outFolder.Tag = "literal"; outFolder.Width = 420; outFolder.HorizontalAlignment = HorizontalAlignment.Left;
        var bar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 1 }; System.Windows.Automation.AutomationProperties.SetName(bar, Loc.T("cv.progress"));
        var results = FeatureUi.Area(Loc.T("cv.results"), "", 120, true); var status = FeatureUi.Status();
        ConverterAdapter Current() => ConverterRegistry.Adapters[adapter.SelectedIndex];
        void Describe() { var key = "cv.d." + Current().Id; description.Text = Loc.Has(key) ? Loc.T(key) : Current().Description; }
        adapter.SelectionChanged += (_, _) => Describe(); Describe();
        var add = Ui.Action(Loc.T("cv.add"), () =>
        {
            var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true }; if (d.ShowDialog() != true) return;
            sources.AddRange(d.FileNames.Where(f => !sources.Contains(f))); files.Text = string.Join("\n", sources);
        }, "Outlined");
        var clear = Ui.Action(Loc.T("cv.clear"), () => { sources.Clear(); files.Text = ""; }, "Quiet");
        var cancel = Ui.Action(Loc.T("cv.cancel"), () => _cts?.Cancel(), "Quiet");
        var run = Ui.Action(Loc.T("cv.run"), async () =>
        {
            if (sources.Count == 0) { status.Text = Loc.T("cv.noFiles"); return; }
            Context.Settings.Set("converter.out", outFolder.Text);
            _cts = new CancellationTokenSource(); bar.Value = 0; results.Text = "";
            var options = new ConvertOptions((string)enc.SelectedItem, (int)quality.Value);
            try
            {
                var r = await ConverterRegistry.RunQueueAsync(Current().Id, sources.ToList(), outFolder.Text, options, new Progress<(int Done, int Total)>(p => bar.Value = p.Done / (double)p.Total), _cts.Token);
                results.Text = string.Join("\n", r.Select(x => (x.Result.Ok ? "OK    " : "FAIL  ") + Path.GetFileName(x.Source) + (x.Result.Ok ? " -> " + x.Output : "  " + x.Result.Error)));
                status.Text = Loc.T("cv.done", r.Count(x => x.Result.Ok), r.Count);
            }
            catch (OperationCanceledException) { status.Text = Loc.T("cv.cancelled"); }
        }, "Filled");
        var unavailable = new StackPanel();
        foreach (var u in ConverterRegistry.Unavailable)
        {
            var t = Ui.Text(u.From + " -> " + u.To + ": " + u.Reason, Tokens.Type.Label, "Mut"); t.Tag = "literal"; t.Margin = new Thickness(0, 0, 0, 2); unavailable.Children.Add(t);
        }
        var body = new StackPanel
        {
            Children =
            {
                FeatureUi.Field(Loc.T("cv.conversion"), adapter), description, FeatureUi.Buttons(enc, quality), FeatureUi.Buttons(add, clear), files,
                FeatureUi.Field(Loc.T("cv.outFolder"), outFolder), FeatureUi.Buttons(run, cancel), bar, status, results,
                Ui.Heading(Loc.T("cv.unavailable")), Ui.Muted(Loc.T("cv.unavailableHelp")), unavailable,
            },
        };
        return Ui.PageFrame(Loc.T("cv.title"), Loc.T("cv.help"), body);
    }
}
