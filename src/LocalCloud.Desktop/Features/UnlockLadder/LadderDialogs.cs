using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>The ladder's dialogs: one dish, ten sums, whack-a-mole, then the clock. Winning ends the wait and nothing more.</summary>
public static class LadderDialogs
{
    private static UnlockLadder? _ladder;
    public static UnlockLadder Ladder => _ladder ??= new UnlockLadder(new LadderLedger(Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots") ? Path.Combine(FeaturePaths.DataDirectory, "ladder.json") : LadderLedger.DefaultPath));

    public static readonly IReadOnlyList<DishName> Dishes =
    [
        new("hargow", "Shrimp dumpling", "蝦餃"), new("siumai", "Pork and shrimp dumpling", "燒賣"), new("charsiubao", "Barbecue pork bun", "叉燒包"),
        new("cheungfun", "Steamed rice noodle roll", "腸粉"), new("fungzao", "Braised chicken feet", "鳳爪"), new("eggtart", "Egg tart", "蛋撻"),
        new("lopgo", "Turnip cake", "蘿蔔糕"), new("lomaigai", "Sticky rice in lotus leaf", "糯米雞"), new("paigwat", "Steamed spareribs", "蒸排骨"),
        new("sesame", "Sesame ball", "煎堆"), new("mango", "Mango pudding", "芒果布丁"), new("wuhgok", "Taro dumpling", "芋角"),
    ];

    private static void Card(PageContext ctx, params UIElement[] rows)
    {
        var card = Ui.Card(Ui.Column(10, rows), "S2", 20); card.Width = 520; card.MaxHeight = 640;
        ctx.ShowDialog(Ui.Card(Ui.Scroll(card), "S2", 0));
    }

    public static void Show(PageContext ctx, string lockId, string label, FrameworkElement anchor)
    {
        var store = LockFeature.Store;
        var school = SchoolModeFeature.Active;
        var stamp = store.LockoutStamp(lockId);
        var offer = Ladder.Offer(lockId, stamp, school);
        if (!offer.Available)
        {
            var why = offer.Why switch { LadderUnavailable.BudgetSpent => "ladder.budgetSpent", LadderUnavailable.FellThisLockout => "ladder.fell", _ => "ladder.notWaiting" };
            Card(ctx, Ui.Heading(Loc.T("ladder.title")), Ui.Text(Loc.T(why)), Ui.Muted(Loc.T("ladder.honest")), Ui.Action(Loc.T("lock.done"), ctx.HideDialog, "Filled"));
            return;
        }
        Rung(ctx, lockId, label, anchor, stamp, school, offer.Rung, offer.SkipsLeft);
    }

    private static void Next(PageContext ctx, string lockId, string label, FrameworkElement anchor, long stamp, bool school, LadderStep step)
    {
        if (step.Cleared)
        {
            LockFeature.Store.ClearWaitByLadder(lockId);
            Card(ctx, Ui.Heading(Loc.T("ladder.cleared")), Ui.Text(Loc.T("ladder.cleared.body")), Ui.Muted(Loc.T("ladder.honest")), Ui.Action(Loc.T("lock.done"), () => { ctx.HideDialog(); LockFeature.ShowUnlockAgain(ctx, lockId, label, anchor); }, "Filled"));
            return;
        }
        var offer = Ladder.Offer(lockId, stamp, school);
        if (step.Kind == LadderStepKind.Retry || offer.Available) { Rung(ctx, lockId, label, anchor, stamp, school, offer.Available ? offer.Rung : step.Rung, offer.SkipsLeft); return; }
        Card(ctx, Ui.Heading(Loc.T("ladder.title")), Ui.Text(Loc.T("ladder.fell")), Ui.Muted(Loc.T("ladder.honest")), Ui.Action(Loc.T("lock.done"), ctx.HideDialog, "Filled"));
    }

    private static void Rung(PageContext ctx, string lockId, string label, FrameworkElement anchor, long stamp, bool school, LadderRung rung, int skipsLeft)
    {
        var head = Ui.Heading(Loc.T("ladder.title"));
        var left = Ui.Muted(Loc.T("ladder.skipsLeft", skipsLeft));
        switch (rung)
        {
            case LadderRung.DimSum:
            {
                var ch = Ladder.NextDish(lockId, stamp, school, Dishes, false);
                if (ch is null) { Next(ctx, lockId, label, anchor, stamp, school, new LadderStep(LadderStepKind.Fell, LadderRung.Sums)); return; }
                var buttons = new List<UIElement>();
                for (var i = 0; i < ch.Choices.Count; i++)
                {
                    var idx = i;
                    buttons.Add(Ui.Action(ch.Choices[i], () => Next(ctx, lockId, label, anchor, stamp, school, Ladder.AnswerDish(lockId, stamp, school, ch.Nonce, idx)), "Tonal"));
                }
                Card(ctx, head, left, Ui.Text(Loc.T("ladder.dish.q", ch.Clue), Tokens.Type.Title), Ui.Column(6, buttons.ToArray()), Ui.Action(Loc.T("lock.cancel"), ctx.HideDialog, "Quiet"));
                break;
            }
            case LadderRung.Sums:
            {
                var ch = Ladder.NextSums(lockId, stamp, school);
                if (ch is null) { Next(ctx, lockId, label, anchor, stamp, school, new LadderStep(LadderStepKind.Fell, LadderRung.Mole)); return; }
                var boxes = new List<TextBox>(); var rows = new List<UIElement>();
                foreach (var p in ch.Problems)
                {
                    var tb = Ui.Input("", p); tb.Width = 100; tb.Tag = "literal"; boxes.Add(tb);
                    var t = Ui.Text(p + " =", Tokens.Type.Body, "Tx", mono: true); t.Width = 110; t.Tag = "literal";
                    rows.Add(Ui.Row(t, tb));
                }
                void Submit() => Next(ctx, lockId, label, anchor, stamp, school, Ladder.AnswerSums(lockId, stamp, school, ch.Nonce, boxes.Select(b => int.TryParse(b.Text, out var v) ? v : int.MinValue).ToList()));
                Card(ctx, head, left, Ui.Muted(Loc.T("ladder.sums.help")), Ui.Column(4, rows.ToArray()), Ui.Row(Ui.Action(Loc.T("lock.submit"), Submit, "Filled"), new Border { Width = 8 }, Ui.Action(Loc.T("lock.cancel"), ctx.HideDialog, "Quiet")));
                break;
            }
            case LadderRung.Mole:
                Mole(ctx, lockId, label, anchor, stamp, school, head, left);
                break;
            default:
                Card(ctx, head, Ui.Text(Loc.T("ladder.fell")), Ui.Action(Loc.T("lock.done"), ctx.HideDialog, "Filled"));
                break;
        }
    }

    private static void Mole(PageContext ctx, string lockId, string label, FrameworkElement anchor, long stamp, bool school, UIElement head, UIElement left)
    {
        var ch = Ladder.NextMole(lockId, stamp, school);
        if (ch is null) { Next(ctx, lockId, label, anchor, stamp, school, new LadderStep(LadderStepKind.Fell, LadderRung.Clock)); return; }
        var hits = new List<MoleHit>(); var started = DateTime.UtcNow;
        var grid = new UniformGrid { Columns = 3, Rows = 3 }; var cells = new List<Button>();
        var score = Ui.Text("", Tokens.Type.Body, "Tx"); AutomationProperties.SetLiveSetting(score, AutomationLiveSetting.Polite);
        var timeLeft = Ui.Muted("");
        for (var i = 0; i < 9; i++)
        {
            var cell = i;
            var b = new Button { Content = (i + 1).ToString(), Style = (Style)Application.Current.FindResource("Tonal"), Margin = new Thickness(4), MinHeight = 64, MinWidth = 64 };
            AutomationProperties.SetName(b, Loc.T("ladder.mole.cell", i + 1));
            b.Click += (_, _) => hits.Add(new MoleHit(cell, (int)(DateTime.UtcNow - started).TotalMilliseconds));
            cells.Add(b); grid.Children.Add(b);
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            var t = (int)(DateTime.UtcNow - started).TotalMilliseconds;
            timeLeft.Text = Loc.T("ladder.mole.time", Math.Max(0, (ch.DurationMs - t) / 1000));
            var active = ch.Moles.Where(m => t >= m.AppearMs && t < m.AppearMs + m.VisibleMs).Select(m => m.Cell).ToHashSet();
            for (var i = 0; i < 9; i++) cells[i].Content = active.Contains(i) ? "●" : (i + 1).ToString();
            score.Text = Loc.T("ladder.mole.score", hits.Count);
            if (t >= ch.DurationMs + 100) { timer.Stop(); Next(ctx, lockId, label, anchor, stamp, school, Ladder.AnswerMole(lockId, stamp, school, ch.Nonce, hits)); }
        };
        var card = Ui.Card(Ui.Column(10, head, left, Ui.Text(Loc.T("ladder.mole.intro", ch.Needed, ch.Moles.Count, ch.DurationMs / 1000)), grid, timeLeft, score, Ui.Action(Loc.T("lock.cancel"), () => { timer.Stop(); ctx.HideDialog(); }, "Quiet")), "S2", 20);
        card.Width = 520;
        card.PreviewKeyDown += (_, e) => { var d = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1; if (d >= 0) { cells[d].RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); e.Handled = true; } };
        ctx.ShowDialog(card, () => timer.Stop());
        timer.Start();
    }
}
