using System.Net;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using Amazon.SecurityToken;
using Amazon.SecurityToken.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>The engine must never talk to anything outside this computer.</summary>
public sealed partial class IsolationTests
{
    /// <summary>The only engine files that may open a connection. Each must check that its target is local.</summary>
    private static readonly string[] Allowed = [];

    [GeneratedRegex(@"\b(HttpClient|HttpWebRequest|WebRequest|TcpClient|UdpClient|ClientWebSocket|SocketsHttpHandler|Dns\.|new\s+Socket|SmtpClient)\b|AWSSDK|using\s+Amazon\.")]
    private static partial Regex Outbound();

    private static string Root()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "global.json"))) folder = Path.GetDirectoryName(folder)!;
        return folder;
    }

    public static IReadOnlyList<string> Violations(string root) => Directory.EnumerateDirectories(Path.Combine(root, "src"))
        .Where(d => Path.GetFileName(d) is var n && (n is "LocalCloud.Core" or "LocalCloud.Host" || n.StartsWith("LocalCloud.Services.", StringComparison.Ordinal)))
        .SelectMany(d => Directory.EnumerateFiles(d, "*.cs*", SearchOption.AllDirectories))
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
        .Where(f => !Allowed.Contains(Path.GetRelativePath(root, f).Replace('\\', '/')) && Outbound().IsMatch(File.ReadAllText(f)))
        .ToList();

    [Fact]
    public void Engine_source_has_no_outbound_client() => Assert.Empty(Violations(Root()));

    [Fact]
    public async Task A_running_engine_listens_only_on_loopback()
    {
        await using var engine = await EngineFixture.StartAsync();
        var sts = new AmazonSecurityTokenServiceClient(engine.Root, engine.Configure(new AmazonSecurityTokenServiceConfig()));
        await sts.GetCallerIdentityAsync(new GetCallerIdentityRequest());
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(l => l.Port == engine.Engine.Port).ToList();
        Assert.NotEmpty(listeners);
        Assert.All(listeners, l => Assert.True(IPAddress.IsLoopback(l.Address), l.ToString()));
    }
}
