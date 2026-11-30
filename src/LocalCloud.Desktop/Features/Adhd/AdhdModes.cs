using System.Globalization;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>What the window should do for the current attention modes. One decision, read by every consumer.</summary>
public sealed record AdhdState(bool Focus, bool Low, bool Time, bool One, bool Momentum)
{
    public bool QuietNotices => Low;
    public bool SoundsAllowed => !Low;
    public bool MotionAllowed => !Low;
    public bool Any => Focus || Low || Time || One || Momentum;
}

/// <summary>The five modes are independent and each is off by default. Copy states facts and never scores or congratulates.</summary>
public static class AdhdModes
{
    public static readonly string[] Ids = ["focus", "low", "time", "one", "momentum"];
    public static string Key(string id) => "adhd." + id;
    public static bool On(Settings s, string id) => s.GetBool(Key(id), false);

    public static AdhdState Resolve(Settings s) => new(On(s, "focus"), On(s, "low"), On(s, "time"), On(s, "one"), On(s, "momentum"));

    /// <summary>"1 h 12 min", "7 min", "under a minute". Plain numbers, localised words come from the caller.</summary>
    public static (int Hours, int Minutes) Split(TimeSpan span) => ((int)span.TotalHours, span.Minutes);

    public static string Clock(DateTime now) => now.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// A gentle prompt is due when the mode is on, nothing has been touched for the threshold, and the person has not said "not now"
    /// for a period that is still running.
    /// </summary>
    public static bool MomentumDue(bool enabled, DateTime now, DateTime lastActivity, int thresholdMinutes, DateTime? snoozeUntil) =>
        enabled && now - lastActivity >= TimeSpan.FromMinutes(Math.Max(1, thresholdMinutes)) && (snoozeUntil is null || now >= snoozeUntil);

    public static DateTime? SnoozeUntil(Settings s) => DateTime.TryParse(s.GetString("adhd.momentum.snooze", ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;

    /// <summary>Whether a toast of this kind may interrupt while Low stimulation is on: only what genuinely needs a person.</summary>
    public static bool ToastAllowed(AdhdState state, string kind) => !state.Low || kind is "bad" or "warn";

    /// <summary>Stricter ranges for the single next action text.</summary>
    public static string CleanAction(string text) => text.Trim().Length > 140 ? text.Trim()[..140] : text.Trim();
}
