using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>Draws toasts for notices that may interrupt. A toast never takes focus; Escape on a focused toast dismisses it.</summary>
[FeatureAttach(10)]
public static class NotificationFeature
{
    private static StackPanel? _stack;

    public static void Attach(PageContext context)
    {
        NotificationHub.Init(context.Settings);
        if (_stack is null && FeatureRuntime.Layer is not null)
        {
            _stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 44), MaxWidth = 460 };
            AutomationProperties.SetName(_stack, Loc.T("notif.region"));
            FeatureRuntime.AddToLayer(_stack);
        }
        NotificationHub.Posted += (notice, toast) => { if (toast) Show(notice); };
    }

    public static void Show(Notice notice)
    {
        var stack = _stack;
        if (stack is null) return;
        var (fill, fore, icon) = notice.Kind switch { "good" => ("GoodC", "Good", 0x2714), "warn" => ("WarnC", "Warn", 0x26A0), "bad" => ("BadC", "Bad", 0x2716), _ => ("S3", "Tx", 0x2139) };
        var text = Ui.Text(notice.Text, Tokens.Type.Body, fore); text.MaxWidth = 360;
        var close = Ui.IconButton(0xe5cd, Loc.T("notif.dismiss"), () => { });
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var glyph = Ui.Icon(icon, 20, fore); glyph.Margin = new Thickness(0, 0, 10, 0);
        Grid.SetColumn(text, 1); Grid.SetColumn(close, 2);
        row.Children.Add(glyph); row.Children.Add(text); row.Children.Add(close);
        var card = Ui.Card(row, fill, 12); card.Margin = new Thickness(0, 8, 0, 0); card.CornerRadius = Tokens.Sm; card.Focusable = true;
        var live = notice.Kind is "bad" or "warn" ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite;
        AutomationProperties.SetLiveSetting(card, live);
        AutomationProperties.SetName(card, Loc.T("notif.kind." + notice.Kind) + ": " + notice.Text);
        void Remove() { stack.Children.Remove(card); }
        close.Click += (_, _) => Remove();
        card.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { Remove(); e.Handled = true; } };
        stack.Children.Insert(0, card);
        while (stack.Children.Count > 4) stack.Children.RemoveAt(stack.Children.Count - 1);
        Motion.Enter(card, "toast");
        UIElementAutomationPeer.CreatePeerForElement(card)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        if (notice.Kind != "bad")
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(NotificationHub.Seconds) };
            timer.Tick += (_, _) => { if (card.IsMouseOver || card.IsKeyboardFocusWithin) return; timer.Stop(); Remove(); };
            timer.Start();
        }
    }
}
