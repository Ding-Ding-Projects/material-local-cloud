namespace LocalCloud.Desktop.Features;

/// <summary>Where feature data files live: the profile folder the settings store opened.</summary>
public static class FeaturePaths
{
    public static string? Override { get; set; }
    public static string DataDirectory => Override ?? FeatureRuntime.Settings?.Folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaterialLocalCloud", "desktop");
}
