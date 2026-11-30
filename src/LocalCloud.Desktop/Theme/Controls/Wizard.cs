using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Theme.Controls;

/// <summary>One step. <see cref="Build"/> runs once; <see cref="Validate"/> returns an error message or null.</summary>
public sealed record WizardStep(string Title, Func<FrameworkElement> Build, Func<string?>? Validate = null);

/// <summary>
/// A create wizard: numbered steps on the left, the step on the right, Back, Next and the final action below.
/// The final action runs <c>finish</c>, which returns an error message or null; the wizard stays open on an error.
/// </summary>
public sealed class Wizard : Border
{
    private readonly IReadOnlyList<WizardStep> _steps;
    private readonly Func<Task<string?>> _finish;
    private readonly Action _done, _cancel;
    private readonly string _finishLabel;
    private readonly Dictionary<int, FrameworkElement> _built = [];
    private readonly StackPanel _list = new();
    private readonly Border _body = new();
    private readonly TextBlock _error = Ui.Text("", Tokens.Type.Body, "Bad");
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
    private int _index;
    private bool _busy;
    public int Index => _index;

    public Wizard(string title, IReadOnlyList<WizardStep> steps, string finishLabel, Func<Task<string?>> finish, Action done, Action cancel)
    {
        _steps = steps; _finish = finish; _done = done; _cancel = cancel; _finishLabel = finishLabel;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var left = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        left.Children.Add(Ui.Heading(title));
        left.Children.Add(new Border { Height = 12 });
        left.Children.Add(_list);
        var right = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_buttons, Dock.Bottom);
        DockPanel.SetDock(_error, Dock.Bottom);
        right.Children.Add(_buttons); right.Children.Add(_error); right.Children.Add(Ui.Scroll(_body));
        Grid.SetColumn(right, 1);
        grid.Children.Add(left); grid.Children.Add(right);
        Child = grid; Padding = new Thickness(24); CornerRadius = Tokens.Lg; BorderThickness = new Thickness(1); Width = 820; MaxHeight = 640;
        Ui.Paint(this, BackgroundProperty, "S1"); Ui.Paint(this, BorderBrushProperty, "Ln");
        _error.Visibility = Visibility.Collapsed;
        Show(0);
    }

    private void Show(int index)
    {
        _index = Math.Clamp(index, 0, _steps.Count - 1);
        _error.Visibility = Visibility.Collapsed;
        if (!_built.TryGetValue(_index, out var content)) _built[_index] = content = _steps[_index].Build();
        var head = new StackPanel();
        head.Children.Add(Ui.Muted(Loc.T("wiz.step", _index + 1, _steps.Count)));
        head.Children.Add(Ui.Title(_steps[_index].Title));
        content.Margin = new Thickness(0, 12, 0, 0);
        if (content.Parent is Panel p) p.Children.Remove(content);
        head.Children.Add(content);
        _body.Child = head;
        Motion.Enter(head, "tab-change");
        RenderList(); RenderButtons();
    }

    private void RenderList()
    {
        _list.Children.Clear();
        for (var i = 0; i < _steps.Count; i++)
        {
            var current = i == _index; var passed = i < _index;
            var num = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Child = Ui.Text((i + 1).ToString(), Tokens.Type.Label, current ? "OnAccent" : "Dim", FontWeights.Bold, wrap: false) };
            ((TextBlock)num.Child).HorizontalAlignment = HorizontalAlignment.Center;
            Ui.Paint(num, Border.BackgroundProperty, current ? "Accent" : passed ? "Sel" : "S3");
            var t = Ui.Text(_steps[i].Title, Tokens.Type.Body, current ? "Tx" : "Dim", current ? FontWeights.Bold : FontWeights.Normal); t.Margin = new Thickness(10, 0, 0, 0);
            var row = Ui.Row(num, t); row.Margin = new Thickness(0, 0, 0, 12);
            AutomationProperties.SetName(row, Loc.T("wiz.step", i + 1, _steps.Count) + ": " + _steps[i].Title);
            _list.Children.Add(row);
        }
    }

    private void RenderButtons()
    {
        _buttons.Children.Clear();
        var last = _index == _steps.Count - 1;
        var cancel = Ui.Action(Loc.T("wiz.cancel"), _cancel, "Quiet"); cancel.IsEnabled = !_busy;
        _buttons.Children.Add(cancel);
        var back = Ui.Action(Loc.T("wiz.back"), () => Show(_index - 1), "Outlined"); back.IsEnabled = _index > 0 && !_busy; back.Margin = new Thickness(8, 0, 0, 0);
        _buttons.Children.Add(back);
        var next = Ui.Action(last ? _finishLabel : Loc.T("wiz.next"), async () => await NextAsync(last), "Filled"); next.IsEnabled = !_busy; next.Margin = new Thickness(8, 0, 0, 0);
        _buttons.Children.Add(next);
    }

    private async Task NextAsync(bool last)
    {
        var problem = _steps[_index].Validate?.Invoke();
        if (problem is not null) { ShowError(problem); return; }
        if (!last) { Show(_index + 1); return; }
        _busy = true; RenderButtons(); _error.Visibility = Visibility.Collapsed;
        string? failure;
        try { failure = await _finish(); }
        catch (Exception e) { failure = e.Message; }
        _busy = false; RenderButtons();
        if (failure is not null) ShowError(failure); else _done();
    }

    private void ShowError(string message)
    {
        _error.Text = message; _error.Tag = "literal"; _error.Visibility = Visibility.Visible;
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
    }
}
