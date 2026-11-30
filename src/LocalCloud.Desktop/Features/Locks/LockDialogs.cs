using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;
using LocalCloud.Desktop.Theme;

namespace LocalCloud.Desktop.Features;

/// <summary>The anchored lock wizard and unlock prompt. Both open beside the element they are about, never as a detached dialog.</summary>
public static class LockDialogs
{
    public static string PolicyLabel(LockPolicy p) => Loc.T("lock.policy." + p);
    public static string FactorLabel(LockFactors f) => Loc.T("lock.factor." + f);

    private static Popup Open(FrameworkElement anchor, FrameworkElement content, double width = 380) =>
        Popups.Show(anchor, content, width, anchor is Window ? PlacementMode.Center : PlacementMode.Right, 640);

    private static string WaitText(DateTimeOffset? until) => until is { } t ? Loc.T("lock.waiting", t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)) : "";

    private static UIElement Disclosure() => Ui.Column(4,
        Ui.Text(Loc.T("lock.disclosure"), Tokens.Type.Label, "Warn"),
        Recovery(Tokens.Type.Caption));

    /// <summary>The reset instructions: the sentence is wording, the folder path under it is literal and never reworded.</summary>
    public static UIElement Recovery(double size)
    {
        var path = Ui.Text(FeaturePaths.DataDirectory, size, "Mut", mono: true); path.Tag = "literal";
        return Ui.Column(2, Ui.Text(Loc.T("lock.recovery"), size, "Mut"), path);
    }

    // ---- unlock prompt -----------------------------------------------------------------------------------------------------

    public static void ShowUnlock(PageContext ctx, string id, string label, FrameworkElement anchor, Action? done = null)
    {
        var store = LockFeature.Store;
        if (!LockFeature.Gate.TryBegin(id)) return;
        Popup? popup = null;
        var holder = new StackPanel { Margin = new Thickness(10) };
        var attempt = store.Begin(id);
        var keypad = new PinKeypad();
        var message = Ui.Text("", Tokens.Type.Body, "Bad");

        void Close() { LockFeature.Gate.End(id); if (popup is not null) popup.IsOpen = false; }
        void Success()
        {
            store.StartGrant(id);
            Close(); LockFeature.Enforce();
            ctx.Notify(Loc.T("lock.unlocked", label), "good");
            done?.Invoke();
        }
        void Result(UnlockResult r)
        {
            switch (r.Outcome)
            {
                case UnlockOutcome.Unlocked: Success(); return;
                case UnlockOutcome.NextFactor: Render(); return;
                case UnlockOutcome.Waiting: message.Text = WaitText(r.WaitUntil); Render(); return;
                case UnlockOutcome.Unavailable: message.Text = Loc.T("lock.unavailable"); Render(); return;
                default:
                    message.Text = r.WaitUntil is { } w ? Loc.T("lock.wrongWait", WaitText(w)) : Loc.T("lock.wrong", r.FreeAttemptsLeft);
                    attempt = store.Begin(id); keypad.Clear(); Render(); return;
            }
        }

        void Render()
        {
            holder.Children.Clear();
            holder.Children.Add(Ui.Heading(Loc.T("lock.unlockTitle", label)));
            holder.Children.Add(Ui.Muted(PolicyLabel(store.PolicyOf(id))));
            holder.Children.Add(new Border { Height = 8 });
            var wait = store.WaitUntil(id);
            if (store.PolicyOf(id) == LockPolicy.None)
            {
                holder.Children.Add(Ui.Action(Loc.T("lock.confirm"), () => Result(new UnlockResult(UnlockOutcome.Unlocked)), "Filled", 0xe898));
            }
            else if (wait is not null)
            {
                holder.Children.Add(Ui.Text(WaitText(wait), Tokens.Type.Body, "Warn"));
                holder.Children.Add(Ui.Action(Loc.T("ladder.play"), () => { Close(); LadderDialogs.Show(ctx, id, label, anchor); }, "Tonal", 0xe037));
            }
            else if (attempt?.Next is { } factor)
            {
                var steps = attempt.Steps;
                holder.Children.Add(Ui.Muted(Loc.T("lock.step", attempt.Index + 1, steps.Count, FactorLabel(factor))));
                FrameworkElement input;
                if (factor == LockFactors.Pin) input = BuildPinPad(keypad, v => Result(attempt.Submit(v)), Close);
                else
                {
                    var box = new PasswordBox { MinHeight = 36, MaxLength = 128 };
                    AutomationProperties.SetName(box, FactorLabel(factor));
                    void Go() { var v = box.Password; box.Clear(); Result(attempt.Submit(v)); }
                    box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Go(); };
                    box.Loaded += (_, _) => box.Focus();
                    input = Ui.Column(8, box, Ui.Row(Ui.Action(Loc.T("lock.submit"), Go, "Filled", 0xe898), new Border { Width = 8 }, Ui.Action(Loc.T("lock.cancel"), Close, "Quiet")));
                }
                holder.Children.Add(input);
            }
            holder.Children.Add(message);
            // Recovery code: works during a wait, single use.
            var recovery = new PasswordBox { MinHeight = 32, MaxLength = 16 }; AutomationProperties.SetName(recovery, Loc.T("lock.recoveryCode"));
            var useRecovery = Ui.Action(Loc.T("lock.recoveryCode"), () => { var r = store.UseRecoveryCode(id, recovery.Password); recovery.Clear(); if (r.Unlocked) Success(); else { message.Text = Loc.T("lock.recoveryWrong"); } }, "Quiet");
            holder.Children.Add(new Expander { Header = Loc.T("lock.recoveryCode"), Content = Ui.Column(6, recovery, useRecovery), Margin = new Thickness(0, 8, 0, 0) });
            holder.Children.Add(Ui.Link(Loc.T("support.forgot"), () => { Close(); ctx.Open("support-desk"); }));
            holder.Children.Add(new Border { Height = 8 });
            holder.Children.Add(Disclosure());
        }
        Render();
        popup = Open(anchor, holder);
        popup.Closed += (_, _) => LockFeature.Gate.End(id);
    }

    /// <summary>The access-control style keypad and the manual field, both feeding one entry and one attempt.</summary>
    public static FrameworkElement BuildPinPad(PinKeypad keypad, Action<string> submit, Action cancel)
    {
        var shuffle = FeatureRuntime.Settings?.GetBool("lock.shuffle", false) ?? false;
        var display = Ui.Text(keypad.Masked, Tokens.Type.Title, "Tx", mono: true); display.Tag = "literal";
        var announce = Ui.Muted(keypad.Announcement); AutomationProperties.SetLiveSetting(announce, AutomationLiveSetting.Polite);
        void Refresh() { display.Text = keypad.Masked; announce.Text = Loc.T("lock.digits", keypad.Length); }
        var manual = new PasswordBox { MinHeight = 32, MaxLength = PinRules.MaxLength }; AutomationProperties.SetName(manual, Loc.T("lock.pinManual"));
        manual.PasswordChanged += (_, _) => { keypad.SetFromManual(manual.Password); Refresh(); };
        var grid = new UniformGrid { Columns = 3 };
        foreach (var key in PinKeypad.Layout(shuffle).SelectMany(r => r))
        {
            var k = key;
            var text = k.Kind switch { KeypadKind.Digit => k.Digit.ToString(), KeypadKind.Clear => Loc.T("lock.clear"), _ => Loc.T("lock.back") };
            var b = new Button { Content = text, Style = (Style)Application.Current.FindResource("Tonal"), Margin = new Thickness(3), MinHeight = 44, MinWidth = 64 };
            AutomationProperties.SetName(b, k.Kind switch { KeypadKind.Digit => Loc.T("lock.digit", k.Digit), KeypadKind.Clear => Loc.T("lock.clear"), _ => Loc.T("lock.back") });
            b.Click += (_, _) => { if (k.Kind == KeypadKind.Digit) keypad.Press(k.Digit); else if (k.Kind == KeypadKind.Clear) keypad.Clear(); else keypad.Backspace(); manual.Password = keypad.EntryForField(); Refresh(); };
            grid.Children.Add(b);
        }
        var root = new StackPanel();
        root.PreviewKeyDown += (_, e) =>
        {
            var d = e.Key is >= Key.D0 and <= Key.D9 ? (char)('0' + (e.Key - Key.D0)) : e.Key is >= Key.NumPad0 and <= Key.NumPad9 ? (char)('0' + (e.Key - Key.NumPad0)) : '\0';
            if (d != '\0' && !manual.IsKeyboardFocused) { keypad.Press(d); manual.Password = keypad.EntryForField(); Refresh(); e.Handled = true; }
            else if (e.Key == Key.Back && !manual.IsKeyboardFocused) { keypad.Backspace(); manual.Password = keypad.EntryForField(); Refresh(); e.Handled = true; }
            else if (e.Key == Key.Enter) { var v = keypad.EntryForField(); keypad.Clear(); manual.Clear(); Refresh(); submit(v); e.Handled = true; }
        };
        var submitButton = Ui.Action(Loc.T("lock.submit"), () => { var v = keypad.EntryForField(); keypad.Clear(); manual.Clear(); Refresh(); submit(v); }, "Filled", 0xe898);
        root.Children.Add(display); root.Children.Add(announce); root.Children.Add(grid); root.Children.Add(manual);
        root.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), Children = { submitButton, new Border { Width = 8 }, Ui.Action(Loc.T("lock.cancel"), cancel, "Quiet") } });
        return root;
    }

    // ---- wizard ---------------------------------------------------------------------------------------------------------------

    public static void ShowWizard(PageContext ctx, string id, string label, FrameworkElement anchor)
    {
        var store = LockFeature.Store;
        Popup? popup = null;
        var policy = LockPolicy.Pin; var duration = UnlockDuration.UntilRestart;
        var totpSecret = Totp.NewSecret();
        var holder = new StackPanel { Margin = new Thickness(10) };
        var pin = new PasswordBox { MinHeight = 32, MaxLength = PinRules.MaxLength }; AutomationProperties.SetName(pin, Loc.T("lock.factor.Pin"));
        var pwd = new PasswordBox { MinHeight = 32, MaxLength = 128 }; AutomationProperties.SetName(pwd, Loc.T("lock.factor.Password"));
        var code = Ui.Input("", Loc.T("lock.confirmCode")); code.MaxLength = 8; code.Tag = "literal";
        var ack = new CheckBox { Content = Loc.T("lock.ack"), Margin = new Thickness(0, 8, 0, 0) }; AutomationProperties.SetName(ack, Loc.T("lock.ack"));
        var error = Ui.Text("", Tokens.Type.Body, "Bad");

        void Render()
        {
            holder.Children.Clear();
            holder.Children.Add(Ui.Heading(Loc.T("lock.wizardTitle", label)));
            holder.Children.Add(Ui.Muted(Loc.T("lock.wizardTarget", label)));
            var policies = new[] { LockPolicy.Pin, LockPolicy.Password, LockPolicy.PinPassword, LockPolicy.PasswordTotp, LockPolicy.PinTotp, LockPolicy.PasswordPinTotp };
            holder.Children.Add(Ui.Segments(policies.Select(p => (((int)p).ToString(), PolicyLabel(p))).ToList(), ((int)policy).ToString(), v => { policy = (LockPolicy)int.Parse(v); Render(); }, Loc.T("lock.policy")));
            var f = LockPolicies.Factors(policy);
            if (f.HasFlag(LockFactors.Pin)) { holder.Children.Add(Ui.Muted(Loc.T("lock.factor.Pin") + " (" + Loc.T("lock.pinHelp") + ")")); holder.Children.Add(pin); }
            if (f.HasFlag(LockFactors.Password)) { holder.Children.Add(Ui.Muted(Loc.T("lock.factor.Password") + " (" + Loc.T("lock.pwdHelp") + ")")); holder.Children.Add(pwd); }
            if (f.HasFlag(LockFactors.Totp))
            {
                var uri = Totp.Uri("Material Local Cloud", label, totpSecret);
                holder.Children.Add(Ui.Muted(Loc.T("lock.totpHelp")));
                var qr = new QrView(uri, 160); AutomationProperties.SetName(qr, Loc.T("lock.qrName", label)); holder.Children.Add(qr);
                var manual = Ui.Text(Base32.Group(Base32.Encode(totpSecret)), Tokens.Type.Label, "Tx", mono: true); manual.Tag = "literal"; manual.TextWrapping = TextWrapping.Wrap;
                holder.Children.Add(manual); holder.Children.Add(Ui.Muted("SHA1 · 6 · 30 s"));
                holder.Children.Add(code);
            }
            holder.Children.Add(Ui.Muted(Loc.T("lock.duration")));
            holder.Children.Add(Ui.Segments(UnlockDurations.Choosable.Select(d => (((int)d).ToString(), Loc.T("lock.duration." + d))).ToList(), ((int)duration).ToString(), v => duration = (UnlockDuration)int.Parse(v), Loc.T("lock.duration")));
            holder.Children.Add(Disclosure()); holder.Children.Add(ack); holder.Children.Add(error);
            holder.Children.Add(Ui.Row(Ui.Action(Loc.T("lock.create"), Create, "Filled", 0xe899), new Border { Width = 8 }, Ui.Action(Loc.T("lock.cancel"), () => popup!.IsOpen = false, "Quiet")));
        }

        void Create()
        {
            error.Text = "";
            if (ack.IsChecked != true) { error.Text = Loc.T("lock.ackNeeded"); return; }
            var f = LockPolicies.Factors(policy);
            if (f.HasFlag(LockFactors.Totp) && Totp.Verify(totpSecret, code.Text, DateTimeOffset.UtcNow) < 0) { error.Text = Loc.T("lock.confirmWrong"); return; }
            try
            {
                var codes = store.Configure(id, policy, f.HasFlag(LockFactors.Pin) ? pin.Password : null, f.HasFlag(LockFactors.Totp) ? totpSecret : null, f.HasFlag(LockFactors.Password) ? pwd.Password : null, duration);
                LockFeature.Enforce();
                ShowRecoveryCodes(holder, codes, () => popup!.IsOpen = false);
                ctx.Notify(Loc.T("lock.created", label), "good");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { error.Text = e.Message; }
        }
        Render();
        popup = Open(anchor, holder, 400);
    }

    private static void ShowRecoveryCodes(StackPanel holder, IReadOnlyList<string>? codes, Action done)
    {
        holder.Children.Clear();
        holder.Children.Add(Ui.Heading(Loc.T("lock.codes")));
        holder.Children.Add(Ui.Muted(Loc.T("lock.codes.help")));
        var text = string.Join("\n", codes ?? []);
        var t = Ui.Text(text, Tokens.Type.Body, "Tx", mono: true); t.Tag = "literal"; holder.Children.Add(t);
        holder.Children.Add(Ui.Row(Ui.Action(Loc.T("lock.codes.copy"), () => Ui.CopyToClipboard(text), "Tonal", 0xe14d), new Border { Width = 8 }, Ui.Action(Loc.T("lock.done"), done, "Filled")));
    }

    // ---- picker ----------------------------------------------------------------------------------------------------------------

    public static void ShowPicker(PageContext ctx)
    {
        var store = LockFeature.Store;
        var list = new StackPanel();
        foreach (var r in store.Records.Where(x => x.Policy != LockPolicy.None))
        {
            var rec = r;
            var open = LockFeature.IsLocked(rec.Id);
            list.Children.Add(Ui.Action(rec.Id + " · " + PolicyLabel(rec.Policy) + (open ? "" : " · " + Loc.T("lock.open")), () => { ctx.HideDialog(); LockFeature.Guard(ctx, rec.Id, rec.Id, FeatureRuntime.Window!, () => { }); }, "Tonal", open ? 0xe898 : 0xe899));
        }
        if (list.Children.Count == 0) list.Children.Add(Ui.Muted(Loc.T("lock.none")));
        var card = Ui.Card(Ui.Column(10, Ui.Heading(Loc.T("lock.cmd.unlock")), Ui.Scroll(list), Ui.Action(Loc.T("lock.cancel"), ctx.HideDialog, "Quiet")), "S2", 20);
        card.Width = 480; card.MaxHeight = 560;
        ctx.ShowDialog(card);
    }
}
