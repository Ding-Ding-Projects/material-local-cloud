using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features.Checks;

public static class NotificationChecks
{
    public static void Run(Checker c)
    {
        var night = new DateTime(2026, 11, 30, 23, 30, 0);
        var morning = new DateTime(2026, 11, 30, 6, 59, 0);
        var noon = new DateTime(2026, 11, 30, 12, 0, 0);
        c.Check("quiet hours cross midnight: 23:30 is quiet", QuietHours.IsQuiet(night, 22 * 60, 7 * 60));
        c.Check("quiet hours cross midnight: 06:59 is quiet", QuietHours.IsQuiet(morning, 22 * 60, 7 * 60));
        c.Check("quiet hours cross midnight: noon is not", !QuietHours.IsQuiet(noon, 22 * 60, 7 * 60));
        c.Check("quiet hours same day window", QuietHours.IsQuiet(noon, 11 * 60, 13 * 60) && !QuietHours.IsQuiet(night, 11 * 60, 13 * 60));
        c.Check("equal start and end means never quiet", !QuietHours.IsQuiet(noon, 600, 600));
        c.Check("time parser accepts 07:05, refuses 25:00 and text", QuietHours.TryParse("07:05", out var m) && m == 425 && !QuietHours.TryParse("25:00", out _) && !QuietHours.TryParse("late", out _));

        var s = new Settings(Path.Combine(c.Scratch, "n"));
        NotificationHub.Init(s);
        s.Set("notif.quiet.on", true); s.Set("notif.quiet.start", "22:00"); s.Set("notif.quiet.end", "07:00");
        c.Check("toast suppressed in quiet hours for info", !NotificationHub.ShouldToast("info", night));
        c.Check("error breaks through by default", NotificationHub.ShouldToast("bad", night));
        s.Set("notif.quiet.errors", false);
        c.Check("error suppressed when break-through is off", !NotificationHub.ShouldToast("bad", night));
        c.Check("daytime toast allowed", NotificationHub.ShouldToast("info", noon));
        s.Set("notif.toasts", false);
        c.Check("toast switch off hides all toasts", !NotificationHub.ShouldToast("bad", noon));
        s.Set("notif.toasts", true);

        var shown = new List<bool>();
        void On(Notice n, bool t) => shown.Add(t);
        NotificationHub.Posted += On;
        NotificationHub.Post("quiet one", "info", "check", night);
        NotificationHub.Post("day one", "good", "check", noon);
        NotificationHub.Post("odd kind", "weird", "check", noon);
        NotificationHub.Posted -= On;
        c.Check("quiet notice is recorded but not toasted", shown[0] == false && NotificationHub.History.Any(n => n.Text == "quiet one"));
        c.Check("day notice toasts", shown[1]);
        c.Check("unknown kind becomes info", NotificationHub.History.First(n => n.Text == "odd kind").Kind == "info");
        c.Check("filter by kind", NotificationHub.Filter(new HashSet<string> { "good" }, "", false).All(n => n.Kind == "good"));
        c.Check("filter by text", NotificationHub.Filter(new HashSet<string>(), "QUIET", false).Count == 1);
        NotificationHub.MarkRead(NotificationHub.History[0].Id);
        c.Check("mark one read lowers unread", NotificationHub.Unread == 2);
        c.Check("unread filter", NotificationHub.Filter(new HashSet<string>(), "", true).Count == 2);
        NotificationHub.Init(new Settings(Path.Combine(c.Scratch, "n")));
        // Same folder, new store object: history is read back from disk.
        c.Check("history survives a restart", NotificationHub.History.Count == 3);
        NotificationHub.Clear();
        c.Check("clear empties history", NotificationHub.History.Count == 0);
    }
}
