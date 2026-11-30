namespace LocalCloud.Desktop.Shell;

/// <summary>Command-line switches that checks and probes use: <c>--open-page &lt;id&gt;</c> and <c>--engine-data &lt;folder&gt;</c> and <c>--profile &lt;folder&gt;</c>.</summary>
public static class LaunchOptions
{
    public static string? OpenPage { get; private set; }
    public static string? EngineData { get; private set; }
    public static bool ProbeDock { get; private set; }
    /// <summary>A profile folder chosen on the command line. When set nothing reads or writes the real per-user folder.</summary>
    public static string? Profile { get; private set; }

    public static void Parse(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--open-page" && i + 1 < args.Length) OpenPage = args[++i];
            else if (args[i] == "--engine-data" && i + 1 < args.Length) EngineData = System.IO.Path.GetFullPath(args[++i]);
            else if (args[i] == "--probe-dock") ProbeDock = true;
            else if (args[i] == "--profile" && i + 1 < args.Length) Profile = System.IO.Path.GetFullPath(args[++i]);
        }
    }
}
