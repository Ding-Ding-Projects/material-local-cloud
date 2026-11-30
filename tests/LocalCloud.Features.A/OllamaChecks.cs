using System.Net;
using System.Net.Http;
using System.Text;
using LocalCloud.Desktop.Features;

namespace LocalCloud.Features.A;

internal static class OllamaChecks
{
    private sealed class Fake : HttpMessageHandler
    {
        public readonly List<(string Method, string Path, string Body)> Calls = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content is null ? "" : await r.Content.ReadAsStringAsync(ct); var path = r.RequestUri!.AbsolutePath; Calls.Add((r.Method.Method, path, body));
            string Json(string s, HttpStatusCode c = HttpStatusCode.OK) => "";
            HttpResponseMessage Ok(string s) => new(HttpStatusCode.OK) { Content = new StringContent(s, Encoding.UTF8, "application/json") };
            return path switch
            {
                "/api/version" => Ok("{\"version\":\"0.5.1\"}"),
                "/api/tags" => Ok("{\"models\":[{\"name\":\"llama3.2:latest\",\"size\":2019393189,\"modified_at\":\"2026-11-01T00:00:00Z\",\"details\":{\"family\":\"llama\",\"parameter_size\":\"3.2B\",\"quantization_level\":\"Q4_K_M\"}}]}"),
                "/api/ps" => Ok("{\"models\":[{\"name\":\"llama3.2:latest\",\"size\":3000,\"size_vram\":2000,\"expires_at\":\"x\"}]}"),
                "/api/show" => Ok("{\"license\":\"x\"}"),
                "/api/delete" => body.Contains("missing") ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"model 'missing' not found\"}") } : new HttpResponseMessage(HttpStatusCode.OK),
                "/api/pull" => Ok("{\"status\":\"pulling manifest\"}\n{\"status\":\"downloading\",\"completed\":50,\"total\":100}\n\n{\"status\":\"success\"}\n"),
                "/api/chat" => Ok("{\"message\":{\"content\":\"Hel\"}}\n{\"message\":{\"content\":\"lo\"}}\n{\"done\":true}\n"),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{\"error\":\"nope\"}") },
            };
        }
    }

    public static async Task Run(Action<string, bool> check)
    {
        check("ollama: loopback only", OllamaClient.IsLoopback("127.0.0.1") && OllamaClient.IsLoopback("localhost") && OllamaClient.IsLoopback("[::1]") && !OllamaClient.IsLoopback("192.168.1.5") && !OllamaClient.IsLoopback("example.com") && !OllamaClient.IsLoopback("0.0.0.0"));
        check("ollama: user address parsing refuses remote hosts and other schemes", Throws(() => OllamaClient.FromAddress("192.168.1.5:11434")) && Throws(() => OllamaClient.FromAddress("https://localhost")) && Throws(() => OllamaClient.FromAddress("http://evil.test@127.0.0.2.evil.test")) && OllamaClient.FromAddress("localhost:9999").BaseAddress.Port == 9999 && OllamaClient.FromAddress("127.0.0.1").BaseAddress.Port == 11434);
        check("ollama: model name validation", OllamaClient.IsValidModelName("llama3.2:latest") && OllamaClient.IsValidModelName("lib/model@sha256:abc") && !OllamaClient.IsValidModelName("") && !OllamaClient.IsValidModelName("a b") && !OllamaClient.IsValidModelName("-x") && !OllamaClient.IsValidModelName("a;b"));
        var fake = new Fake(); using var c = new OllamaClient(11434, fake);
        check("ollama: version", await c.VersionAsync() == "0.5.1");
        var m = (await c.ModelsAsync()).Single();
        check("ollama: model list parsed", m is { Name: "llama3.2:latest", Parameters: "3.2B", Quantization: "Q4_K_M" } && m.Size == 2019393189);
        check("ollama: running list", (await c.RunningAsync()).Single().SizeVram == 2000);
        check("ollama: show posts the model", (await c.ShowAsync("llama3.2")).Contains("license") && fake.Calls.Last().Body.Contains("llama3.2"));
        var progress = new List<PullProgress>(); await foreach (var p in c.PullAsync("llama3.2")) progress.Add(p);
        check("ollama: pull streams progress to success", progress.Count == 3 && progress[1].Fraction == 0.5 && progress[2].Done);
        check("ollama: invalid pull name refused before any request", await ThrowsAsync(async () => { await foreach (var _ in c.PullAsync("bad name;")) { } }));
        var reply = new StringBuilder(); await foreach (var piece in c.ChatAsync("llama3.2", "hi")) reply.Append(piece);
        check("ollama: chat streams pieces", reply.ToString() == "Hello");
        check("ollama: server error text is surfaced", await ThrowsAsync(() => c.DeleteAsync("missing")) );
        try { await c.DeleteAsync("missing"); } catch (HttpRequestException e) { check("ollama: error message comes from the server", e.Message.Contains("not found")); }
        await c.DeleteAsync("llama3.2"); check("ollama: delete sends DELETE", fake.Calls.Last().Method == "DELETE");
        var bad = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1}\nnot json\n"));
        check("ollama: a malformed stream line is an error", await ThrowsAsync(async () => { await foreach (var _ in OllamaClient.Lines(bad)) { } }));
        check("ollama: size formatting", OllamaClient.FormatSize(512) == "512 B" && OllamaClient.FormatSize(2019393189) == "1.88 GB");
        // a real loopback server through the real HTTP stack, and no redirects followed
        var port = FreePort(); using var listener = new HttpListener(); listener.Prefixes.Add($"http://127.0.0.1:{port}/"); listener.Start();
        _ = Task.Run(async () => { var ctx = await listener.GetContextAsync(); ctx.Response.StatusCode = 302; ctx.Response.Headers["Location"] = "http://example.invalid/"; ctx.Response.Close(); });
        using var real = new OllamaClient(port);
        check("ollama: redirects are not followed", await ThrowsAsync(() => real.VersionAsync()));
    }

    private static int FreePort() { var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
    private static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
    private static async Task<bool> ThrowsAsync(Func<Task> a) { try { await a(); return false; } catch { return true; } }
}
