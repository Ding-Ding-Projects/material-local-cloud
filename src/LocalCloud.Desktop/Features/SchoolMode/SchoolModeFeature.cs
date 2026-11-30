using System.Windows;
using System.Windows.Threading;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>A daily window on chosen weekdays. Pure.</summary>
public static class SchoolSchedule
{
    /// <summary>Days are a seven-character 0/1 text, Monday first.</summary>
    public static bool DayOn(string days, DayOfWeek day) { var i = ((int)day + 6) % 7; return days.Length == 7 && days[i] == '1'; }

    public static bool IsActive(DateTime now, string days, int startMinute, int endMinute)
    {
        if (startMinute == endMinute) return false;
        var t = now.Hour * 60 + now.Minute;
        if (startMinute < endMinute) return DayOn(days, now.DayOfWeek) && t >= startMinute && t < endMinute;
        // A window past midnight belongs to the weekday it started on.
        return t >= startMinute ? DayOn(days, now.DayOfWeek) : t < endMinute && DayOn(days, now.AddDays(-1).DayOfWeek);
    }

    public static string Toggle(string days, int index) { var c = (days.Length == 7 ? days : "1111100").ToCharArray(); c[index] = c[index] == '1' ? '0' : '1'; return new string(c); }
}

/// <summary>
/// School mode applied to the running app. While on, the language is forced to English with plain tone, personal wording is
/// suspended and Cantonese and wording controls are omitted from surfaces. The saved choices come back when it is turned off.
/// The record is shared by every app, so a change made elsewhere is noticed within two seconds.
/// </summary>
[FeatureAttach(60)]
public static class SchoolModeFeature
{
    private static bool _applying;
    public static SchoolModeStore Store { get; private set; } = new(null);
    public static bool Active => Store.Enabled;
    public static event Action? Changed;

    public static void Attach(PageContext context)
    {
        var s = context.Settings;
        var test = Environment.GetCommandLineArgs().Any(a => a is "--probe" or "--shots");
        Store = new SchoolModeStore(test ? Path.Combine(s.Folder, "school-mode.json") : SchoolModeStore.SharedPath);
        SyncName(); Apply(s);
        s.Changed += key => { if (Store.Enabled && !_applying && key is "lang" or "funny" or "school") Apply(s); };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => Tick(s);
        timer.Start();
        PaletteRegistry.AddSetting(context, "school", "school.page", "school-mode");
    }

    /// <summary>After a rename only the chosen name appears, including in the tab title.</summary>
    public static void SyncName() { var n = Store.Name; Loc.Register(new Dictionary<string, Str> { ["school.page"] = new(n, n, n) }); }

    public static void Tick(Settings s)
    {
        if (Store.ReloadIfChanged()) { Apply(s); Changed?.Invoke(); }
        if (!s.GetBool("school.schedule.on", false)) return;
        var active = SchoolSchedule.IsActive(DateTime.Now, s.GetString("school.schedule.days", "1111100"), Minutes(s, "school.schedule.start", "08:30"), Minutes(s, "school.schedule.end", "15:30"));
        if (active && !Store.Enabled) { Store.Enable(); s.Set("school.byschedule", true); Apply(s); Changed?.Invoke(); }
        else if (!active && Store.Enabled && s.GetBool("school.byschedule", false)) { Store.ForceOff(); s.Set("school.byschedule", false); Apply(s); Changed?.Invoke(); }
    }

    private static int Minutes(Settings s, string key, string fallback) => QuietHours.TryParse(s.GetString(key, fallback), out var m) ? m : QuietHours.TryParse(fallback, out var f) ? f : 0;

    /// <summary>Makes the profile agree with the shared record.</summary>
    public static void Apply(Settings s)
    {
        _applying = true;
        try
        {
            if (Store.Enabled)
            {
                if (!s.GetBool("school.applied", false)) { s.Set("school.saved.lang", s.GetString("lang", "en")); s.Set("school.saved.funny", s.GetInt("funny", 0)); s.Set("school.applied", true); }
                if (s.GetString("lang", "en") != "en") s.Set("lang", "en");
                if (s.GetInt("funny", 0) != 0) s.Set("funny", 0);
                if (!s.GetBool("school", false)) s.Set("school", true);
            }
            else if (s.GetBool("school.applied", false))
            {
                s.Set("lang", s.GetString("school.saved.lang", "en")); s.Set("funny", s.GetInt("school.saved.funny", 0));
                s.Set("school", false); s.Set("school.applied", false); s.Remove("school.saved.lang"); s.Remove("school.saved.funny");
            }
        }
        finally { _applying = false; }
    }
}
