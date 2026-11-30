using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// The info icon and the self-explaining setting row used by every feature page. An info icon opens a short popup with the long
/// explanation; the row itself always shows a one-line description, so a setting never needs a manual.
/// </summary>
public static class InfoIcon
{
    private static string Long(string key) => Loc.Has(key + ".more") ? Loc.T(key + ".more") : Loc.T(key);

    /// <summary>A small info button. The help text key is resolved when the popup opens, so a language change applies at once.</summary>
    public static Button Create(string helpKey, string? subjectKey = null)
    {
        var name = Loc.T("info.about", subjectKey is null ? Loc.T(helpKey) : Loc.T(subjectKey));
        var b = new Button { Content = Ui.Icon(0xe88e, 16, "Mut"), Style = (Style)Application.Current.FindResource("Quiet"), Padding = new Thickness(0), Width = 28, Height = 28, MinHeight = 28, MinWidth = 28, ToolTip = name, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(b, name);
        AutomationProperties.SetHelpText(b, Long(helpKey));
        if (!(FeatureRuntime.Settings?.GetBool("info.icons", true) ?? true)) b.Visibility = Visibility.Collapsed;
        b.Click += (_, _) =>
        {
            var text = Ui.Text(Long(helpKey), Tokens.Type.Body, "Tx"); text.MaxWidth = 300;
            var panel = Ui.Column(8, Ui.Text(Loc.T("info.title"), Tokens.Type.Label, "Mut", FontWeights.Medium), text);
            panel.Margin = new Thickness(8);
            Popups.Show(b, panel, 340, PlacementMode.Bottom);
        };
        return b;
    }
}

/// <summary>Shared layout for feature pages: titled cards and labelled settings with a description and an info icon.</summary>
public static class SettingKit
{
    public static Border Section(string title, params UIElement[] rows)
    {
        var card = Ui.Card(Ui.Column(12, [Ui.Heading(title), .. rows]));
        card.Margin = new Thickness(0, 0, 0, 16);
        return card;
    }

    /// <summary>A control with its label, a one-line description and an info icon; keys come from the owning page's strings.</summary>
    public static UIElement Setting(string labelKey, string helpKey, FrameworkElement control)
    {
        var label = Ui.Text(Loc.T(labelKey), Tokens.Type.Body, "Tx", FontWeights.Medium);
        var line = Ui.Muted(Loc.T(helpKey));
        var head = new DockPanel { LastChildFill = true };
        var info = InfoIcon.Create(helpKey, labelKey); DockPanel.SetDock(info, Dock.Right);
        head.Children.Add(info); head.Children.Add(label);
        var col = Ui.Column(4, head, line, control);
        control.Margin = new Thickness(0, 4, 0, 0);
        return col;
    }

    public static UIElement SwitchSetting(string labelKey, string helpKey, bool on, Action<bool> changed)
    {
        var sw = Ui.Switch(Loc.T(labelKey), on, changed);
        var info = InfoIcon.Create(helpKey, labelKey);
        var line = Ui.Muted(Loc.T(helpKey)); line.Margin = new Thickness(0, 0, 0, 0); line.TextWrapping = TextWrapping.Wrap;
        var head = new DockPanel { LastChildFill = true }; DockPanel.SetDock(info, Dock.Right);
        head.Children.Add(info); head.Children.Add(sw);
        return Ui.Column(2, head, line);
    }

    public static Button Reset(string key, Action reset) => Ui.Action(Loc.T(key), reset, "Quiet", 0xf053);
}
