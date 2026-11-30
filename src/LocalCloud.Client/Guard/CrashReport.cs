using System.Text.Json;

namespace LocalCloud.Client.Guard;

/// <summary>A crash report keeps the exception type, a stack and the version. It never keeps messages, data or request bodies.</summary>
public sealed record CrashReport(string At, string Version, string ExceptionType, string Stack, string? Source)
{
    public const int MaxReports = 20;
    public const int MaxStackChars = 8000;

    public static CrashReport From(Exception exception, string version, string source) =>
        new(DateTime.UtcNow.ToString("o"), version, exception.GetType().FullName ?? exception.GetType().Name, Scrub(exception.StackTrace ?? ""), source);

    /// <summary>Strips the person's profile path so a report can be shared.</summary>
    internal static string Scrub(string stack)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 0) stack = stack.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        return stack.Length > MaxStackChars ? stack[..MaxStackChars] : stack;
    }

    /// <summary>Saves the report and returns its path. Never throws.</summary>
    public string? Save(GuardFiles files)
    {
        try
        {
            Directory.CreateDirectory(files.CrashFolder);
            var path = Path.Combine(files.CrashFolder, "crash-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Environment.ProcessId + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(this, new JsonSerializerOptions(GuardFiles.Json) { WriteIndented = true }));
            foreach (var old in Directory.GetFiles(files.CrashFolder, "crash-*.json").OrderBy(f => f, StringComparer.Ordinal).SkipLast(MaxReports)) GuardFiles.Delete(old);
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static string? Latest(GuardFiles files) =>
        Directory.Exists(files.CrashFolder) ? Directory.GetFiles(files.CrashFolder, "crash-*.json").OrderBy(f => f, StringComparer.Ordinal).LastOrDefault() : null;
}
