using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LocalCloud.Desktop.Features;

public sealed record OllamaModel(string Name, long Size, string Modified, string Family, string Parameters, string Quantization);
public sealed record OllamaRunning(string Name, long Size, long SizeVram, string Expires);
public sealed record PullProgress(string Status, long Completed, long Total, bool Done)
{
    public double Fraction => Total > 0 ? Math.Clamp(Completed / (double)Total, 0, 1) : 0;
}

/// <summary>A client for the Ollama server on this computer only. Any non-loopback address is refused before a connection is made.</summary>
public sealed class OllamaClient : IDisposable
{
    public const int DefaultPort = 11434;
    private readonly HttpClient _http;
    public Uri BaseAddress { get; }

    public OllamaClient(int port = DefaultPort, HttpMessageHandler? handler = null)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        BaseAddress = new Uri("http://127.0.0.1:" + port + "/");
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { BaseAddress = BaseAddress, Timeout = Timeout.InfiniteTimeSpan };
    }

    public static bool IsLoopback(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip));

    /// <summary>Builds a client from a user-typed address. Only a loopback host is accepted; the result is always http on that port.</summary>
    public static OllamaClient FromAddress(string address)
    {
        var text = address.Trim(); if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp || !IsLoopback(uri.Host)) throw new ArgumentException("Only an address on this computer (127.0.0.1, localhost or ::1) is allowed.");
        return new OllamaClient(uri.IsDefaultPort ? DefaultPort : uri.Port);
    }

    private async Task<JsonNode> Get(string path, CancellationToken ct)
    {
        using var r = await _http.GetAsync(path, ct); r.EnsureSuccessStatusCode();
        return JsonNode.Parse(await r.Content.ReadAsStringAsync(ct))!;
    }

    private async Task<JsonNode?> Post(string path, JsonNode body, CancellationToken ct)
    {
        using var r = await _http.PostAsync(path, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException(await ErrorText(r, ct));
        var text = await r.Content.ReadAsStringAsync(ct); return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    private static async Task<string> ErrorText(HttpResponseMessage r, CancellationToken ct)
    {
        try { var n = JsonNode.Parse(await r.Content.ReadAsStringAsync(ct)); return n?["error"]?.GetValue<string>() ?? r.ReasonPhrase ?? r.StatusCode.ToString(); } catch (Exception e) when (e is JsonException or FormatException) { return r.ReasonPhrase ?? r.StatusCode.ToString(); }
    }

    public async Task<string> VersionAsync(CancellationToken ct = default) => (await Get("api/version", ct))["version"]?.GetValue<string>() ?? "";

    public async Task<IReadOnlyList<OllamaModel>> ModelsAsync(CancellationToken ct = default)
    {
        var tags = await Get("api/tags", ct);
        return (tags["models"] as JsonArray ?? []).Select(m => new OllamaModel(m!["name"]?.GetValue<string>() ?? "", m["size"]?.GetValue<long>() ?? 0, m["modified_at"]?.GetValue<string>() ?? "", m["details"]?["family"]?.GetValue<string>() ?? "", m["details"]?["parameter_size"]?.GetValue<string>() ?? "", m["details"]?["quantization_level"]?.GetValue<string>() ?? "")).ToList();
    }

    public async Task<IReadOnlyList<OllamaRunning>> RunningAsync(CancellationToken ct = default)
    {
        var ps = await Get("api/ps", ct);
        return (ps["models"] as JsonArray ?? []).Select(m => new OllamaRunning(m!["name"]?.GetValue<string>() ?? "", m["size"]?.GetValue<long>() ?? 0, m["size_vram"]?.GetValue<long>() ?? 0, m["expires_at"]?.GetValue<string>() ?? "")).ToList();
    }

    public async Task<string> ShowAsync(string model, CancellationToken ct = default) => (await Post("api/show", new JsonObject { ["model"] = model }, ct))?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "";
    public Task DeleteAsync(string model, CancellationToken ct = default) => SendDelete(model, ct);
    public Task CopyAsync(string source, string destination, CancellationToken ct = default) => Post("api/copy", new JsonObject { ["source"] = source, ["destination"] = destination }, ct);
    public Task UnloadAsync(string model, CancellationToken ct = default) => Post("api/generate", new JsonObject { ["model"] = model, ["keep_alive"] = 0 }, ct);

    private async Task SendDelete(string model, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, "api/delete") { Content = new StringContent(new JsonObject { ["model"] = model }.ToJsonString(), Encoding.UTF8, "application/json") };
        using var r = await _http.SendAsync(req, ct); if (!r.IsSuccessStatusCode) throw new HttpRequestException(await ErrorText(r, ct));
    }

    /// <summary>Parses newline-delimited JSON objects as they arrive. A line that is not valid JSON ends the stream with an error.</summary>
    public static async IAsyncEnumerable<JsonObject> Lines(Stream stream, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0) continue;
            if (line.Length > 4 * 1024 * 1024) throw new InvalidDataException("A response line is too long.");
            JsonObject? obj; try { obj = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { throw new InvalidDataException("The server sent a line that is not JSON."); }
            if (obj is null) throw new InvalidDataException("The server sent a line that is not an object.");
            yield return obj;
        }
    }

    private async IAsyncEnumerable<JsonObject> Stream(string path, JsonNode body, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var r = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException(await ErrorText(r, ct));
        await foreach (var o in Lines(await r.Content.ReadAsStreamAsync(ct), ct))
        {
            if (o["error"] is { } e) throw new HttpRequestException(e.ToString());
            yield return o;
        }
    }

    public static PullProgress ToProgress(JsonObject o) => new(o["status"]?.GetValue<string>() ?? "", o["completed"]?.GetValue<long>() ?? 0, o["total"]?.GetValue<long>() ?? 0, (o["status"]?.GetValue<string>() ?? "") == "success");

    public async IAsyncEnumerable<PullProgress> PullAsync(string model, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        if (!IsValidModelName(model)) throw new ArgumentException("Not a valid model name.", nameof(model));
        await foreach (var o in Stream("api/pull", new JsonObject { ["model"] = model, ["stream"] = true }, ct)) yield return ToProgress(o);
    }

    /// <summary>Streams a chat reply for one prompt; each item is the next piece of text.</summary>
    public async IAsyncEnumerable<string> ChatAsync(string model, string prompt, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var body = new JsonObject { ["model"] = model, ["stream"] = true, ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt }) };
        await foreach (var o in Stream("api/chat", body, ct)) { var piece = o["message"]?["content"]?.GetValue<string>(); if (!string.IsNullOrEmpty(piece)) yield return piece; }
    }

    public static bool IsValidModelName(string name) => name.Length is > 0 and <= 200 && System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z0-9][A-Za-z0-9._\-/:@]*$");

    public static string FormatSize(long bytes) => bytes switch { < 1024 => bytes + " B", < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB", < 1024L * 1024 * 1024 => (bytes / 1048576.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB", _ => (bytes / 1073741824.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + " GB" };

    public void Dispose() => _http.Dispose();
}
