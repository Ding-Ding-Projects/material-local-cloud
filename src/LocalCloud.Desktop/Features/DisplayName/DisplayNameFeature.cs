using System.Windows;
using LocalCloud.Desktop.Pages;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.Features;

/// <summary>
/// The name the person sees in the title bar and wherever the app introduces itself. It changes the display name and nothing else:
/// the data folder, package id and update feed stay derived from the shipped name, and diagnostics still send the shipped name.
/// </summary>
public static class AppIdentity
{
    public const string ShippedName = "Material Local Cloud";
    public const int MaxNameLength = 80;

    /// <summary>What diagnostics and crash reports carry, whatever the person chose to see.</summary>
    public const string DiagnosticsName = ShippedName;

    public static bool TryNormalizeName(string? text, out string name, out string error)
    {
        name = "";
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxNameLength) { error = "length"; return false; }
        if (trimmed.Any(char.IsControl)) { error = "control"; return false; }
        name = trimmed; error = "";
        return true;
    }

    public static string NameOrShipped(string? text) => TryNormalizeName(text, out var name, out _) ? name : ShippedName;
    public static bool IsRename(string current, string next) => !string.Equals(current, next, StringComparison.Ordinal);
}

[FeatureAttach(55)]
public static class DisplayNameFeature
{
    public const string Key = "displayName";

    public static string Current(Settings s) => AppIdentity.NameOrShipped(s.GetString(Key, AppIdentity.ShippedName));

    public static void Attach(PageContext context)
    {
        var s = context.Settings;
        Apply(s);
        s.Changed += key => { if (key is Key or "*") Application.Current?.Dispatcher.BeginInvoke(() => Apply(s)); };
        PaletteRegistry.AddSetting(context, "displayName", "name.page", "display-name");
        PaletteRegistry.Add("cmd.name.reset", "name.reset", "palette.group.command", 0xf053, () => Reset(s));
    }

    /// <summary>Shows the chosen name in the title bar text and the window title. Returns the name shown.</summary>
    public static string Apply(Settings s)
    {
        var name = Current(s);
        Loc.Register(new Dictionary<string, Str> { ["app.name"] = new(name, name) });
        if (FeatureRuntime.Window is { } w) w.Title = name;
        return name;
    }

    /// <summary>Renames. Returns the history summary when the name really changed, or null (error set) when refused or unchanged. One revision per mutation.</summary>
    public static string? Rename(Settings s, string? input, out string error)
    {
        if (!AppIdentity.TryNormalizeName(input, out var name, out error)) return null;
        if (!AppIdentity.IsRename(Current(s), name)) return null;
        s.Set(Key, name);
        Apply(s);
        var summary = name == AppIdentity.ShippedName ? "display name reset to the shipped name" : "display name set to " + name;
        HistoryFeature.Store?.RecordSettled("display-name", summary);
        Loc.Configure(Loc.Language, Loc.FunnyLevel, Loc.Emoji); // redraw the shell so the title bar picks it up at once
        return summary;
    }

    public static void Reset(Settings s) => Rename(s, AppIdentity.ShippedName, out _);
}
