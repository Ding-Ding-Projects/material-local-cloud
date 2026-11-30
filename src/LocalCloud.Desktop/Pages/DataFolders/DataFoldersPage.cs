using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;
using Microsoft.Win32;

namespace LocalCloud.Desktop.Pages.DataFolders;

[Page("data-folders", 290, "folder.page", Icon = 0xe2c8, Group = "customise")]
public sealed class DataFoldersPage : PageBase
{
    public override IReadOnlyDictionary<string, Str> Strings => DataFoldersStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var location = ProfileLocation.Resolve();
        var install = AppContext.BaseDirectory;
        var rows = new List<UIElement>();
        if (location.ProfileMissing) rows.Add(Ui.Text(Loc.T("folder.missing", location.Profile), Tokens.Type.Body, "Warn"));

        UIElement Row(bool profile)
        {
            var current = profile ? s.Folder : location.Save;
            var other = profile ? location.Save : s.Folder;
            var def = profile ? ProfileLocation.DefaultProfile : ProfileLocation.DefaultSave;
            string? chosen = null; var mode = MoveMode.Move;
            var chosenText = Ui.Text("", Tokens.Type.Body, "Tx"); chosenText.Tag = "literal";
            var message = Ui.Text("", Tokens.Type.Body, "Tx");
            var bar = new ProgressBar { Height = 6, Visibility = Visibility.Collapsed, Maximum = 1 };
            var removeOld = Ui.Action(Loc.T("folder.removeOld"), () => { }, "Tonal", 0xe92e); removeOld.Visibility = Visibility.Collapsed;
            var removeNote = Ui.Muted(""); removeNote.Visibility = Visibility.Collapsed;
            var size = Ui.Muted(Loc.T("folder.size", FolderRules.SizeOf(current).ToString("N0", CultureInfo.InvariantCulture)));

            void Say(string text, string brush) { message.Text = text; Ui.Paint(message, TextBlock.ForegroundProperty, brush); }
            void Choose(string path)
            {
                chosen = path; chosenText.Text = Loc.T("folder.chosen", path);
                var p = FolderRules.Validate(path, current, other, install, mode == MoveMode.StartFresh ? 0 : FolderRules.SizeOf(current));
                if (p is not null) { Say(Loc.T(p.Key, p.Detail), "Bad"); chosen = null; } else Say("", "Tx");
            }
            var browse = Ui.Action(Loc.T("folder.browse"), () =>
            {
                var dialog = new OpenFolderDialog { Title = Loc.T(profile ? "folder.profile" : "folder.save"), InitialDirectory = Directory.Exists(current) ? current : null };
                if (dialog.ShowDialog() == true) Choose(dialog.FolderName);
            }, "Tonal", 0xe2c8);
            var apply = Ui.Action(Loc.T("folder.apply"), () =>
            {
                if (chosen is null) { Say(Loc.T("folder.err.empty"), "Bad"); return; }
                var target = chosen; var fromFolder = current; var m = mode;
                var problem = FolderRules.Validate(target, current, other, install, m == MoveMode.StartFresh ? 0 : FolderRules.SizeOf(fromFolder));
                if (problem is not null) { Say(Loc.T(problem.Key, problem.Detail), "Bad"); return; }
                bar.Visibility = Visibility.Visible; bar.Value = 0;
                var progress = new Progress<(int Done, int Total)>(p => { bar.Value = p.Total == 0 ? 1 : (double)p.Done / p.Total; Say(Loc.T("folder.progress", p.Done, p.Total), "Dim"); });
                Task.Run(() =>
                {
                    if (m == MoveMode.StartFresh) return new MoveResult(true, "folder.fresh.ok", 0, 0);
                    return FolderMover.CopyAndVerify(fromFolder, target, progress);
                }).ContinueWith(t => Application.Current.Dispatcher.BeginInvoke(() =>
                {
                    bar.Visibility = Visibility.Collapsed;
                    var r = t.Result;
                    if (!r.Ok) { Say(Loc.T(r.Key, r.Detail), "Bad"); return; }
                    if (profile && m != MoveMode.StartFresh && !new HistoryStore(target).Verify(out _) && Directory.Exists(Path.Combine(fromFolder, ".git"))) { Say(Loc.T("folder.history.bad"), "Bad"); return; }
                    ProfileLocation.Write(profile ? target : location.Profile == ProfileLocation.DefaultProfile ? null : location.Profile, profile ? (location.Save == ProfileLocation.DefaultSave ? null : location.Save) : target);
                    Say(m == MoveMode.StartFresh ? Loc.T("folder.fresh.ok") : Loc.T("folder.move.ok", r.Files, r.Bytes.ToString("N0", CultureInfo.InvariantCulture)) + (profile ? " " + Loc.T("folder.history.ok") : "") + " " + Loc.T("folder.restart.note"), "Good");
                    Context.Notify(Loc.T("folder.restart"), "warn");
                    if (m == MoveMode.Move && Directory.Exists(fromFolder))
                    {
                        removeNote.Text = Loc.T("folder.removeOld.help", fromFolder); removeNote.Visibility = Visibility.Visible; removeOld.Visibility = Visibility.Visible;
                        removeOld.Click += (_, _) => { Context.Notify(FolderMover.RemoveOld(fromFolder) ? Loc.T("folder.removeOld.done") : Loc.T("folder.removeOld.fail"), "info"); removeOld.Visibility = Visibility.Collapsed; removeNote.Visibility = Visibility.Collapsed; };
                    }
                }));
            }, "Filled", 0xe161);
            var modes = Ui.Segments([("move", Loc.T("folder.mode.move")), ("copy", Loc.T("folder.mode.copy")), ("fresh", Loc.T("folder.mode.fresh"))], "move", v => { mode = v switch { "copy" => MoveMode.Copy, "fresh" => MoveMode.StartFresh, _ => MoveMode.Move }; }, Loc.T("folder.mode"));
            var reset = Ui.Action(Loc.T("folder.resetDefault"), () =>
            {
                ProfileLocation.Write(profile ? null : location.Profile == ProfileLocation.DefaultProfile ? null : location.Profile, profile ? (location.Save == ProfileLocation.DefaultSave ? null : location.Save) : null);
                Context.Notify(Loc.T("folder.restart"), "warn"); Say(Loc.T("folder.restart.note"), "Dim");
            }, "Quiet", 0xf053);
            var cur = Ui.Text(Loc.T("folder.current", current), Tokens.Type.Label, "Dim"); cur.Tag = "literal";
            var dft = Ui.Text(Loc.T("folder.default", profile ? "%LOCALAPPDATA%\\MaterialLocalCloud\\desktop" : "%USERPROFILE%\\Documents\\MaterialLocalCloud"), Tokens.Type.Label, "Mut"); dft.Tag = "literal";
            return SettingKit.Section(Loc.T(profile ? "folder.profile" : "folder.save"), Ui.Muted(Loc.T(profile ? "folder.profile.help" : "folder.save.help")), cur, dft, size,
                Ui.Row(browse, new Border { Width = 8 }, reset), chosenText, SettingKit.Setting("folder.mode", "folder.mode.help", modes), Ui.Row(apply), bar, message, removeNote, removeOld);
        }

        rows.Add(Row(true)); rows.Add(Row(false));
        return Ui.PageFrame(Loc.T("folder.page"), Loc.T("folder.help"), Ui.Column(0, [.. rows]));
    }
}
