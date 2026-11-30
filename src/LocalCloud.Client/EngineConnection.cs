using System.Net;
using System.Text.Json;

namespace LocalCloud.Client;

/// <summary>How to reach the running engine. Written by the engine, readable by the current user only.</summary>
public sealed record EngineConnection(string Endpoint, string Region, string Account, string AccessKeyId, string SecretAccessKey, string ControlToken, int Pid)
{
    public static string DefaultDataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaterialLocalCloud", "engine");

    public static EngineConnection? Load(string dataFolder)
    {
        try
        {
            var connection = JsonSerializer.Deserialize<EngineConnection>(File.ReadAllText(Path.Combine(dataFolder, "connection.json")), JsonSerializerOptions.Web);
            return connection is not null && IsLocal(connection.Endpoint) ? connection : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Only loopback addresses are ever called.</summary>
    public static bool IsLocal(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == "http" &&
        (uri.Host == "localhost" || IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));
}
