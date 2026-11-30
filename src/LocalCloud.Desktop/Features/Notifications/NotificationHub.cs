using System.Text.Json;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

public sealed record Notice(long Id, DateTime At, string Kind, string Source, string Text, bool Read);

/// <summary>Quiet hours: a daily window that may cross midnight. Pure, so it can be checked without a clock.</summary>
public static class QuietHours
{
    public static bool TryParse(string text, out int minutes)
    {
        minutes = 0;
        var parts = text.Trim().Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m)) return false;
        if (h is < 0 or > 23 || m is < 0 or > 59) return false;
        minutes = h * 60 + m;
        return true;
    }

    public static bool IsQuiet(DateTime now, int startMinute, int endMinute)
    {
        if (startMinute == endMinute) return false;
        var t = now.Hour * 60 + now.Minute;
        return startMinute < endMinute ? t >= startMinute && t < endMinute : t >= startMinute || t < endMinute;
    }
}

/// <summary>
/// The notification centre's store. Every notice is recorded and kept across restarts; whether a toast also appears
/// depends on the toast switch and quiet hours. Errors can always break through quiet hours when the person allows it.
/// </summary>
public static class NotificationHub
{
    public static readonly string[] Kinds = ["info", "good", "warn", "bad"];
    private static readonly List<Notice> Items = [];
    private static Settings? _settings;
    private static long _next = 1;
    public static event Action<Notice, bool>? Posted;   // notice, showAsToast
    public static event Action? Changed;
    public static IReadOnlyList<Notice> History => Items;
    public static int Unread => Items.Count(n => !n.Read);
    private static string File => _settings is null ? "" : Path.Combine(_settings.Folder, "notifications.json");

    public static void Init(Settings settings)
    {
        if (ReferenceEquals(_settings, settings)) return;
        _settings = settings;
        Items.Clear();
        try
        {
            if (System.IO.File.Exists(File))
                foreach (var n in JsonSerializer.Deserialize<List<Notice>>(System.IO.File.ReadAllText(File)) ?? []) Items.Add(n);
        }
        catch (Exception e) when (e is IOException or JsonException) { Items.Clear(); }
        _next = Items.Count == 0 ? 1 : Items.Max(n => n.Id) + 1;
    }

    public static bool ToastsOn => _settings?.GetBool("notif.toasts", true) ?? true;
    public static int Seconds => Math.Clamp(_settings?.GetInt("notif.seconds", 6) ?? 6, 2, 60);
    public static int Capacity => Math.Clamp(_settings?.GetInt("notif.capacity", 300) ?? 300, 20, 2000);

    public static bool InQuietHours(DateTime now)
    {
        if (_settings is null || !_settings.GetBool("notif.quiet.on", false)) return false;
        return QuietHours.TryParse(_settings.GetString("notif.quiet.start", "22:00"), out var s) && QuietHours.TryParse(_settings.GetString("notif.quiet.end", "07:00"), out var e) && QuietHours.IsQuiet(now, s, e);
    }

    /// <summary>True when a toast should appear for this kind right now.</summary>
    public static bool ShouldToast(string kind, DateTime now)
    {
        if (!ToastsOn) return false;
        if (_settings is not null && !AdhdModes.ToastAllowed(AdhdModes.Resolve(_settings), kind)) return false;
        if (_settings is not null && !AdhdModes.ToastAllowed(AdhdModes.Resolve(_settings), kind)) return false;
        if (!InQuietHours(now)) return true;
        return kind == "bad" && (_settings?.GetBool("notif.quiet.errors", true) ?? true);
    }

    public static Notice Post(string text, string kind = "info", string source = "app", DateTime? now = null)
    {
        var at = now ?? DateTime.Now;
        if (Array.IndexOf(Kinds, kind) < 0) kind = "info";
        var notice = new Notice(_next++, at, kind, source, text, false);
        Items.Insert(0, notice);
        while (Items.Count > Capacity) Items.RemoveAt(Items.Count - 1);
        Save();
        Posted?.Invoke(notice, ShouldToast(kind, at));
        Changed?.Invoke();
        return notice;
    }

    public static void MarkRead(long? id = null)
    {
        for (var i = 0; i < Items.Count; i++) if (id is null || Items[i].Id == id) Items[i] = Items[i] with { Read = true };
        Save(); Changed?.Invoke();
    }

    public static void Remove(long id) { Items.RemoveAll(n => n.Id == id); Save(); Changed?.Invoke(); }
    public static void Clear() { Items.Clear(); Save(); Changed?.Invoke(); }

    /// <summary>History filtered by kind (empty means all), text and unread-only.</summary>
    public static IReadOnlyList<Notice> Filter(IReadOnlySet<string> kinds, string text, bool unreadOnly) =>
        Items.Where(n => (kinds.Count == 0 || kinds.Contains(n.Kind)) && (!unreadOnly || !n.Read) &&
            (text.Length == 0 || n.Text.Contains(text, StringComparison.OrdinalIgnoreCase) || n.Source.Contains(text, StringComparison.OrdinalIgnoreCase))).ToList();

    private static void Save()
    {
        if (_settings is null) return;
        try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(Items)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
