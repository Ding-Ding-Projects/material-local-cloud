using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// The dramatic result of an install. Success celebrates and leaves on a click, Escape or after a few seconds. A failure stays
/// until it is dismissed and shows the real command (secrets masked), exit code and the last lines of output.
/// </summary>
public static class UpdateTakeover
{
    public const int SuccessSeconds = 7;

    public static void Show(PageContext context, InstallOutcome outcome, Action? restart = null)
    {
        var timer = outcome.Success ? new DispatcherTimer { Interval = TimeSpan.FromSeconds(SuccessSeconds) } : null;
        void Close() { timer?.Stop(); context.HideDialog(); }
        var icon = Ui.Icon(outcome.Success ? 0xf0be : 0xe000, 72, outcome.Success ? "Good" : "Bad");
        var title = Ui.Text(Loc.T(outcome.Success ? "up.success" : "up.failure"), 28, outcome.Success ? "Good" : "Bad", FontWeights.SemiBold);
        title.HorizontalAlignment = HorizontalAlignment.Center; title.TextAlignment = TextAlignment.Center;
        var facts = Ui.Column(4,
            Fact(Loc.T("up.what"), outcome.What), Fact(Loc.T("up.where"), outcome.Where), Fact(Loc.T("up.exit"), outcome.ExitCode.ToString()), Fact(Loc.T("up.took"), outcome.TookText));
        var children = new List<UIElement> { icon, title, facts };
        if (!outcome.Success)
        {
            var command = FeatureUi.Area(Loc.T("up.command"), outcome.CommandMasked, 40, true); var output = FeatureUi.Area(Loc.T("up.output"), outcome.OutputTail, 120, true);
            children.Add(FeatureUi.Field(Loc.T("up.command"), command)); children.Add(FeatureUi.Field(Loc.T("up.output"), output));
            children.Add(Ui.Muted(Loc.T("up.masked")));
        }
        var buttons = new List<UIElement>();
        if (outcome.Success && restart is not null) buttons.Add(Ui.Action(Loc.T("up.restart"), () => { Close(); restart(); }, "Filled"));
        if (!outcome.Success) buttons.Add(Ui.Action(Loc.T("up.copy"), () => Ui.CopyToClipboard(outcome.CommandMasked + "\n" + outcome.OutputTail), "Outlined"));
        buttons.Add(Ui.Action(Loc.T("up.dismiss"), Close, outcome.Success ? "Tonal" : "Filled"));
        children.Add(FeatureUi.Buttons([.. buttons]));
        var card = Ui.Card(Ui.Column(12, [.. children]), "S1", 28); card.MinWidth = 520; card.MaxWidth = 760; card.HorizontalAlignment = HorizontalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetName(card, Loc.T(outcome.Success ? "up.success" : "up.failure"));
        card.MouseLeftButtonUp += (_, e) => { if (outcome.Success && e.OriginalSource is not Button) Close(); };
        card.KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        if (!Motion.Reduced && outcome.Success) icon.RenderTransformOrigin = new Point(0.5, 0.5);
        context.ShowDialog(card, () => timer?.Stop(), null);
        if (!Motion.Reduced) Pulse(icon, outcome.Success);
        if (timer is not null) { timer.Tick += (_, _) => Close(); timer.Start(); }
        card.Focusable = true; card.Focus();
    }

    private static UIElement Fact(string label, string value)
    {
        var l = Ui.Muted(label); l.Width = 90; var v = Ui.Text(value, Tokens.Type.Body, "Tx"); v.Tag = "literal";
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { l, v } };
    }

    private static void Pulse(FrameworkElement icon, bool success)
    {
        icon.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new System.Windows.Media.ScaleTransform(0.4, 0.4); icon.RenderTransform = scale;
        var grow = new System.Windows.Media.Animation.DoubleAnimation(0.4, 1, TimeSpan.FromMilliseconds(success ? 520 : 380)) { EasingFunction = Motion.Ease(success ? "spring" : "emphasized") };
        scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, grow); scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, grow);
    }
}
