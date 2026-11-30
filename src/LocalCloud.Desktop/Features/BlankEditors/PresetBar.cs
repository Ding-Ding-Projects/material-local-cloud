using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>Shows the presets of an editor, what each one sets, and an undo for the last one applied.</summary>
public static class PresetBar
{
    public static FrameworkElement Build(PageContext ctx, EditorDefinition editor)
    {
        var host = new StackPanel();
        void Render()
        {
            host.Children.Clear();
            host.Children.Add(Ui.Heading(Loc.T(editor.NameKey) + " · " + Loc.T("be.presets")));
            host.Children.Add(Ui.Muted(Loc.T("be.help")));
            foreach (var preset in new[] { editor.DefaultsPreset }.Concat(editor.Presets()))
            {
                var p = preset;
                var lines = Ui.Text(Loc.T("be.sets") + " " + string.Join(" · ", p.Lines), Tokens.Type.Caption, "Mut"); lines.Tag = "literal";
                var apply = Ui.Action(Loc.T("be.apply"), () => { PresetEngine.Apply(ctx.Settings, editor, p); ctx.Notify(Loc.T("be.applied", Loc.T(p.NameKey)), "good"); ctx.Rebuild?.Invoke(); }, "Tonal", 0xe877, Loc.T("be.apply") + ": " + Loc.T(p.NameKey));
                var card = Ui.Card(Ui.Column(4, Ui.Text(Loc.T(p.NameKey), Tokens.Type.Body, "Tx", FontWeights.Medium), Ui.Text(Loc.T(p.DescriptionKey), Tokens.Type.Label, "Dim"), lines, Ui.Row(apply)), "S2", 12);
                card.Margin = new Thickness(0, 8, 0, 0);
                host.Children.Add(card);
            }
            var undo = Ui.Action(Loc.T("be.undo"), () => { if (PresetEngine.UndoLast(ctx.Settings, editor)) { ctx.Notify(Loc.T("be.undone"), "info"); ctx.Rebuild?.Invoke(); } }, "Quiet", 0xe166);
            undo.IsEnabled = PresetEngine.CanUndo(editor); undo.Margin = new Thickness(0, 8, 0, 0);
            host.Children.Add(undo);
        }
        Render();
        return host;
    }
}
