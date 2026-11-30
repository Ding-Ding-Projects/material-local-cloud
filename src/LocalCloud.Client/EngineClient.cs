using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace LocalCloud.Client;

public sealed class EngineException(string code, string message, int status) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;
}

/// <summary>Signed calls to the local engine. It refuses every address that is not loopback.</summary>
public sealed class EngineClient : IDisposable
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(5) };
    private readonly EngineConnection _connection;

    public EngineClient(EngineConnection connection)
    {
        if (!EngineConnection.IsLocal(connection.Endpoint)) throw new ArgumentException("The engine address must be local.", nameof(connection));
        _connection = connection;
    }

    public EngineConnection Connection => _connection;

    /// <summary>A JSON protocol call, such as dynamodb with target DynamoDB_20120810.ListTables.</summary>
    public async Task<JsonObject> JsonAsync(string service, string target, JsonObject? body = null, string version = "1.0", CancellationToken cancel = default)
    {
        var content = Encoding.UTF8.GetBytes((body ?? new JsonObject()).ToJsonString());
        var headers = new Dictionary<string, string> { ["x-amz-target"] = target, ["content-type"] = "application/x-amz-json-" + version };
        using var response = await SendAsync(service, HttpMethod.Post, "/", "", content, headers, cancel);
        var text = await response.Content.ReadAsStringAsync(cancel);
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text) as JsonObject ?? new JsonObject();
    }

    /// <summary>A Query protocol call; returns the result element without its namespace.</summary>
    public async Task<XElement> QueryAsync(string service, string action, string version, IEnumerable<KeyValuePair<string, string>>? parameters = null, CancellationToken cancel = default)
    {
        var all = new List<KeyValuePair<string, string>> { new("Action", action), new("Version", version) };
        all.AddRange(parameters ?? []);
        var content = Encoding.UTF8.GetBytes(string.Join('&', all.Select(p => Encode(p.Key) + "=" + Encode(p.Value))));
        using var response = await SendAsync(service, HttpMethod.Post, "/", "", content, new() { ["content-type"] = "application/x-www-form-urlencoded; charset=utf-8" }, cancel);
        return Plain(XElement.Parse(await response.Content.ReadAsStringAsync(cancel)));
    }

    /// <summary>A REST call. The path must already be encoded. Dispose the response after reading it.</summary>
    public Task<HttpResponseMessage> RestAsync(string service, HttpMethod method, string path, string query = "", byte[]? body = null, Dictionary<string, string>? headers = null, CancellationToken cancel = default) =>
        SendAsync(service, method, path, query, body ?? [], headers ?? new(), cancel);

    public async Task<T?> ControlAsync<T>(string path, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _connection.Endpoint + "/_mlc" + path);
        request.Headers.Add("X-Mlc-Token", _connection.ControlToken);
        using var response = await _http.SendAsync(request, cancel);
        response.EnsureSuccessStatusCode();
        return JsonSerializer.Deserialize<T>(await response.Content.ReadAsStringAsync(cancel), JsonSerializerOptions.Web);
    }

    private async Task<HttpResponseMessage> SendAsync(string service, HttpMethod method, string path, string query, byte[] body, Dictionary<string, string> headers, CancellationToken cancel)
    {
        var now = DateTime.UtcNow;
        var amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var date = amzDate[..8];
        var hash = Hex(SHA256.HashData(body));
        var uri = new Uri(_connection.Endpoint);
        var signed = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["host"] = uri.Authority, ["x-amz-date"] = amzDate, ["x-amz-content-sha256"] = hash };
        foreach (var (k, v) in headers) signed[k.ToLowerInvariant()] = v.Trim();
        var names = string.Join(';', signed.Keys);
        // S3 signs the path as sent; every other service signs an encoded copy of it.
        var canonicalPath = service == "s3" ? path : string.Join('/', path.Split('/').Select(Encode));
        var canonicalQuery = string.Join('&', query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Contains('=') ? p : p + "=").Order(StringComparer.Ordinal));
        var canonical = string.Join('\n', method.Method, canonicalPath, canonicalQuery, string.Concat(signed.Select(h => h.Key + ":" + h.Value + "\n")), names, hash);
        var scope = $"{date}/{_connection.Region}/{service}/aws4_request";
        var toSign = string.Join('\n', "AWS4-HMAC-SHA256", amzDate, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var key = HMACSHA256.HashData(Encoding.UTF8.GetBytes("AWS4" + _connection.SecretAccessKey), Encoding.UTF8.GetBytes(date));
        foreach (var part in new[] { _connection.Region, service, "aws4_request" }) key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        var signature = Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));

        // The path is already encoded, so it must not be normalised again.
        var target = new Uri(_connection.Endpoint + path + (query.Length == 0 ? "" : "?" + query), new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        using var request = new HttpRequestMessage(method, target);
        if (body.Length > 0 || method == HttpMethod.Post || method == HttpMethod.Put) request.Content = new ByteArrayContent(body);
        foreach (var (k, v) in signed)
        {
            if (k is "host" or "content-length") continue;
            if (!request.Headers.TryAddWithoutValidation(k, v)) request.Content?.Headers.TryAddWithoutValidation(k, v);
        }
        request.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential={_connection.AccessKeyId}/{scope}, SignedHeaders={names}, Signature={signature}");
        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        if ((int)response.StatusCode < 400) return response;
        using (response) throw await ErrorAsync(response, cancel);
    }

    private static async Task<EngineException> ErrorAsync(HttpResponseMessage response, CancellationToken cancel)
    {
        var status = (int)response.StatusCode;
        var text = await response.Content.ReadAsStringAsync(cancel);
        try
        {
            if (text.StartsWith('{'))
            {
                var json = JsonNode.Parse(text)!.AsObject();
                var type = json["__type"]?.GetValue<string>() ?? response.Headers.GetValues("x-amzn-ErrorType").FirstOrDefault() ?? "Error";
                return new EngineException(type[(type.LastIndexOf('#') + 1)..], (json["message"] ?? json["Message"])?.GetValue<string>() ?? type, status);
            }
            var xml = Plain(XElement.Parse(text));
            var error = xml.Name.LocalName == "Error" ? xml : xml.Element("Error");
            if (error is not null) return new EngineException(error.Element("Code")?.Value ?? "Error", error.Element("Message")?.Value ?? "", status);
        }
        catch (Exception e) when (e is JsonException or System.Xml.XmlException or InvalidOperationException) { }
        return new EngineException(response.ReasonPhrase ?? "Error", $"The engine answered {status}.", status);
    }

    private static XElement Plain(XElement element)
    {
        foreach (var e in element.DescendantsAndSelf()) e.Name = e.Name.LocalName;
        return element;
    }

    public static string Encode(string text)
    {
        var builder = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(text))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~') builder.Append(c);
            else builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return builder.ToString();
    }

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
    public void Dispose() => _http.Dispose();
}
