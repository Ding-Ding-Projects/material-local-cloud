using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.ExternalEditor;

[Page("external-editor", 79, "ee.title", Icon = 0xe14d, Group = "system")]
public sealed class ExternalEditorPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => ExternalEditorStrings.All;
    private EditSession? _session;

    public override FrameworkElement Build()
    {
        var s = Context.Settings;
        var known = Features.ExternalEditor.Known().ToList();
        var names = known.Select(k => k.Name).Append(Loc.T("ee.custom")).ToList();
        var choice = FeatureUi.Combo(Loc.T("ee.editor"), names, names.Contains(s.GetString("editor.name", "")) ? s.GetString("editor.name", "") : names[0]);
        var exe = Ui.Input(s.GetString("editor.exe", ""), Loc.T("ee.exe")); exe.Tag = "literal"; exe.Width = 460; exe.HorizontalAlignment = HorizontalAlignment.Left;
        var args = Ui.Input(s.GetString("editor.args", "\"{file}\""), Loc.T("ee.args"), Loc.T("ee.argsHint")); args.Tag = "literal"; args.Width = 460; args.HorizontalAlignment = HorizontalAlignment.Left;
        var text = FeatureUi.Area(Loc.T("ee.text"), "Edit me in your own editor, then save there.", 160); var status = FeatureUi.Status();
        EditorChoice Current()
        {
            if (choice.SelectedIndex >= 0 && choice.SelectedIndex < known.Count) return known[choice.SelectedIndex];
            return new EditorChoice("custom", Loc.T("ee.custom"), exe.Text.Trim(), args.Text);
        }
        void Persist() { s.Set("editor.name", (string)choice.SelectedItem); s.Set("editor.exe", exe.Text); s.Set("editor.args", args.Text); }
        void Stop() { _session?.Dispose(); _session = null; }
        var open = Ui.Action(Loc.T("ee.open"), () =>
        {
            Stop(); Persist();
            try
            {
                _session = Features.ExternalEditor.Open(Current(), text.Text);
                _session.Saved += t => Application.Current.Dispatcher.BeginInvoke(() => { text.Text = t; status.Text = Loc.T("ee.saved", DateTime.Now.ToString("HH:mm:ss")); });
                status.Text = Loc.T("ee.opened");
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { status.Text = Loc.T("ee.cannot", e.Message); }
        }, "Filled");
        var pull = Ui.Action(Loc.T("ee.pull"), () => { if (_session is null) return; text.Text = _session.ReadNow(); status.Text = Loc.T("ee.pulled"); }, "Outlined");
        var stop = Ui.Action(Loc.T("ee.stop"), () => { Stop(); status.Text = Loc.T("ee.stopped"); }, "Quiet");
        var body = new StackPanel { Children = { FeatureUi.Field(Loc.T("ee.editor"), choice), exe, args, Ui.Muted(Loc.T("ee.customHelp")), FeatureUi.Field(Loc.T("ee.text"), text), FeatureUi.Buttons(open, pull, stop), status } };
        return Ui.PageFrame(Loc.T("ee.title"), Loc.T("ee.help"), body);
    }

    public override bool HasUnsavedWork => false;
}
