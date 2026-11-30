namespace LocalCloud.Desktop.Shell;

/// <summary>Command-line switches that checks and probes use: <c>--open-page &lt;id&gt;</c> and <c>--engine-data &lt;folder&gt;</c>.</summary>
public static class LaunchOptions
{
    public static string? OpenPage { get; private set; }
    public static string? EngineData { get; private set; }
    public static bool ProbeDock { get; private set; }

    public static void Parse(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--open-page" && i + 1 < args.Length) OpenPage = args[++i];
            else if (args[i] == "--engine-data" && i + 1 < args.Length) EngineData = System.IO.Path.GetFullPath(args[++i]);
            else if (args[i] == "--probe-dock") ProbeDock = true;
        }
    }
}
