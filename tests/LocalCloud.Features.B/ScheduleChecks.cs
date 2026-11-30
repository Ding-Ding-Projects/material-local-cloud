using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class ScheduleChecks
{
    public static void Run(Checker c)
    {
        var s = new Settings(Path.Combine(c.Scratch, "sched"));
        s.Set("theme", "light"); s.Set("lang", "en"); s.Set("motion.reduced", false);
        ScheduleFeature.Attach(new Desktop.Pages.PageContext(s, null!, _ => { }, (_, _) => { }, _ => { }));
        var night = new ScheduleRule { Id = "n", Setting = ScheduleSettings.Theme, Value = "Dark", Start = "20:00", End = "07:00" };
        var monday = new DateTime(2026, 11, 30, 21, 0, 0); // a Monday
        c.Check("schedule: a window past midnight is active at 21:00 and 03:00, not at noon", ScheduleEvaluator.IsActive(night, monday) && ScheduleEvaluator.IsActive(night, monday.AddHours(6)) && !ScheduleEvaluator.IsActive(night, monday.AddHours(-9)));
        c.Check("schedule: weekdays and dates limit a rule", !ScheduleEvaluator.IsActive(new ScheduleRule { Setting = "Theme", Value = "Dark", EveryDay = false, Days = [0], Start = "00:00", End = "23:59" }, monday) && !ScheduleEvaluator.IsActive(new ScheduleRule { Setting = "Theme", Value = "Dark", FromDate = "2027-01-01", Start = "00:00", End = "23:59" }, monday));
        var low = new ScheduleRule { Id = "l", Setting = ScheduleSettings.Theme, Value = "Light", Start = "00:00", End = "00:00", Priority = 1 };
        var high = new ScheduleRule { Id = "h", Setting = ScheduleSettings.Theme, Value = "Dark", Start = "00:00", End = "00:00", Priority = 5 };
        c.Check("schedule: higher priority wins, equal priority the later rule", ScheduleEvaluator.Evaluate([high, low], monday, null).Theme == "Dark" && ScheduleEvaluator.Evaluate([new ScheduleRule { Id = "a", Setting = "Theme", Value = "Light", Start = "00:00", End = "00:00" }, new ScheduleRule { Id = "b", Setting = "Theme", Value = "Dark", Start = "00:00", End = "00:00" }], monday, null).Theme == "Dark");
        c.Check("schedule: validation names the reason", ScheduleEvaluator.Validate(new ScheduleRule { Setting = "Theme", Value = "Purple", Start = "20:00", End = "07:00" }) is not null && ScheduleEvaluator.Validate(new ScheduleRule { Setting = "Theme", Value = "Dark", Start = "25:00", End = "07:00" }) is not null && ScheduleEvaluator.Validate(night) is null);

        // Applying: shown while active, own choice returns afterwards.
        ScheduleFeature.Save(s, [night]);
        ScheduleFeature.Evaluate(monday);
        c.Check("schedule: the scheduled theme shows while the rule is active", s.GetString("theme", "") == "dark");
        ScheduleFeature.Evaluate(monday.AddHours(-9));
        c.Check("schedule: the saved choice comes back when the rule ends", s.GetString("theme", "") == "light" && !s.GetBool("sched.applied.theme", false));
        ScheduleFeature.Evaluate(monday);
        s.Set("theme", "light");
        c.Check("schedule: a change made during a rule wins until the rule ends", ScheduleFeature.Evaluate(monday.AddMinutes(5)) is not null && s.GetString("theme", "") == "light");
        ScheduleFeature.Evaluate(monday.AddHours(-9));
        c.Check("schedule: after the rule ends the person's own choice stays", s.GetString("theme", "") == "light" && !s.GetBool("sched.user.theme", false));

        // Language is stored in the app's own keys; School mode wins.
        c.Check("schedule: mapping to the app's stored keys", ScheduleFeature.Map("Language", "Cantonese")[0] == ("lang", "yue") && ScheduleFeature.Map("Motion", "Off").Count == 2 && ScheduleFeature.Map("Motion", "Off")[0] == ("motion.master", "false"));
        var langRule = new ScheduleRule { Id = "lg", Setting = ScheduleSettings.Language, Value = "Cantonese", Start = "00:00", End = "00:00" };
        SchoolModeFeature.Attach(new Desktop.Pages.PageContext(s, null!, _ => { }, (_, _) => { }, _ => { }));
        SchoolModeFeature.Store.Enable(); SchoolModeFeature.Apply(s);
        ScheduleFeature.Save(s, [langRule]);
        ScheduleFeature.Evaluate(monday);
        c.Check("schedule: School mode keeps English over a scheduled language", s.GetString("lang", "") == "en");
        SchoolModeFeature.Store.ForceOff(); SchoolModeFeature.Apply(s);
        ScheduleFeature.Evaluate(monday);
        c.Check("schedule: without School mode the scheduled language shows", s.GetString("lang", "") == "yue");
        ScheduleFeature.Save(s, []); ScheduleFeature.Evaluate(monday);
        c.Check("schedule: deleting the rules restores the saved language", s.GetString("lang", "") != "yue");

        // The file source is validated as a whole.
        c.Check("schedule: a valid file source is read", ScheduleEvaluator.ParseFile("{\"version\":1,\"theme\":\"Light\",\"fontSize\":16}", 40).Values.Count == 2);
        c.Check("schedule: an unknown field refuses the whole file", ScheduleEvaluator.ParseFile("{\"version\":1,\"theme\":\"Light\",\"secret\":\"x\"}", 40).Error.Length > 0);
        c.Check("schedule: a duplicate field, a bad value and a wrong version are refused", ScheduleEvaluator.ParseFile("{\"version\":1,\"theme\":\"Light\",\"theme\":\"Dark\"}", 40).Error.Length > 0 && ScheduleEvaluator.ParseFile("{\"version\":1,\"theme\":\"Neon\"}", 30).Error.Length > 0 && ScheduleEvaluator.ParseFile("{\"version\":2}", 12).Error.Length > 0);
        c.Check("schedule: an oversized file is refused unread", ScheduleEvaluator.ParseFile("{\"version\":1}", ScheduleEvaluator.MaxFileBytes + 1).Error.Length > 0);

        // Display name.
        var d = new Settings(Path.Combine(c.Scratch, "name"));
        c.Check("name: the shipped name is the default", DisplayNameFeature.Current(d) == AppIdentity.ShippedName);
        c.Check("name: a rename is applied and returns one history summary", DisplayNameFeature.Rename(d, "  Workshop Cloud ", out _) is { } && DisplayNameFeature.Current(d) == "Workshop Cloud");
        c.Check("name: the same name again is no change", DisplayNameFeature.Rename(d, "Workshop Cloud", out var e1) is null && e1.Length == 0);
        c.Check("name: empty, long and control names are refused", DisplayNameFeature.Rename(d, "   ", out var e2) is null && e2 == "length" && DisplayNameFeature.Rename(d, new string('x', 81), out _) is null && DisplayNameFeature.Rename(d, "a\u0007b", out var e3) is null && e3 == "control");
        c.Check("name: the title bar string follows the name", Loc.T("app.name") == "Workshop Cloud");
        DisplayNameFeature.Reset(d);
        c.Check("name: one action resets to the shipped name", DisplayNameFeature.Current(d) == AppIdentity.ShippedName);
        c.Check("name: diagnostics keep the shipped name whatever is shown", AppIdentity.DiagnosticsName == AppIdentity.ShippedName);
        c.Check("name: the data folder does not follow the name", !FeaturePaths.DataDirectory.Contains("Workshop"));
    }
}
