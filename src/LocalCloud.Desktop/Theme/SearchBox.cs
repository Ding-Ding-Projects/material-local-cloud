using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme;

/// <summary>
/// A search field with its own regular-expression and case switches. Regex execution is bounded; an invalid pattern
/// is reported beside the field and matches nothing. The full regex builder is listed as unbuilt in the parity inventory.
/// </summary>
public sealed class SearchBox : Border
{
    private readonly TextBox _text;
    private readonly ToggleButton _regex, _case;
    private readonly TextBlock _error;
    private Regex? _compiled;

    public event Action? Changed;

    public SearchBox(string name, string placeholder)
    {
        _text = new TextBox { ToolTip = placeholder, MinHeight = 36, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent };
        AutomationProperties.SetName(_text, name);
        _regex = Flag(".*", Loc.T("search.regex"));
        _case = Flag("Aa", Loc.T("search.case"));
        _error = Ui.Text("", Tokens.Type.Caption, "Bad", wrap: false);
        _error.Visibility = Visibility.Collapsed; _error.Margin = new Thickness(0, 0, 8, 0);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = Ui.Icon(0xef7a, 18); icon.Margin = new Thickness(12, 0, 0, 0);
        grid.Children.Add(icon);
        Grid.SetColumn(_text, 1); grid.Children.Add(_text);
        var tail = Ui.Row(_error, _case, _regex); Grid.SetColumn(tail, 2); grid.Children.Add(tail);
        Child = grid;
        CornerRadius = Tokens.Sm; BorderThickness = new Thickness(1);
        Ui.Paint(this, BackgroundProperty, "S2");
        Ui.Paint(this, BorderBrushProperty, "Ln2");
        _text.TextChanged += (_, _) => Recompile();
        _regex.Click += (_, _) => Recompile();
        _case.Click += (_, _) => Recompile();
    }

    private static ToggleButton Flag(string text, string name)
    {
        var b = new ToggleButton { Content = text, Style = (Style)Application.Current.FindResource("Choice"), MinHeight = 28, MinWidth = 32, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(0, 0, 4, 0), FontFamily = Tokens.Mono, FontSize = 11, ToolTip = name };
        AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary>This field with the full regex builder beside it. Each owner keeps its own pattern, flags and sample.</summary>
    public FrameworkElement WithBuilder(string owner) => LocalCloud.Desktop.Shell.ShellHooks.Context is { } c ? LocalCloud.Desktop.Features.RegexBuilderAttach.Wrap(this, owner, c) : this;

    public string Text { get => _text.Text; set => _text.Text = value; }
    public bool IsRegex => _regex.IsChecked == true;
    public TextBox Box => _text;

    private void Recompile()
    {
        _compiled = null; _error.Visibility = Visibility.Collapsed;
        if (IsRegex && _text.Text.Length > 0)
        {
            try { _compiled = new Regex(_text.Text, (_case.IsChecked == true ? RegexOptions.None : RegexOptions.IgnoreCase) | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
            catch (ArgumentException e) { _error.Text = Loc.T("search.invalid"); _error.ToolTip = e.Message; _error.Visibility = Visibility.Visible; }
        }
        Changed?.Invoke();
    }

    public bool Matches(string candidate)
    {
        var query = _text.Text;
        if (query.Length == 0) return true;
        if (IsRegex)
        {
            if (_compiled is null) return false;
            try { return _compiled.IsMatch(candidate); } catch (RegexMatchTimeoutException) { return false; }
        }
        return candidate.Contains(query, _case.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }
}
