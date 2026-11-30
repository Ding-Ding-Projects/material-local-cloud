using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

public enum FieldKind { Text, Number, Path, Choice }

/// <summary>One field of a guided form. The validator is the only validator: the direct form and the wizard both call it.</summary>
public sealed record GuidedField(string Key, string LabelKey, string HelpKey, FieldKind Kind, string Suggested, Func<string, string?> Validate, IReadOnlyList<string>? Choices = null);

public sealed record GuidedFormSpec(string Id, string TitleKey, IReadOnlyList<GuidedField> Fields, Func<IReadOnlyDictionary<string, string>, string?> Submit);

/// <summary>Validators shared by forms: the same rule runs for a typed value, a browsed path and a wizard step.</summary>
public static class FieldRules
{
    public static Func<string, string?> Name(int max = 63) => v => v.Trim().Length == 0 ? "form.err.required" : v.Trim().Length > max ? "form.err.tooLong" : v.Any(char.IsControl) ? "form.err.control" : null;
    public static Func<string, string?> Range(int min, int max) => v => int.TryParse(v.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? (n < min || n > max ? "form.err.range" : null) : "form.err.number";
    public static Func<string, string?> ExistingFolder() => v => string.IsNullOrWhiteSpace(v) ? "form.err.required" : !Path.IsPathFullyQualified(v) ? "form.err.path" : !Directory.Exists(v) ? "form.err.missing" : null;
    public static Func<string, string?> OneOf(IReadOnlyList<string> allowed) => v => allowed.Contains(v) ? null : "form.err.choice";
}

/// <summary>
/// Builds the guided form from a spec: suggested valid values instead of blank boxes, inline validation as the person types, a clear
/// button on every text box, and a Custom label when the person leaves the suggestion. The wizard asks one field per step and runs
/// the same validators and the same submit.
/// </summary>
public static class GuidedFormView
{
    /// <summary>Validates every field and returns the keys that failed with their error keys.</summary>
    public static IReadOnlyDictionary<string, string> Check(GuidedFormSpec spec, IReadOnlyDictionary<string, string> values) =>
        spec.Fields.Select(f => (f.Key, Error: f.Validate(values.GetValueOrDefault(f.Key, "")))).Where(x => x.Error is not null).ToDictionary(x => x.Key, x => x.Error!);

    public static string? Submit(GuidedFormSpec spec, IReadOnlyDictionary<string, string> values) =>
        Check(spec, values).Count > 0 ? "invalid" : spec.Submit(values);

    public static FrameworkElement Build(PageContext ctx, GuidedFormSpec spec, FrameworkElement? anchorForWizard = null)
    {
        var values = spec.Fields.ToDictionary(f => f.Key, f => f.Suggested);
        var message = Ui.Text("", Tokens.Type.Body, "Bad");
        var rows = new List<UIElement>();
        foreach (var f in spec.Fields)
        {
            var field = f;
            var error = Ui.Text("", Tokens.Type.Caption, "Bad");
            var custom = Ui.Muted(Loc.T("form.suggested"));
            FrameworkElement input;
            if (field.Kind == FieldKind.Choice)
            {
                input = Ui.Segments((field.Choices ?? []).Select(c => (c, c)).ToList(), values[field.Key], v => { values[field.Key] = v; error.Text = ""; custom.Text = v == field.Suggested ? Loc.T("form.suggested") : Loc.T("form.custom"); }, Loc.T(field.LabelKey));
            }
            else
            {
                var box = Ui.Input(values[field.Key], Loc.T(field.LabelKey)); box.Tag = "literal";
                box.TextChanged += (_, _) =>
                {
                    values[field.Key] = box.Text;
                    error.Text = field.Validate(box.Text) is { } e ? Loc.T(e) : "";
                    custom.Text = box.Text == field.Suggested ? Loc.T("form.suggested") : Loc.T("form.custom");
                };
                var clear = Ui.IconButton(0xe5cd, Loc.T("form.clear") + ": " + Loc.T(field.LabelKey), () => { box.Clear(); box.Focus(); });
                var row = new DockPanel(); DockPanel.SetDock(clear, Dock.Right); row.Children.Add(clear); row.Children.Add(box);
                input = row;
            }
            rows.Add(SettingKit.Setting(field.LabelKey, field.HelpKey, input));
            rows.Add(custom); rows.Add(error);
        }
        void Go()
        {
            var problems = Check(spec, values);
            if (problems.Count > 0) { message.Text = Loc.T(problems.First().Value); return; }
            var result = spec.Submit(values);
            message.Text = result is null ? "" : Loc.Has(result) ? Loc.T(result) : result; Ui.Paint(message, TextBlock.ForegroundProperty, result is null ? "Good" : "Bad");
            if (result is null) { message.Text = Loc.T("form.done"); ctx.Notify(Loc.T("form.done"), "good"); }
        }
        var submit = Ui.Action(Loc.T("form.submit"), Go, "Filled", 0xe877);
        var wizard = Ui.Action(Loc.T("form.wizard"), () => Wizard(ctx, spec, anchorForWizard ?? FeatureRuntime.Window!, values), "Tonal", 0xe8fd);
        rows.Add(Ui.Row(submit, new Border { Width = 8 }, wizard)); rows.Add(message);
        return Ui.Column(8, [.. rows]);
    }

