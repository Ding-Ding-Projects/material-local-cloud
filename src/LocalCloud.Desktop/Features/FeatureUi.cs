using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

[assembly: InternalsVisibleTo("LocalCloud.Features.A")]

namespace LocalCloud.Desktop.Features;

/// <summary>Small shared builders for the feature pages: lazy tab bars, labelled fields, multi-line code boxes.</summary>
internal static class FeatureUi
{
    /// <summary>A bar of choice buttons with content built once, the first time a tab is shown.</summary>
    public static FrameworkElement Tabs(string name, params (string Label, Func<FrameworkElement> Build)[] tabs)
    {
        var bar = new WrapPanel();
        var host = new Border { Margin = new Thickness(0, 12, 0, 0) };
        var cache = new Dictionary<int, FrameworkElement>();
        var buttons = new List<System.Windows.Controls.Primitives.ToggleButton>();
        void Show(int i)
        {
            for (var j = 0; j < buttons.Count; j++) buttons[j].IsChecked = j == i;
            if (!cache.TryGetValue(i, out var content)) cache[i] = content = tabs[i].Build();
            host.Child = content;
            Motion.Enter(content, "tab-change");
        }
        for (var i = 0; i < tabs.Length; i++)
        {
            var index = i;
            var b = new System.Windows.Controls.Primitives.ToggleButton { Content = tabs[i].Label, Style = (Style)Application.Current.FindResource("Choice"), Margin = new Thickness(0, 0, 6, 6) };
            AutomationProperties.SetName(b, name + ": " + tabs[i].Label);
            b.Click += (_, _) => Show(index);
            buttons.Add(b); bar.Children.Add(b);
        }
        AutomationProperties.SetName(bar, name);
        var root = new StackPanel { Children = { bar, host } };
        Show(0);
        return root;
    }

    public static UIElement Field(string label, FrameworkElement control)
    {
        var l = Ui.Muted(label); l.Margin = new Thickness(0, 0, 0, 4);
        return new StackPanel { Children = { l, control }, Margin = new Thickness(0, 0, 0, 10) };
    }

    /// <summary>A multi-line monospaced box whose text is data, so personal wording never rewrites it.</summary>
    public static TextBox Area(string name, string text = "", double height = 120, bool readOnly = false)
    {
        var t = Ui.Input(text, name);
        t.AcceptsReturn = true; t.TextWrapping = TextWrapping.NoWrap; t.FontFamily = Tokens.Mono; t.Tag = "literal";
        t.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; t.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        t.MinHeight = height; t.MaxHeight = Math.Max(height, 360); t.IsReadOnly = readOnly; t.VerticalContentAlignment = VerticalAlignment.Top;
        return t;
    }

    public static StackPanel Buttons(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 8) };
        foreach (var i in items) { if (i is FrameworkElement f) f.Margin = new Thickness(0, 0, 8, 0); p.Children.Add(i); }
        return p;
    }

    public static ComboBox Combo(string name, IEnumerable<string> items, string selected)
    {
        var c = new ComboBox { MinWidth = 180, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var i in items) c.Items.Add(i);
        c.SelectedItem = selected; if (c.SelectedIndex < 0 && c.Items.Count > 0) c.SelectedIndex = 0;
        AutomationProperties.SetName(c, name);
        return c;
    }

    public static string? PickOpen(string filter = "All files|*.*")
    {
        var d = new Microsoft.Win32.OpenFileDialog { Filter = filter };
        return d.ShowDialog() == true ? d.FileName : null;
    }

    public static string? PickSave(string name, string filter = "All files|*.*")
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = filter };
        return d.ShowDialog() == true ? d.FileName : null;
    }

    public static TextBlock Status() { var t = Ui.Muted(""); t.Tag = "literal"; return t; }
}
