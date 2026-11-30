using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>A slim dock above the status bar: the running operation's title, real progress, elapsed time, cancel and a bounded, searchable output.</summary>
[FeatureAttach(36)]
public static class OperationsDockFeature
{
    private static Border? _dock;
    private static bool _expanded;
    private static PageContext? _ctx;

    public static void Attach(PageContext context)
    {
        _ctx = context;
        if (FeatureRuntime.Layer is not { } layer) return;
        _dock = new Border { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 32), Visibility = Visibility.Collapsed };
        layer.Children.Add(_dock);
        OperationTracker.Changed += () => Application.Current?.Dispatcher.BeginInvoke(Render);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => { if (OperationTracker.All.Any(o => o.Status == OperationStatus.Running)) Render(); };
        timer.Start();
    }

    public static void Render()
    {
        if (_dock is null || _ctx is null) return;
        var op = OperationTracker.All.FirstOrDefault(o => o.Status == OperationStatus.Running) ?? OperationTracker.All.FirstOrDefault(o => o.Finished is { } f && DateTime.Now - f < TimeSpan.FromSeconds(8));
        if (op is null) { _dock.Visibility = Visibility.Collapsed; return; }
        var title = Ui.Text(op.Title, Tokens.Type.Body, "Tx", FontWeights.SemiBold, wrap: false);
        var state = Loc.T("ops.status." + op.Status);
        var detail = Ui.Muted(state + " · " + op.Elapsed.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture));
        var bar = new ProgressBar { Width = 180, Height = 6, Maximum = 1, Value = op.Progress ?? 0, IsIndeterminate = op.Progress is null && op.Status == OperationStatus.Running && !Motion.Reduced, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        AutomationProperties.SetName(bar, op.Title + ": " + (op.Progress is { } p ? (int)(p * 100) + "%" : state));
        var cancel = Ui.Action(Loc.T("ops.cancel"), () => op.Cancel.Cancel(), "Outlined", 0xe047); cancel.IsEnabled = op.Status == OperationStatus.Running;
        var toggle = Ui.IconButton(_expanded ? 0xe5cf : 0xe5ce, Loc.T("ops.output"), () => { _expanded = !_expanded; Render(); });
        var header = Ui.Row(title, bar, detail, new Border { Width = 12 }, cancel, toggle);
        var body = new StackPanel { Children = { header } };
        if (_expanded)
        {
            var output = new TextBox { IsReadOnly = true, AcceptsReturn = true, Height = 140, Width = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = Tokens.Mono, FontSize = 12, Text = string.Join(Environment.NewLine, op.Lines.TakeLast(200)), Tag = "literal" };
            AutomationProperties.SetName(output, Loc.T("ops.output"));
            output.ScrollToEnd(); body.Children.Add(output);
        }
        var card = Ui.Card(body, "S1", 12); card.CornerRadius = Tokens.Md;
        _dock.Child = card; _dock.Visibility = Visibility.Visible;
    }
}
