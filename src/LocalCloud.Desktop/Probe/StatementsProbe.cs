using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Shell;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// Small facts the front screen must state and the folding filter row: the version with its updated-at time beside it,
/// the free-of-charge statement, and a filter row that folds away, remembers it, and names a filter that is still active.
/// </summary>
internal static class StatementsProbe
{
    public static void Run(MainWindow window, Settings settings, List<Finding> findings, List<object> checks)
    {
        window.Width = 1440; window.Height = 960; settings.Set("lang", "en"); settings.Set("theme", "light"); window.ApplySettings(); LayoutProbe.Pump();
        window.OpenPage("home"); LayoutProbe.Settle();
        var texts = Detectors.Descendants<TextBlock>(window).Where(Detectors.IsShown).Select(t => t.Text).ToList();
        var provenance = texts.Any(t => Regex.IsMatch(t, @"^\d+\.\d+\.\d+ · .*\d{4}"));
        if (!provenance) findings.Add(new("front-provenance-missing", "home", "no version with an updated-at time on the front screen"));
        var free = texts.Any(t => t.StartsWith("Free", StringComparison.Ordinal));
        if (!free) findings.Add(new("free-statement-missing", "home", "the front screen does not say the app is free of charge"));

        // The filter row on a resource table.
        window.OpenPage("requests"); LayoutProbe.Settle();
        Button? fold() => Detectors.Descendants<Button>(window).FirstOrDefault(b => Detectors.IsShown(b) && AutomationProperties.GetItemStatus(b) is "expanded" or "collapsed" && AutomationProperties.GetName(b).StartsWith("Hide filters", StringComparison.Ordinal) | AutomationProperties.GetName(b).StartsWith("Show filters", StringComparison.Ordinal));
        var button = fold();
        if (button is null) { findings.Add(new("filter-fold-missing", "requests", "no control folds the filter row")); return; }
        var searchShown = () => Detectors.Descendants<SearchBox>(window).Any(Detectors.IsShown);
        var wasShown = searchShown();
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); LayoutProbe.Settle();
        var foldedHidden = !searchShown();
        var saved = new Settings(settings.Folder).GetBool("table.requests.filtersOpen", true);
        window.RebuildAll(); LayoutProbe.Settle(); window.OpenPage("requests"); LayoutProbe.Settle();
        var stayedFolded = !searchShown();
        if (!wasShown || !foldedHidden) findings.Add(new("filter-fold-not-applied", "requests", $"shown before {wasShown}, hidden after {foldedHidden}"));
        if (saved || !stayedFolded) findings.Add(new("filter-fold-not-saved", "requests", $"saved open {saved}, folded after rebuild {stayedFolded}"));
        // Put it back so later stages see the ordinary page.
        fold()?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); LayoutProbe.Settle();
        settings.Remove("table.requests.filtersOpen");
        checks.Add(new { name = "statements", provenance, free, filterFold = new { foldedHidden, saved = !saved, stayedFolded } });
    }
}
