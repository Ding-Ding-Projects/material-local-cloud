using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Pages.Secrets;

/// <summary>
/// Shows a secret value only after the person asks for it, keeps it on screen for a short time and then wipes the box.
/// The value is fetched when the button is pressed, never earlier, so opening a dialog costs no read.
/// </summary>
public static class RevealDialog
{
    public const int Seconds = 30;

    public static IReadOnlyDictionary<string, Str> Strings { get; } = new Dictionary<string, Str>
    {
        ["rev.warn"] = new("The value is shown in plain text on this screen. Make sure nobody is looking, then reveal it.", "數值會以明文顯示在此畫面。請確定沒有人在看,然後再顯示。"),
        ["rev.show"] = new("Reveal for {0} seconds", "顯示 {0} 秒"),
        ["rev.countdown"] = new("Hides in {0} s", "{0} 秒後隱藏"),
        ["rev.hide"] = new("Hide now", "立即隱藏"),
        ["rev.hidden"] = new("The value is hidden again. Reveal it once more to see it.", "數值已再次隱藏。再按一次顯示即可查看。"),
        ["rev.copy"] = new("Copy value", "複製數值"),
        ["rev.copied"] = new("Value copied. It stays on the clipboard until you replace it.", "數值已複製,會留在剪貼簿直到你取代它。"),
        ["rev.value"] = new("Value", "數值"),
    };

    public static void Show(ConsolePage page, string title, Func<Task<string>> fetch)
    {
        var body = new StackPanel();
        var area = new Border();
        DispatcherTimer? timer = null;
        var left = 0;

        void Hidden()
        {
            timer?.Stop();
            area.Child = K.Notice("info", Loc.T("rev.hidden"));
        }

        void Offer()
        {
            var reveal = Ui.Action(Loc.T("rev.show", Seconds), async () =>
            {
                string value;
                try { value = await fetch(); }
                catch (Exception e) when (e is not OperationCanceledException) { page.Say("bad", ConsolePage.Describe(e)); page.Context.HideDialog(); return; }
                var box = K.Code(value, Loc.T("rev.value"), 120, readOnly: true);
                var count = Ui.Text("", Tokens.Type.Label, "Mut", wrap: false);
                var copy = Ui.Action(Loc.T("rev.copy"), () => { Ui.CopyToClipboard(box.Text); page.Context.Notify(Loc.T("rev.copied"), "good"); }, "Outlined", 0xe14d);
                var hide = Ui.Action(Loc.T("rev.hide"), () => { box.Text = ""; Hidden(); }, "Quiet", 0xe8f5);
                area.Child = new StackPanel { Children = { box, new Border { Height = 8 }, count, new Border { Height = 4 }, K.Buttons(copy, hide) } };
                left = Seconds; count.Text = Loc.T("rev.countdown", left);
                timer?.Stop();
                timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                timer.Tick += (_, _) =>
                {
                    left--;
                    if (left <= 0) { box.Text = ""; Hidden(); return; }
                    count.Text = Loc.T("rev.countdown", left);
                };
                timer.Start();
            }, "Filled", 0xe8f4);
            area.Child = new StackPanel { Children = { K.Notice("warn", Loc.T("rev.warn")), new Border { Height = 12 }, reveal } };
        }

        Offer();
        body.Children.Add(area);
        // Closing the dialog wipes the box and stops the clock, so the value never outlives the window.
        body.Unloaded += (_, _) => { timer?.Stop(); area.Child = null; };
        page.Show(title, body, 560);
    }
}
