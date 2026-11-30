using System.Text.Json;

namespace Samples;

/// <summary>Functions used by the Lambda tests. The tests zip this assembly and run it on the real .NET runtime.</summary>
public static class Handlers
{
    private static int _count;

    public static object Echo(JsonElement input) => input;

    public static object Info(JsonElement input) => new
    {
        n = Interlocked.Increment(ref _count),
        pid = Environment.ProcessId,
        runtime = Environment.Version.Major,
        env = Environment.GetEnvironmentVariables().Keys.Cast<string>().ToArray(),
    };

    public static object Throw(JsonElement input) => throw new InvalidOperationException("boom from dotnet");

    public static async Task<string> Sleep(JsonElement input)
    {
        await Task.Delay(input.GetProperty("ms").GetInt32());
        return "slept";
    }
}
