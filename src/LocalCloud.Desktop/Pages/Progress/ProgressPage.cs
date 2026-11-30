using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Features;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Progress;

[Page("operations", 410, "ops.page", Icon = 0xe887, Group = "system")]
public sealed class ProgressPage : PageBase
{
    private bool _includeGit;
    private Action? _handler;
    public override IReadOnlyDictionary<string, Str> Strings => ProgressStrings.All;

    public override FrameworkElement Build()
    {
        FeatureRuntime.Attach(Context);
        var s = Context.Settings;
        var list = new StackPanel(); var recovery = new StackPanel(); var interrupted = new StackPanel();
        var start = Ui.Action(Loc.T("ops.start"), () => { }, "Filled", 0xe037);
        var failBtn = Ui.Action(Loc.T("ops.fail"), () => { }, "Tonal", 0xe002);

        async void StartVerify(int from, bool fail)
        {
            var op = OperationTracker.Begin(ProfileVerify.Key, Loc.T("ops.verify"), resumable: true, checkpoint: from.ToString());
            if (op is null) { Context.Notify(Loc.T("ops.running"), "warn"); return; }
            var git = _includeGit;
            await OperationTracker.RunAsync(op, (o, ct) => ProfileVerify.Run(o, ct, s.Folder, git, from, fail));
        }
        start.Click += (_, _) => StartVerify(0, false);
        failBtn.Click += (_, _) => StartVerify(0, true);

        void Render()
        {
            var running = OperationTracker.IsRunning(ProfileVerify.Key);
            start.IsEnabled = !running; failBtn.IsEnabled = !running;
            list.Children.Clear();
            if (OperationTracker.All.Count == 0) list.Children.Add(Ui.Muted(Loc.T("ops.none")));
            foreach (var op in OperationTracker.All.Take(8))
            {
                var bar = new ProgressBar { Maximum = 1, Value = op.Progress ?? 0, Height = 6, IsIndeterminate = op.Progress is null && op.Status == OperationStatus.Running && !Motion.Reduced };
                System.Windows.Automation.AutomationProperties.SetName(bar, op.Title);
                var head = Ui.Text(op.Title + " · " + Loc.T("ops.status." + op.Status), Tokens.Type.Body, "Tx", FontWeights.Medium);
                var meta = Ui.Muted(Loc.T("ops.progress", (int)((op.Progress ?? 0) * 100), op.Lines.Count) + " · " + op.Elapsed.ToString(@"mm\:ss", System.Globalization.CultureInfo.InvariantCulture)); meta.Tag = "literal";
                var card = Ui.Card(Ui.Column(6, head, bar, meta), "S2", 12); card.Margin = new Thickness(0, 6, 0, 0);
                list.Children.Add(card);
            }
            recovery.Children.Clear();
            var failed = OperationTracker.All.FirstOrDefault(o => o.Status == OperationStatus.Failed);
            if (failed is null) recovery.Children.Add(Ui.Muted(Loc.T("ops.recovery.none")));
            else
            {
                var what = Ui.Text(Loc.T("ops.recovery.what", failed.Title, failed.Error ?? ""), Tokens.Type.Body, "Bad"); what.Tag = "literal";
                recovery.Children.Add(what);
                recovery.Children.Add(Ui.Row(Ui.Action(Loc.T("ops.recovery.retry"), () => StartVerify(int.TryParse(failed.Checkpoint, out var c) ? c : 0, false), "Filled", 0xf053), new Border { Width = 8 },
                    Ui.Action(Loc.T("ops.recovery.handoff"), () => { Ui.CopyToClipboard(RecoveryHandOff.Build(DisplayNameFeature.Current(s), failed)); Context.Notify(Loc.T("ops.recovery.copied"), "info"); }, "Tonal", 0xe14d)));
                recovery.Children.Add(Ui.Muted(Loc.T("ops.recovery.never", string.Join(", ", RecoveryHandOff.Forbidden))));
            }
            interrupted.Children.Clear();
            foreach (var i in OperationTracker.Interrupted())
            {
                var item = i;
                interrupted.Children.Add(Ui.Row(Ui.Text(item.Title, Tokens.Type.Body, "Tx"), new Border { Width = 12 },
                    Ui.Action(Loc.T("ops.resume", item.Checkpoint), () => StartVerify(int.TryParse(item.Checkpoint, out var c) ? c : 0, false), "Tonal", 0xe037), new Border { Width = 8 },
                    Ui.Action(Loc.T("ops.discard"), () => { OperationTracker.Forget(item.Key); Render(); }, "Quiet")));
            }
        }
        if (_handler is not null) OperationTracker.Changed -= _handler;
        _handler = () => Application.Current?.Dispatcher.BeginInvoke(Render);
        OperationTracker.Changed += _handler;
        Render();
        var body = Ui.Column(0,
            SettingKit.Section(Loc.T("ops.verify"), Ui.Muted(Loc.T("ops.verify.help")),
                SettingKit.SwitchSetting("ops.verify.git", "ops.verify.git.help", _includeGit, v => _includeGit = v), Ui.Row(start, new Border { Width = 8 }, failBtn), Ui.Muted(Loc.T("ops.fail.help"))),
            interrupted.Children.Count > 0 ? SettingKit.Section(Loc.T("ops.interrupted"), interrupted) : new Border(),
            SettingKit.Section(Loc.T("ops.current"), list),
            SettingKit.Section(Loc.T("ops.recovery"), recovery));
        return Ui.PageFrame(Loc.T("ops.page"), Loc.T("ops.help"), body);
    }
}
