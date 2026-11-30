using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme;

/// <summary>A small popup menu under a control. Items close it when chosen; Escape and clicking away close it too.</summary>
public sealed class MenuPanel : StackPanel
{
    public Popup? Owner { get; internal set; }
    public void Close() { if (Owner is { } p) p.IsOpen = false; }

    public void Heading(string text)
    {
        var t = Ui.Text(text, Tokens.Type.Caption, "Mut", FontWeights.Medium, wrap: false);
        t.Margin = new Thickness(10, 8, 10, 4);
        Children.Add(t);
    }

    public ToggleButton Item(string label, int? icon, Action click, bool enabled = true, string? trail = null, bool literal = false, bool selected = false)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        FrameworkElement glyph = icon is { } c ? Ui.Icon(c, 18, enabled ? "Dim" : "Mut") : new Border { Width = 20 };
        row.Children.Add(glyph);
        var text = Ui.Text(label, Tokens.Type.Body, enabled ? "Tx" : "Mut", wrap: false); text.Margin = new Thickness(10, 0, 8, 0);
        if (literal) text.Tag = "literal";
        Grid.SetColumn(text, 1); row.Children.Add(text);
        if (trail is not null)
        {
            var pill = Ui.Pill(trail, "S3", "Mut"); Grid.SetColumn(pill, 2); row.Children.Add(pill);
        }
        var b = new ToggleButton { Content = row, Style = (Style)Application.Current.FindResource("Row"), IsEnabled = enabled, IsChecked = selected };
        AutomationProperties.SetName(b, trail is null ? label : label + ", " + trail);
        b.Click += (_, _) => { b.IsChecked = selected; Close(); click(); };
        Children.Add(b);
        return b;
    }

    public void Separator() => Children.Add(Ui.Paint(new Border { Height = 1, Margin = new Thickness(4, 6, 4, 6) }, Border.BackgroundProperty, "Ln"));
}

public static class Popups
{
    /// <summary>Opens a menu under the anchor. Build the content with a <see cref="MenuPanel"/> or any element.</summary>
    public static Popup Show(FrameworkElement anchor, FrameworkElement content, double width = 280, PlacementMode placement = PlacementMode.Bottom, double maxHeight = 560)
    {
        var scroll = Ui.Scroll(content);
        var card = Ui.Card(scroll, "S1", 6, "Ln");
        card.CornerRadius = Tokens.Md; card.Width = width; card.MaxHeight = maxHeight; card.Margin = new Thickness(6);
        var popup = new Popup { PlacementTarget = anchor, Placement = placement, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.None, Child = card };
        if (content is MenuPanel panel) panel.Owner = popup;
        popup.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) popup.IsOpen = false; };
        popup.IsOpen = true;
        Motion.Enter(card, "menu");
        return popup;
    }

    public static readonly string[] Regions =
    [
        "us-east-1", "us-east-2", "us-west-1", "us-west-2", "ca-central-1", "eu-west-1", "eu-west-2", "eu-west-3", "eu-central-1", "eu-north-1",
        "ap-south-1", "ap-southeast-1", "ap-southeast-2", "ap-northeast-1", "ap-northeast-2", "sa-east-1",
    ];
}
