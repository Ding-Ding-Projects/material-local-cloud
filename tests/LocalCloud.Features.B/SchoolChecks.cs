using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class SchoolChecks
{
    public static void Run(Checker c)
    {
        var file = Path.Combine(c.Scratch, "school", "school-mode.json");
        var clock = DateTimeOffset.UtcNow;
        var store = new SchoolModeStore(file, () => clock, 10_000);
        c.Check("school: starts off with the default name", !store.Enabled && store.Name == "School mode");
        store.Enable();
        c.Check("school: turning on needs no secret and is saved", store.Enabled && new SchoolModeStore(file, null, 10_000).Enabled);
        c.Check("school: without a secret it turns off freely", store.TryTurnOff(null) == SchoolOffOutcome.TurnedOff);
        store.Enable();
        c.Check("school: PIN accepted, short and text refused", store.SetSecret("2468") && SchoolModeRules.SecretProblemKey("12") is not null && SchoolModeRules.SecretProblemKey("1234567") is null);
        c.Check("school: replacing the secret needs the old one", !store.SetSecret("135790", "0000") && store.SetSecret("135790", "2468"));
        c.Check("school: wrong secret counted, mode stays on", store.TryTurnOff("nope") == SchoolOffOutcome.Wrong && store.Enabled);
        c.Check("school: second wrong still free", store.TryTurnOff("nope") == SchoolOffOutcome.Wrong && store.WaitUntil is null);
        c.Check("school: third wrong starts a wait", store.TryTurnOff("nope") == SchoolOffOutcome.Wrong && store.WaitUntil is not null);
        c.Check("school: during the wait even the right secret is refused", store.TryTurnOff("135790") == SchoolOffOutcome.Waiting && store.Enabled);
        clock = clock.AddMinutes(10);
        c.Check("school: after the wait the right secret turns it off", store.TryTurnOff("135790") == SchoolOffOutcome.TurnedOff && !store.Enabled);
        c.Check("school: the secret is stored as a salted hash only", !File.ReadAllText(file).Contains("135790") && File.ReadAllText(file).Contains("pbkdf2-sha256"));
        store.Rename("Homework time");
        c.Check("school: rename is kept", store.Name == "Homework time" && new SchoolModeStore(file, null, 10_000).Name == "Homework time");
        c.Check("school: bad names refused", SchoolModeRules.NameProblemKey("") is not null && SchoolModeRules.NameProblemKey(new string('x', 41)) is not null && SchoolModeRules.NameProblemKey("ok") is null);
        store.Enable(); store.SetMethod(SchoolOffMethod.Passkey);
        c.Check("school: passkey refused unless verified", store.TurnOffAfterPasskey(false) == SchoolOffOutcome.Wrong && store.TurnOffAfterPasskey(true) == SchoolOffOutcome.TurnedOff);
        c.Check("school: unavailable passkey falls back to the secret", SchoolPasskeyRules.Plan(SchoolOffMethod.Passkey, HelloAvailability.NoDevice, true).Route == SchoolOffRoute.Secret);
        var other = new SchoolModeStore(file, null, 10_000);
        store.Enable();
        c.Check("school: another app's change is noticed live", other.ReloadIfChanged() is var changed && other.Enabled);
        store.Reset();
        c.Check("school: deleting the record resets everything", !File.Exists(file) && !store.Enabled && store.Name == "School mode");

        var all = "1111100";
        c.Check("schedule: weekday inside the window", SchoolSchedule.IsActive(new DateTime(2026, 11, 30, 9, 0, 0), all, 510, 930));
        c.Check("schedule: weekday outside the window", !SchoolSchedule.IsActive(new DateTime(2026, 11, 30, 16, 0, 0), all, 510, 930));
        c.Check("schedule: weekend day off", !SchoolSchedule.IsActive(new DateTime(2026, 11, 29, 9, 0, 0), all, 510, 930));
        c.Check("schedule: past-midnight window belongs to its starting day", SchoolSchedule.IsActive(new DateTime(2026, 12, 1, 1, 0, 0), "1000000", 22 * 60, 2 * 60) && !SchoolSchedule.IsActive(new DateTime(2026, 11, 30, 1, 0, 0), "1000000", 22 * 60, 2 * 60));
        c.Check("schedule: toggling a day", SchoolSchedule.Toggle("1111100", 5) == "1111110");

        var s = new Settings(Path.Combine(c.Scratch, "sp"));
        s.Set("lang", "yue"); s.Set("funny", 3);
        SchoolModeFeature.Attach(new Desktop.Pages.PageContext(s, null!, _ => { }, (_, _) => { }, _ => { }));
        SchoolModeFeature.Store.Enable(); SchoolModeFeature.Apply(s);
        c.Check("school: forces English and plain tone, suspends wording", s.GetString("lang", "") == "en" && s.GetInt("funny", -1) == 0 && s.GetBool("school", false));
        s.Set("lang", "both");
        c.Check("school: a language change while on is put back", s.GetString("lang", "") == "en");
        SchoolModeFeature.Store.ForceOff(); SchoolModeFeature.Apply(s);
        c.Check("school: turning off restores the saved choices", s.GetString("lang", "") == "yue" && s.GetInt("funny", -1) == 3 && !s.GetBool("school", true));
    }
}
