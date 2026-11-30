using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class AdhdChecks
{
    public static void Run(Checker c)
    {
        var s = new Settings(Path.Combine(c.Scratch, "a"));
        NotificationHub.Init(s);
        var st = AdhdModes.Resolve(s);
        c.Check("adhd: every mode is off by default", !st.Any);
        foreach (var id in AdhdModes.Ids) s.Set(AdhdModes.Key(id), true);
        var all = AdhdModes.Resolve(s);
        c.Check("adhd: modes are independent and all can be on", all is { Focus: true, Low: true, Time: true, One: true, Momentum: true });
        s.Set(AdhdModes.Key("low"), false);
        c.Check("adhd: turning one off leaves the others", AdhdModes.Resolve(s) is { Low: false, Focus: true, Momentum: true });
        s.Set(AdhdModes.Key("low"), true);
        c.Check("adhd: low stimulation allows only warnings and errors as toasts", !AdhdModes.ToastAllowed(AdhdModes.Resolve(s), "info") && !AdhdModes.ToastAllowed(AdhdModes.Resolve(s), "good") && AdhdModes.ToastAllowed(AdhdModes.Resolve(s), "bad") && AdhdModes.ToastAllowed(AdhdModes.Resolve(s), "warn"));
        c.Check("adhd: low stimulation reaches the notification hub", !NotificationHub.ShouldToast("info", new DateTime(2026, 11, 30, 12, 0, 0)) && NotificationHub.ShouldToast("bad", new DateTime(2026, 11, 30, 12, 0, 0)));
        c.Check("adhd: low stimulation silences sounds", ActionSounds.Decide(s, "success", DateTime.Now).Reason == "low-stimulation");
        s.Set(AdhdModes.Key("low"), false);
        c.Check("adhd: without low stimulation info toasts pass", NotificationHub.ShouldToast("info", new DateTime(2026, 11, 30, 12, 0, 0)));

        var now = new DateTime(2026, 11, 30, 12, 0, 0);
        c.Check("momentum: not due before the threshold", !AdhdModes.MomentumDue(true, now, now.AddMinutes(-19), 20, null));
        c.Check("momentum: due at the threshold", AdhdModes.MomentumDue(true, now, now.AddMinutes(-20), 20, null));
        c.Check("momentum: never due when the mode is off", !AdhdModes.MomentumDue(false, now, now.AddHours(-5), 20, null));
        c.Check("momentum: not now holds for the stated period", !AdhdModes.MomentumDue(true, now, now.AddHours(-5), 20, now.AddMinutes(30)) && AdhdModes.MomentumDue(true, now, now.AddHours(-5), 20, now.AddMinutes(-1)));
        s.Set("adhd.momentum.snooze", now.AddHours(1).ToString("o"));
        c.Check("momentum: snooze survives as stored text", AdhdModes.SnoozeUntil(s) == now.AddHours(1));
        c.Check("time: hours and minutes split", AdhdModes.Split(TimeSpan.FromMinutes(72)) == (1, 12) && AdhdModes.Clock(new DateTime(2026, 11, 30, 7, 5, 0)) == "07:05");
        c.Check("one thing: text is trimmed and capped", AdhdModes.CleanAction("  write the reply  ") == "write the reply" && AdhdModes.CleanAction(new string('x', 400)).Length == 140);
    }
}
