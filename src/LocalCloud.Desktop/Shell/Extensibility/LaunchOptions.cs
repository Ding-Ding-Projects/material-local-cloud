namespace LocalCloud.Desktop.Shell;

/// <summary>Command-line switches that checks and probes use: <c>--open-page &lt;id&gt;</c> and <c>--engine-data &lt;folder&gt;</c> and <c>--profile &lt;folder&gt;</c>.</summary>
public static class LaunchOptions
{
    public static string? OpenPage { get; private set; }
    public static string? EngineData { get; private set; }
    public static bool ProbeDock { get; private set; }
    /// <summary>Probe filters: <c>--pages</c>, <c>--langs</c>, <c>--themes</c>, <c>--sizes</c> (WxH) and <c>--stages</c> take comma lists; empty means all.</summary>
    public static IReadOnlyList<string> Pages { get; private set; } = [];
    public static IReadOnlyList<string> Langs { get; private set; } = [];
    public static IReadOnlyList<string> Themes { get; private set; } = [];
    public static IReadOnlyList<string> Sizes { get; private set; } = [];
    public static IReadOnlyList<string> Stages { get; private set; } = [];
    /// <summary><c>--probe-seed</c>: the probe runs a real engine on its own port and data folder and fills it with sample data first.</summary>
    /// <summary><c>--session-check &lt;write|verify&gt; &lt;result file&gt;</c>: the end-to-end session survival check.</summary>
    public static string? SessionPhase { get; private set; }
    public static string? SessionFile { get; private set; }
    /// <summary><c>--no-motion</c>: the probe draws pages with entrance motion off, so a capture shows the settled layout.</summary>
    public static bool NoMotion { get; private set; }
    public static bool ProbeSeed { get; private set; }
    private static string[] List(string v) => v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>A profile folder chosen on the command line. When set nothing reads or writes the real per-user folder.</summary>
    public static string? Profile { get; private set; }

    public static void Parse(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--open-page" && i + 1 < args.Length) OpenPage = args[++i];
            else if (args[i] == "--engine-data" && i + 1 < args.Length) EngineData = System.IO.Path.GetFullPath(args[++i]);
            else if (args[i] == "--probe-dock") ProbeDock = true;
            else if (args[i] == "--session-check" && i + 2 < args.Length) { SessionPhase = args[++i]; SessionFile = System.IO.Path.GetFullPath(args[++i]); }
            else if (args[i] == "--no-motion") NoMotion = true;
            else if (args[i] == "--probe-seed") ProbeSeed = true;
            else if (args[i] == "--pages" && i + 1 < args.Length) Pages = List(args[++i]);
            else if (args[i] == "--langs" && i + 1 < args.Length) Langs = List(args[++i]);
            else if (args[i] == "--themes" && i + 1 < args.Length) Themes = List(args[++i]);
            else if (args[i] == "--sizes" && i + 1 < args.Length) Sizes = List(args[++i]);
            else if (args[i] == "--stages" && i + 1 < args.Length) Stages = List(args[++i]);
            else if (args[i] == "--profile" && i + 1 < args.Length) Profile = System.IO.Path.GetFullPath(args[++i]);
        }
    }
}