    /// <summary>One field per step with Back, Next and Cancel, running the same validators and the same submit as the direct form.</summary>
    public static void Wizard(PageContext ctx, GuidedFormSpec spec, FrameworkElement anchor, IReadOnlyDictionary<string, string>? start = null)
    {
        var values = spec.Fields.ToDictionary(f => f.Key, f => start?.GetValueOrDefault(f.Key) ?? f.Suggested);
        var index = 0;
        System.Windows.Controls.Primitives.Popup? popup = null;
        var holder = new StackPanel { Margin = new Thickness(10) };
        void Render()
        {
            holder.Children.Clear();
            var f = spec.Fields[index];
            holder.Children.Add(Ui.Muted(Loc.T("form.step", index + 1, spec.Fields.Count)));
            holder.Children.Add(Ui.Heading(Loc.T(f.LabelKey))); holder.Children.Add(Ui.Text(Loc.T(f.HelpKey), Tokens.Type.Label, "Dim"));
            var error = Ui.Text("", Tokens.Type.Caption, "Bad");
            FrameworkElement input;
            if (f.Kind == FieldKind.Choice) input = Ui.Segments((f.Choices ?? []).Select(c => (c, c)).ToList(), values[f.Key], v => values[f.Key] = v, Loc.T(f.LabelKey));
            else { var box = Ui.Input(values[f.Key], Loc.T(f.LabelKey)); box.Tag = "literal"; box.TextChanged += (_, _) => values[f.Key] = box.Text; box.Loaded += (_, _) => box.Focus(); input = box; }
            holder.Children.Add(input); holder.Children.Add(error);
            var back = Ui.Action(Loc.T("form.back"), () => { index--; Render(); }, "Tonal"); back.IsEnabled = index > 0;
            var last = index == spec.Fields.Count - 1;
            var next = Ui.Action(last ? Loc.T("form.submit") : Loc.T("form.next"), () =>
            {
                if (f.Validate(values[f.Key]) is { } e) { error.Text = Loc.T(e); return; }
                if (!last) { index++; Render(); return; }
                var result = Submit(spec, values);
                if (result is null) { popup!.IsOpen = false; ctx.Notify(Loc.T("form.done"), "good"); } else error.Text = result == "invalid" ? Loc.T("form.err.required") : Loc.Has(result) ? Loc.T(result) : result;
            }, "Filled");
            holder.Children.Add(Ui.Row(back, new Border { Width = 6 }, next, new Border { Width = 6 }, Ui.Action(Loc.T("form.cancel"), () => popup!.IsOpen = false, "Quiet")));
        }
        Render();
        popup = Popups.Show(anchor, holder, 380, anchor is Window ? System.Windows.Controls.Primitives.PlacementMode.Center : System.Windows.Controls.Primitives.PlacementMode.Top);
    }
}
