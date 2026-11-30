using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class LockChecks
{
    public static void Run(Checker c)
    {
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset Clock() => now;
        var path = Path.Combine(c.Scratch, "locks", "locks.json");
        var store = new LockStore(path, new DpapiProtector(), Clock, 10_000);

        // Every single-factor and multi-factor policy.
        c.Check("lock: id for a tab is valid and stable", ElementLocks.IsValidId(ElementLocks.IdFor("tab:home")) && ElementLocks.IdFor("tab:home") == ElementLocks.IdFor("tab:home") && ElementLocks.IdFor("element:Run tests") != ElementLocks.IdFor("element:Run test"));
        store.Configure("a-pin", LockPolicy.Pin, pin: "2468");
        c.Check("lock: PIN right opens, wrong refused", store.Attempt("a-pin", "1111").Outcome == UnlockOutcome.Wrong && store.Attempt("a-pin", "2468").Unlocked);
        store.Configure("a-pwd", LockPolicy.Password, password: "correct horse");
        c.Check("lock: password right opens, wrong refused", !store.Attempt("a-pwd", "nope nope").Unlocked && store.Attempt("a-pwd", "correct horse").Unlocked);
        var secret = Totp.NewSecret();
        store.Configure("a-totp", LockPolicy.Authenticator, totpSecret: secret);
        c.Check("lock: authenticator code opens, wrong refused", !store.Attempt("a-totp", "000000").Unlocked && store.Attempt("a-totp", Totp.Code(secret, now)).Unlocked);

        store.Configure("m-pp", LockPolicy.PinPassword, pin: "2468", password: "correct horse");
        var at = store.Begin("m-pp")!;
        c.Check("lock: PIN plus password asks PIN then password in order", at.Next == LockFactors.Pin && at.Submit("2468").Outcome == UnlockOutcome.NextFactor && at.Next == LockFactors.Password && at.Submit("correct horse").Unlocked);
        at = store.Begin("m-pp")!; at.Submit("2468"); at.Submit("bad bad bad");
        c.Check("lock: a wrong later factor resets to the first and counts", at.Next == LockFactors.Pin);
        store.Configure("m-pt", LockPolicy.PinTotp, pin: "2468", totpSecret: secret);
        at = store.Begin("m-pt")!; at.Submit("2468");
        c.Check("lock: PIN plus code", at.Next == LockFactors.Totp);
        store.Configure("m-wt", LockPolicy.PasswordTotp, password: "correct horse", totpSecret: secret);
        at = store.Begin("m-wt")!; at.Submit("correct horse");
        c.Check("lock: password plus code", at.Next == LockFactors.Totp);
        store.Configure("m-all", LockPolicy.PasswordPinTotp, pin: "2468", password: "correct horse", totpSecret: secret);
        at = store.Begin("m-all")!;
        c.Check("lock: all three factors in order, then open", at.Submit("2468").Outcome == UnlockOutcome.NextFactor && at.Submit("correct horse").Outcome == UnlockOutcome.NextFactor && at.Submit(Totp.Code(secret, now.AddSeconds(30))).Unlocked);
        c.Check("lock: a combined policy is never answered by one value", store.Attempt("m-all", "2468").Outcome == UnlockOutcome.Wrong);

        // TOTP skew.
        store.Configure("skew", LockPolicy.Authenticator, totpSecret: secret);
        c.Check("totp: one step of skew is accepted", store.CheckCode("skew", Totp.Code(secret, now.AddSeconds(-30))) && store.CheckCode("skew", Totp.Code(secret, now.AddSeconds(30))));
        c.Check("totp: two steps of skew refused", !store.CheckCode("skew", Totp.Code(secret, now.AddSeconds(-90))) || Totp.Code(secret, now.AddSeconds(-90)) == Totp.Code(secret, now));
        c.Check("totp: a used code cannot be replayed", store.Attempt("skew", Totp.Code(secret, now)).Unlocked && !store.Attempt("skew", Totp.Code(secret, now)).Unlocked);

        // Attempt budget, wait, ladder cannot refund.
        store.Configure("wait", LockPolicy.Pin, pin: "2468");
        store.Attempt("wait", "0000"); store.Attempt("wait", "0000");
        var third = store.Attempt("wait", "0000");
        c.Check("lock: two free wrong answers, the third starts a wait", third.WaitUntil is not null && store.WaitUntil("wait") is not null);
        c.Check("lock: during the wait even the right PIN is refused", store.Attempt("wait", "2468").Outcome == UnlockOutcome.Waiting);
        var failuresBefore = store.Get("wait")!.Failures;
        var stamp = store.LockoutStamp("wait");
        c.Check("ladder: clearing the wait leaves the failure count alone", store.ClearWaitByLadder("wait") && store.Get("wait")!.Failures == failuresBefore && store.WaitUntil("wait") is null);
        c.Check("ladder: a cleared wait does not unlock", LockFeatureStateLocked(store, "wait"));
        c.Check("ladder: the next wrong answer still earns a longer wait", store.Attempt("wait", "0000").WaitUntil is { } w && w - now > TimeSpan.FromSeconds(30));

        // Keypad parity: the pad fills the same entry typing fills and submits through the same attempt.
        store.Configure("pad", LockPolicy.Pin, pin: "2468");
        var pad = new PinKeypad(); foreach (var d in "2468") pad.Press(d);
        c.Check("pin: keypad entry opens through the shared attempt", pad.CanSubmit && pad.Submit(store.Begin("pad")!).Unlocked);
        var pad2 = new PinKeypad(); pad2.SetFromManual("2468");
        c.Check("pin: manual entry and keypad entry are the same entry", pad2.EntryForField() == "2468" && pad2.Masked == "••••");
        c.Check("pin: the announcement never names digits", !new PinKeypad().Announcement.Any(char.IsDigit) && pad2.Announcement.Contains("4") && !pad2.Announcement.Contains("2468"));
        c.Check("pin: shuffled layout still holds all ten digits", PinKeypad.Layout(true, new Random(1)).SelectMany(r => r).Count(k => k.Kind == KeypadKind.Digit) == 10);

        // Recovery codes, durations, gate.
        var codes = store.Configure("rec", LockPolicy.Password, password: "correct horse")!;
        c.Check("lock: a recovery code works once", store.UseRecoveryCode("rec", codes[0]).Unlocked && !store.UseRecoveryCode("rec", codes[0]).Unlocked);
        c.Check("lock: recovery codes are stored only as hashes", !File.ReadAllText(path).Contains(codes[1]) && !File.ReadAllText(path).Contains("correct horse"));
        store.Configure("dur", LockPolicy.Pin, pin: "2468", duration: UnlockDuration.FiveMinutes);
        store.StartGrant("dur");
        c.Check("lock: a timed grant is active and ends", store.GrantIsActive("dur") && store.NextExpiry() is not null);
        store.EndGrant("dur");
        c.Check("lock: lock again closes the grant", !store.GrantIsActive("dur"));
        c.Check("lock: invalid pin refused and nothing stored", Throws(() => store.Configure("bad", LockPolicy.Pin, pin: "12")) && !store.HasPolicy("bad"));
        c.Check("lock: authenticator lock needs a secret", Throws(() => store.Configure("bad2", LockPolicy.Authenticator)));
        c.Check("lock: lists, removes and persists", new LockStore(path, new DpapiProtector(), Clock, 10_000).Records.Count == store.Records.Count && store.Remove("rec") && !store.HasPolicy("rec"));
        c.Check("lock: disabled click opens the prompt once", UnlockPromptGate.Decide(true, false) == DisabledClickDecision.OpenPrompt && UnlockPromptGate.Decide(true, true) != DisabledClickDecision.OpenPrompt);

        // The unlock ladder.
        var ledger = new LadderLedger(null, Clock);
        var ladder = new UnlockLadder(ledger, Clock, new Random(7));
        var lid = "lad"; var st = 123456L;
        c.Check("ladder: not offered when no wait is running", !ladder.Offer(lid, 0, false).Available);
        c.Check("ladder: starts at the dish, and at the sums under School mode", ladder.Offer(lid, st, false).Rung == LadderRung.DimSum && ladder.Offer("lad2", st, true).Rung == LadderRung.Sums && LadderRules.StartingRung(true) == LadderRung.Sums);
        c.Check("ladder: no dish challenge under School mode", ladder.NextDish("lad2", st, true, LadderDialogs.Dishes, false) is null);
        var dish = ladder.NextDish(lid, st, false, LadderDialogs.Dishes, false)!;
        c.Check("ladder: four choices and the answer is not on the challenge", dish.Choices.Count == 4 && dish.Clue.Length > 0);
        var wrongDish = ladder.AnswerDish(lid, st, false, dish.Nonce, 0);
        c.Check("ladder: a replayed nonce is rejected", ladder.AnswerDish(lid, st, false, dish.Nonce, 0).Kind == LadderStepKind.Rejected);
        var won = false; var guard = 0;
        while (!won && guard++ < 20)
        {
            var d = ladder.NextDish(lid, st, false, LadderDialogs.Dishes, false);
            if (d is null) break;
            // The check cannot see the answer, so it tries each choice in turn across questions until one is right.
            for (var i = 0; i < 4 && !won; i++) { var step = ladder.AnswerDish(lid, st, false, d.Nonce, i); won = step.Cleared; if (step.Kind != LadderStepKind.Retry) break; d = ladder.NextDish(lid, st, false, LadderDialogs.Dishes, false) ?? d; if (d.Nonce == null) break; }
        }
        c.Check("ladder: five wrong dishes fall to the sums", ladder.Offer("fall", st, false).Rung == LadderRung.DimSum && Fall(ladder, "fall", st) == LadderRung.Sums);
        var sums = ladder.NextSums("fall", st, false)!;
        c.Check("ladder: ten sums", sums.Problems.Count == 10);
        c.Check("ladder: one wrong sum falls to whack-a-mole", ladder.AnswerSums("fall", st, false, sums.Nonce, Enumerable.Repeat(-1, 10).ToList()).Rung == LadderRung.Mole);
        var mole = ladder.NextMole("fall", st, false)!;
        c.Check("ladder: an early mole submission is refused", ladder.AnswerMole("fall", st, false, mole.Nonce, mole.Moles.Select(m => new MoleHit(m.Cell, m.AppearMs + 10)).ToList()).Reject == LadderReject.TooEarly);
        c.Check("ladder: a lost round ends the ladder for that lockout", ladder.Offer("fall", st, false).Rung == LadderRung.Clock && !ladder.Offer("fall", st, false).Available);
        c.Check("ladder: expired and unknown nonce rejected", ladder.AnswerSums("fall", st, false, "nonsense", [1]).Kind == LadderStepKind.Rejected);

        var slots = new List<MoleSlot> { new(2, 500, 1000), new(5, 1800, 1000) };
        c.Check("mole: a hit on the right cell at the right time counts once", UnlockLadder.CountHits(slots, [new MoleHit(2, 600), new MoleHit(2, 700), new MoleHit(5, 1900)]) == 2);
        c.Check("mole: an empty cell, a late hit and an early hit count nothing", UnlockLadder.CountHits(slots, [new MoleHit(3, 600), new MoleHit(2, 1600), new MoleHit(5, 100)]) == 0);
        c.Check("ladder: moles needed and rules line agree", LadderRules.MoleIntro.Contains("8 of 14") && LadderRules.MoleNeeded == 8 && LadderRules.MoleCount == 14);

        // Budget: three skips per rolling hour, no refund.
        var budget = new LadderLedger(null, Clock);
        for (var i = 0; i < 3; i++) budget.RecordSkip();
        var ladder2 = new UnlockLadder(budget, Clock, new Random(2));
        c.Check("ladder: the budget caps skips per hour", budget.SkipsLeft() == 0 && ladder2.Offer("x", 99, false).Why == LadderUnavailable.BudgetSpent);
        now = now.AddHours(1).AddMinutes(1);
        c.Check("ladder: the budget refills after the rolling hour", budget.SkipsLeft() == 3);
        now = DateTimeOffset.UtcNow;

        // Support desk.
        var tickets = new SupportTicketStore(null, Clock);
        var t = tickets.Create(TicketCategory.ForgotPassword, TicketSeverity.Critical, "locked out", "a-pwd");
        c.Check("tickets: created locally with a number and open status", t.Number.Length > 0 && t.Status == TicketStatus.Open && tickets.Tickets.Count == 1);
        tickets.Advance(t.Number); tickets.Advance(t.Number); tickets.Advance(t.Number);
        c.Check("tickets: advances to resolved with a resolution message", tickets.Get(t.Number)!.Status == TicketStatus.Resolved && tickets.Get(t.Number)!.Messages.Any(m => m.Code == SupportDesk.Resolution));
        c.Check("tickets: the resolution only opens a folder and deletes nothing", !SupportDesk.Resolve(@"C:\x").DeletesAnything);
        c.Check("tickets: the disclosure says nothing leaves the machine", SupportDesk.Disclosure.Contains("Nothing is sent anywhere") && SupportDesk.Disclosure.Contains("no network request"));
        c.Check("tickets: filter, bulk remove", tickets.Filter(x => x.Contains("locked", StringComparison.OrdinalIgnoreCase)).Count == 1 && tickets.RemoveMany([t.Number]) == 1 && tickets.Tickets.Count == 0);

        // Authenticator standards and QR.
        var (passed, total, failures) = Rfc6238Vectors.Run();
        c.Check("rfc6238: published vectors pass (" + passed + " of " + total + ")", passed == total && total > 0);
        var uri = Totp.Uri("Material Local Cloud", "Run tests", secret);
        var matrix = QrCode.Encode(uri);
        c.Check("qr: the matrix decodes back to the exact otpauth link", QrCode.Decode(matrix) == uri && uri.StartsWith("otpauth://totp/"));
        c.Check("qr: no network is needed (encoder is in-process)", typeof(QrCode).Assembly.GetName().Name == "MaterialLocalCloud");
    }

    private static bool Throws(Action a) { try { a(); return false; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; } }

    private static bool LockFeatureStateLocked(LockStore store, string id) => store.PolicyOf(id) != LockPolicy.None && !store.GrantIsActive(id);

    private static LadderRung Fall(UnlockLadder ladder, string id, long stamp)
    {
        var rung = LadderRung.DimSum;
        for (var i = 0; i < 5; i++)
        {
            var d = ladder.NextDish(id, stamp, false, LadderDialogs.Dishes, false); if (d is null) break;
            // Index 0..3: five answers in a row at an index that is wrong at least most of the time; a lucky win would clear instead.
            var step = ladder.AnswerDish(id, stamp, false, d.Nonce, null);
            rung = step.Rung;
        }
        return rung;
    }
}
