using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;

namespace LocalCloud.Core;

/// <summary>
/// Calls another service inside the engine as a given principal. The call goes through the same
/// authorization, validation and error handling as a network request, but never leaves the process.
/// </summary>
public sealed class InProcessCaller(EngineServices engine, IReadOnlyCollection<IAwsService> services)
{
    public sealed record RestResponse(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body)
    {
        public string Text => Encoding.UTF8.GetString(Body);
    }

    public bool Has(string service) => services.Any(s => s.Name == service);

    private static void Begin(CancellationToken cancel) => cancel.ThrowIfCancellationRequested();

    private IAwsService Find(string name) =>
        services.FirstOrDefault(s => s.Name == name) ?? throw new AwsException("NotImplemented", $"The service {name} is not built in Material Local Cloud.", 501);

    private AwsContext Make(IAwsService service, Principal principal, string region, WireProtocol protocol, string operation, DefaultHttpContext http, CancellationToken cancel,
        byte[]? body = null, JsonObject? json = null, QueryParameters? query = null)
    {
        http.RequestAborted = cancel;
        http.Response.Body = new MemoryStream();
        http.Request.Host = new HostString("127.0.0.1", engine.Options.Port);
        var account = principal.IsAnonymous || principal.AccountId.Length == 0 ? engine.Options.DefaultAccount : principal.AccountId;
        body ??= [];
        return new AwsContext
        {
            Http = http, Engine = engine, Service = service, Protocol = protocol, RequestId = Guid.NewGuid().ToString(), Principal = principal,
            AccountId = account, Region = region, Operation = operation, TargetPrefix = service.Targets.FirstOrDefault() ?? "",
            Body = body, Json = json ?? new JsonObject(), Query = query ?? new QueryParameters(), BodyStream = new MemoryStream(body),
        };
    }

    /// <summary>A JSON protocol call: the operation is the X-Amz-Target member after the prefix.</summary>
    public async Task<JsonObject> CallJsonAsync(Principal principal, string region, string service, string operation, JsonObject? body = null, CancellationToken cancel = default)
    {
        Begin(cancel);
        var target = Find(service);
        if (!target.Protocols.Contains(WireProtocol.Json)) throw new AwsException("NotImplemented", $"The service {service} does not answer the JSON protocol.", 501);
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.ContentType = "application/x-amz-json-1.1";
        http.Request.Headers["X-Amz-Target"] = (target.Targets.FirstOrDefault() ?? service) + "." + operation;
        var json = JsonNode.Parse((body ?? new JsonObject()).ToJsonString()) as JsonObject ?? new JsonObject();
        await target.HandleAsync(Make(target, principal, region, WireProtocol.Json, operation, http, cancel, Encoding.UTF8.GetBytes(json.ToJsonString()), json));
        var text = Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray());
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text) as JsonObject ?? new JsonObject();
    }

    /// <summary>A Query protocol call. Returns the response root element, or an empty element when the service wrote nothing.</summary>
    public async Task<XElement> CallQueryAsync(Principal principal, string region, string service, string action, IEnumerable<KeyValuePair<string, string>>? parameters = null, CancellationToken cancel = default)
    {
        Begin(cancel);
        var target = Find(service);
        if (!target.Protocols.Contains(WireProtocol.Query)) throw new AwsException("NotImplemented", $"The service {service} does not answer the Query protocol.", 501);
        var http = new DefaultHttpContext();
        http.Request.Method = "POST";
        http.Request.ContentType = "application/x-www-form-urlencoded";
        var values = new Dictionary<string, string> { ["Action"] = action };
        foreach (var (k, v) in parameters ?? []) values[k] = v;
        await target.HandleAsync(Make(target, principal, region, WireProtocol.Query, action, http, cancel, query: new QueryParameters(values)));
        var text = Encoding.UTF8.GetString(((MemoryStream)http.Response.Body).ToArray());
        return text.Length == 0 ? new XElement("Empty") : XDocument.Parse(text).Root!;
    }

    /// <summary>A REST protocol call. The service routes the path and sets its own operation name.</summary>
    public async Task<RestResponse> CallRestAsync(Principal principal, string region, string service, string method, string path,
        IEnumerable<KeyValuePair<string, string>>? query = null, IEnumerable<KeyValuePair<string, string>>? headers = null, byte[]? body = null, CancellationToken cancel = default)
    {
        Begin(cancel);
        var target = Find(service);
        var protocol = target.Protocols.Contains(WireProtocol.RestJson) ? WireProtocol.RestJson : target.Protocols.Contains(WireProtocol.RestXml) ? WireProtocol.RestXml
            : throw new AwsException("NotImplemented", $"The service {service} does not answer a REST protocol.", 501);
        var http = new DefaultHttpContext();
        http.Request.Method = method.ToUpperInvariant();
        http.Request.Path = path;
        var queryText = string.Join("&", (query ?? []).Select(q => Uri.EscapeDataString(q.Key) + (q.Value.Length > 0 ? "=" + Uri.EscapeDataString(q.Value) : "")));
        http.Request.QueryString = new QueryString(queryText.Length > 0 ? "?" + queryText : "");
        foreach (var (k, v) in headers ?? []) http.Request.Headers[k] = v;
        body ??= [];
        http.Request.Body = new MemoryStream(body);
        http.Request.ContentLength = body.Length;
        if (body.Length > 0 && !http.Request.Headers.ContainsKey("Content-Type")) http.Request.ContentType = protocol == WireProtocol.RestJson ? "application/json" : "application/xml";
        var json = protocol == WireProtocol.RestJson && body.Length > 0 && JsonNode.Parse(body) is JsonObject o ? o : new JsonObject();
        var query2 = new QueryParameters((query ?? []).Select(q => KeyValuePair.Create(q.Key, q.Value)));
        await target.HandleAsync(Make(target, principal, region, protocol, "", http, cancel, body, json, query2));
        var response = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in http.Response.Headers) response[h.Key] = h.Value.ToString();
        var status = http.Response.StatusCode;
        return new RestResponse(status, response, ((MemoryStream)http.Response.Body).ToArray());
    }
}
