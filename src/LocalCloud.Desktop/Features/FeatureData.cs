using System.IO;

namespace LocalCloud.Desktop.Features;

/// <summary>Where the feature stores keep their own files. The folder can be redirected for tests.</summary>
internal static class UserSettings
{
    private static string? _override;
    public static string DataDirectory
    {
        get
        {
            var dir = _override ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MaterialLocalCloud", "features");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
    public static void Redirect(string? folder) => _override = folder;
}
