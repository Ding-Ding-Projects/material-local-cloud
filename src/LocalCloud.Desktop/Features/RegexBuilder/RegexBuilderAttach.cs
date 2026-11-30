using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>Attaches the full builder beside a search field. Each owner key keeps its own pattern, flags and sample.</summary>
public static class RegexBuilderAttach
{
    /// <summary>Returns the search field with a builder button beside it. Applying a pattern fills the field and switches it to regex mode.</summary>
    public static FrameworkElement Wrap(SearchBox box, string owner, PageContext context)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(box);
        var open = Ui.Action(Loc.T("rx.open"), () => Open(box, owner, context), "Outlined", 0xef7a, Loc.T("rx.open") + ": " + AutomationProperties.GetName(box.Box));
        open.Margin = new Thickness(8, 0, 0, 0); open.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(open, 1); grid.Children.Add(open);
        if (RegexOwners.Pattern(owner).Length == 0 && box.Text.Length > 0) RegexOwners.SetPattern(owner, box.Text);
        return grid;
    }

    public static void Open(SearchBox box, string owner, PageContext context)
    {
        if (RegexOwners.Pattern(owner).Length == 0) RegexOwners.SetPattern(owner, box.Text);
        var panel = new RegexBuilderPanel(owner, p => { SetRegexMode(box, true); box.Text = p; }, context.Notify);
        var body = Ui.Scroll(panel.Build()); body.MaxHeight = 640; body.MinWidth = 640;
        var close = Ui.Action(Loc.T("rx.close"), context.HideDialog, "Tonal");
        var card = Ui.Card(Ui.Column(12, Ui.Heading(Loc.T("rx.title") + " - " + owner), body, close), "S1", 20);
        card.MaxWidth = 860;
        context.ShowDialog(card);
    }

    private static void SetRegexMode(SearchBox box, bool on)
    {
        var name = Loc.T("search.regex");
        var found = Find(box, name);
        if (found is null || found.IsChecked == on) return;
        found.IsChecked = on;
        found.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    private static ToggleButton? Find(DependencyObject root, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is ToggleButton t && AutomationProperties.GetName(t) == name) return t;
            if (Find(c, name) is { } r) return r;
        }
        foreach (var l in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (l is ToggleButton t && AutomationProperties.GetName(t) == name) return t;
            if (Find(l, name) is { } r) return r;
        }
        return null;
    }
}
