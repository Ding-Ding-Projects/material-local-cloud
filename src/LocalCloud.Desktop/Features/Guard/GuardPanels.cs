using System.IO;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features.Guard;

/// <summary>The close prompt shown when work is still running. Cancel is the Escape key; keeping it running is the default.</summary>
internal static class CloseDialog
{
    public enum Answer { Keep, Stop, Cancel }

    /// <summary>Buttons that wrap to a second line when a longer language fills the prompt, so none leaves it.</summary>
    private static WrapPanel Wrapped(params Button[] buttons)
    {
        var panel = new WrapPanel();
        foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 6); panel.Children.Add(b); }
        return panel;
    }

    internal static FrameworkElement Body(int running, int unsaved, UIElement list, UIElement check, UIElement buttons) => new Border
    {
        Padding = new Thickness(24), MaxWidth = 560,
        Child = Ui.Column(10, Ui.Heading(Loc.T("guard.close.title")), Ui.Text(Loc.T("guard.close.body", running, unsaved)), list, check, buttons),
    };

    /// <summary>The same prompt the person sees, built with sample work labels so a probe can draw and measure it.</summary>
    internal static FrameworkElement ForProbe(int running, int unsaved, IReadOnlyList<string> labels)
    {
        var list = new StackPanel();
        foreach (var l in labels.Take(5)) list.Children.Add(Ui.Muted("• " + l));
        var check = new CheckBox { Content = Loc.T("guard.close.remember"), Margin = new Thickness(0, 12, 0, 0) };
        var keep = Ui.Action(Loc.T("guard.close.keep"), () => { }, "Filled"); keep.IsDefault = true;
        var buttons = Wrapped(keep, Ui.Action(Loc.T("guard.close.stop"), () => { }, "Tonal"), Ui.Action(Loc.T("guard.close.cancel"), () => { }, "Quiet"));
        return Body(running, unsaved, list, check, buttons);
    }

    public static Answer Ask(Window? owner, int running, int unsaved, out bool remember)
    {
        var answer = Answer.Cancel;
        var check = new CheckBox { Content = Loc.T("guard.close.remember"), Margin = new Thickness(0, 12, 0, 0), IsChecked = false };
        var window = new Window
        {
            Title = Loc.T("guard.close.title"), Owner = owner, WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, FontFamily = Tokens.Sans,
        };
        Ui.Paint(window, Window.BackgroundProperty, "Bg");
        void Pick(Answer a) { answer = a; window.Close(); }
        var keep = Ui.Action(Loc.T("guard.close.keep"), () => Pick(Answer.Keep), "Filled");
        keep.IsDefault = true;
        var stop = Ui.Action(Loc.T("guard.close.stop"), () => Pick(Answer.Stop), "Tonal");
        var cancel = Ui.Action(Loc.T("guard.close.cancel"), () => Pick(Answer.Cancel), "Quiet");
        cancel.IsCancel = true;
        var labels = WorkTracker.Labels;
        var list = new StackPanel();
        foreach (var l in labels.Take(5)) list.Children.Add(Ui.Muted("• " + l));
        var buttons = Wrapped(keep, stop, cancel);
        window.Content = Body(running, unsaved, list, check, buttons);
        window.ShowDialog();
        remember = check.IsChecked == true && answer != Answer.Cancel;
        return answer;
    }
}

/// <summary>The recovery messages: after a restart, and after an error that the app survived.</summary>
internal static class GuardPanels
{
    public static void ShowRecovered(FeatureContext ctx, GuardRuntime runtime, string kind, string? report)
    {
        ctx.ShowDialog(RecoveredCard(ctx, RecoveredText(kind)));
    }

    internal static FrameworkElement RecoveredCard(FeatureContext? ctx, string text)
    {
        var details = Ui.Action(Loc.T("guard.details"), () => { ctx?.HideDialog(); ctx?.Open("guard"); }, "Tonal");
        var close = Ui.Action(Loc.T("guard.dismiss"), () => ctx?.HideDialog(), "Quiet");
        return Ui.Card(Ui.Column(12, Ui.Icon(0xe8b3, 28, "Accent"), Ui.Heading(Loc.T("guard.recovered.title")), Ui.Text(text), Ui.Row(details, close)));
    }

    internal static string RecoveredText(string kind) => Loc.T(kind switch { "crash" => "guard.recovered.crash", "limit" => "guard.recovered.limit", _ => "guard.recovered.unclean" });

    internal static FrameworkElement HandledCard(FeatureContext? ctx, string? reportPath)
    {
        var copy = Ui.Action(Loc.T("guard.handled.copy"), () => { try { if (reportPath is not null) Ui.CopyToClipboard(File.ReadAllText(reportPath)); } catch (IOException) { } }, "Tonal");
        var close = Ui.Action(Loc.T("guard.dismiss"), () => ctx?.HideDialog(), "Quiet");
        return Ui.Card(Ui.Column(12, Ui.Icon(0xf083, 28, "Accent"), Ui.Heading(Loc.T("guard.handled.title")), Ui.Text(Loc.T("guard.handled.body")), Ui.Row(copy, close)));
    }

    public static void ShowHandled(FeatureContext ctx, GuardRuntime runtime, string? reportPath) => ctx.ShowDialog(HandledCard(ctx, reportPath));
}
