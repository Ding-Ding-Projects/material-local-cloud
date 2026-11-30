using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;

namespace LocalCloud.Core;

/// <summary>Authenticates a request, finds its service and turns errors into the right wire shape.</summary>
public sealed class Gateway(EngineServices engine, IEnumerable<IAwsService> services)
{
    private const int MaxBufferedBody = 64 * 1024 * 1024;
    private readonly Dictionary<string, IAwsService> _services = services.ToDictionary(s => s.Name, StringComparer.Ordinal);

    public IReadOnlyCollection<IAwsService> Services => _services.Values;

    public async Task HandleAsync(HttpContext http)
    {
        var started = Stopwatch.GetTimestamp();
        var requestId = Guid.NewGuid().ToString();
        http.Response.Headers["x-amzn-RequestId"] = requestId;
        http.Response.Headers["x-amz-request-id"] = requestId;
        AwsContext? context = null;
        IAwsService? service = null;
        var protocol = WireProtocol.RestXml;
        string? error = null;
        try
        {
            CheckHost(http.Request);
            var signature = SigV4.Read(http.Request);
            service = Find(http.Request, signature);
            protocol = Detect(http.Request, service);
            byte[] body = [];
            var streaming = service.Name == "s3";
            if (streaming) http.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = null;
            else body = await BufferAsync(http.Request);

            var principal = Principal.Anonymous;
            string? secret = null;
            string? payload = null;
            if (signature is not null)
            {
                if (signature.Service != service.Name) throw new AwsException("SignatureDoesNotMatch", "The credential scope names a different service.", 403);
                var resolved = engine.Credentials?.Resolve(signature.AccessKeyId)
                    ?? throw new AwsException(service.Name == "s3" ? "InvalidAccessKeyId" : protocol == WireProtocol.Query ? "InvalidClientTokenId" : "UnrecognizedClientException", "The security token included in the request is invalid.", 403);
                if (resolved.SessionToken is not null && !Same(resolved.SessionToken, signature.SessionToken))
                    throw new AwsException("InvalidClientTokenId", "The security token included in the request is invalid.", 403);
                payload = SigV4.Verify(http.Request, signature, resolved.SecretKey, engine.Clock.Now, () => SigV4.Hex(SHA256.HashData(body)));
                principal = resolved.Principal;
                secret = resolved.SecretKey;
            }
            else if (!AllowsAnonymous(service, http.Request, body))
                throw new AwsException("MissingAuthenticationToken", "Request is missing Authentication Token", 403);

            var target = http.Request.Headers["X-Amz-Target"].ToString();
            var dot = target.LastIndexOf('.');
            var form = protocol == WireProtocol.Query ? Form(http.Request, body) : new QueryParameters();
            JsonObject json = new();
            var operation = "";
            switch (protocol)
            {
                case WireProtocol.Json:
                    operation = target[(dot + 1)..];
                    json = body.Length == 0 ? new JsonObject() : ParseJson(body);
                    break;
                case WireProtocol.Query:
                    operation = form["Action"] ?? throw new AwsException("MissingAction", "The request must contain the parameter Action.");
                    break;
                case WireProtocol.Cbor:
                    operation = http.Request.Path.Value!.Split('/')[^1];
                    json = body.Length == 0 ? new JsonObject() : CborBridge.Read(body) as JsonObject ?? throw new AwsException("SerializationException", "The body must be a map.");
                    break;
                case WireProtocol.RestJson:
                    if (body.Length > 0 && (http.Request.ContentType ?? "").Contains("json", StringComparison.OrdinalIgnoreCase) && JsonNode.Parse(body) is JsonObject o) json = o;
                    break;
            }

            var stream = Stream.Null;
            if (streaming)
            {
                stream = http.Request.Body;
                var declared = payload ?? http.Request.Headers["x-amz-content-sha256"].ToString();
                if (declared.StartsWith("STREAMING-", StringComparison.Ordinal))
                {
                    var signed = declared.StartsWith("STREAMING-AWS4-HMAC-SHA256-PAYLOAD", StringComparison.Ordinal);
                    if (signed && secret is null) throw new AwsException("AccessDenied", "A signed upload needs a signature.", 403);
                    if (!signed && !declared.StartsWith("STREAMING-UNSIGNED-PAYLOAD-TRAILER", StringComparison.Ordinal))
                        throw new AwsException("InvalidRequest", "The streaming payload type is not supported.");
                    stream = new AwsChunkedStream(stream, signature, secret, signed);
                }
            }
            context = new AwsContext
            {
                Http = http, Engine = engine, Service = service, Protocol = protocol, RequestId = requestId, Signature = signature, PayloadHash = payload,
                Principal = principal, AccountId = principal.IsAnonymous ? engine.Options.DefaultAccount : principal.AccountId,
                Region = signature?.Region is { Length: > 0 } region ? region : engine.Options.DefaultRegion,
                Operation = operation, TargetPrefix = dot > 0 ? target[..dot] : "", Body = body, Json = json, Query = form, BodyStream = stream,
                QueryCompatible = http.Request.Headers["x-amzn-query-mode"] == "true",
            };
            await service.HandleAsync(context);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested) { error = "RequestAborted"; }
        catch (AwsException e) { error = e.Code; await WriteErrorAsync(http, service, protocol, e, requestId); }
        catch (Exception e) when (e is JsonException or FormatException or System.Xml.XmlException)
        {
            error = "SerializationException";
            await WriteErrorAsync(http, service, protocol, new AwsException(error, "The request body could not be read."), requestId);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            error = "InternalFailure";
            engine.Log.Add(new RequestRecord(requestId, engine.Clock.Now, service?.Name ?? "", "engine-error", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, e.StackTrace?.Split('\n').Take(6).ToList() ?? []));
            await WriteErrorAsync(http, service, protocol, new AwsException(service?.Name == "s3" ? "InternalError" : error, "The engine could not complete the request.", 500), requestId);
        }
        finally
        {
            engine.Log.Add(new RequestRecord(requestId, engine.Clock.Now, service?.Name ?? "unknown", context?.Operation ?? "", context?.Region ?? "", context?.AccountId ?? "",
                context?.Principal.Arn ?? "", http.Request.Method, http.Request.Path, http.Response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                http.Request.ContentLength ?? 0, error, context?.AuthorizationTrace.ToList() ?? []));
        }
    }

    /// <summary>Only local names are answered, so a web page cannot reach the engine through a rebound domain name.</summary>
    private void CheckHost(HttpRequest request)
    {
        var host = request.Host.Host;
        if (host is "localhost" || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && (IPAddress.IsLoopback(ip) || engine.Options.AllowLan)) return;
        throw new AwsException("AccessDenied", "The engine answers only local host names.", 403);
    }

    private IAwsService Find(HttpRequest request, Signature? signature)
    {
        if (signature is not null)
        {
            var name = signature.Service switch { "s3express" or "s3-object-lambda" => "s3", var n => n };
            return _services.TryGetValue(name, out var found) ? found : throw new AwsException("NotImplemented", $"The service {name} is not built in Material Local Cloud.", 501);
        }
        var target = request.Headers["X-Amz-Target"].ToString();
        if (target.Length > 0)
            return _services.Values.FirstOrDefault(s => s.Targets.Any(t => target.StartsWith(t + ".", StringComparison.Ordinal))) ?? throw new AwsException("UnknownOperationException", "The target is unknown.");
        if (request.Query.ContainsKey("Action") || request.HasFormContentType && !(request.ContentType ?? "").StartsWith("multipart/", StringComparison.OrdinalIgnoreCase))
        {
            // Unsigned Query calls are limited to the token service and public queues or topics.
            if (request.Path.Value!.Split('/').Length > 2 && _services.TryGetValue("sqs", out var queues)) return queues;
            if (_services.TryGetValue("sts", out var sts)) return sts;
        }
        return _services.TryGetValue("s3", out var s3) ? s3 : throw new AwsException("MissingAuthenticationToken", "Request is missing Authentication Token", 403);
    }

    private static WireProtocol Detect(HttpRequest request, IAwsService service)
    {
        if (request.Headers["smithy-protocol"] == "rpc-v2-cbor" && service.Protocols.Contains(WireProtocol.Cbor)) return WireProtocol.Cbor;
        if (request.Headers.ContainsKey("X-Amz-Target") && service.Protocols.Contains(WireProtocol.Json)) return WireProtocol.Json;
        if (service.Protocols.Contains(WireProtocol.Query) && (request.HasFormContentType || request.Query.ContainsKey("Action"))) return WireProtocol.Query;
        return service.Protocols[0];
    }

    private static bool AllowsAnonymous(IAwsService service, HttpRequest request, byte[] body)
    {
        if (service.Name is "s3" or "sqs" or "sns") return true;
        if (service.Name != "sts") return false;
        var action = Form(request, body)["Action"];
        return action is "AssumeRoleWithWebIdentity" or "AssumeRoleWithSAML";
    }

    private static async Task<byte[]> BufferAsync(HttpRequest request)
    {
        if (request.ContentLength > MaxBufferedBody) throw new AwsException("RequestEntityTooLargeException", "The request body is too large.", 413);
        var memory = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted)) > 0)
        {
            if (memory.Length + count > MaxBufferedBody) throw new AwsException("RequestEntityTooLargeException", "The request body is too large.", 413);
            memory.Write(buffer, 0, count);
        }
        return memory.ToArray();
    }

    private static QueryParameters Form(HttpRequest request, byte[] body)
    {
        var values = request.Query.Where(q => !q.Key.StartsWith("X-Amz-", StringComparison.Ordinal)).ToDictionary(q => q.Key, q => q.Value.ToString());
        foreach (var (k, v) in QueryHelpers.ParseQuery(Encoding.UTF8.GetString(body))) values[k] = v.ToString();
        return new QueryParameters(values);
    }

    private static JsonObject ParseJson(byte[] body) => JsonNode.Parse(body, null, new JsonDocumentOptions { MaxDepth = 512 }) as JsonObject ?? throw new AwsException("SerializationException", "The body must be an object.");

    private static bool Same(string a, string? b) => b is not null && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static async Task WriteErrorAsync(HttpContext http, IAwsService? service, WireProtocol protocol, AwsException e, string requestId)
    {
        if (http.Response.HasStarted) { http.Abort(); return; }
        http.Response.Clear();
        http.Response.Headers["x-amzn-RequestId"] = requestId;
        http.Response.Headers["x-amz-request-id"] = requestId;
        foreach (var (name, value) in e.Headers) http.Response.Headers[name] = value;
        http.Response.StatusCode = e.Status;
        switch (protocol)
        {
            case WireProtocol.Json:
            case WireProtocol.RestJson:
            case WireProtocol.Cbor:
                http.Response.Headers["x-amzn-ErrorType"] = e.TypePrefix + e.Code;
                if (e.Details.Remove("x-amzn-query-error", out var legacy)) http.Response.Headers["x-amzn-query-error"] = legacy;
                var json = new JsonObject { ["__type"] = e.TypePrefix + e.Code, ["message"] = e.Message };
                if (service?.Name == "lambda") { json["Message"] = e.Message; json["Type"] = "User"; }
                foreach (var (k, v) in e.Details) json[k] = v;
                foreach (var (k, v) in e.JsonDetails) json[k] = v?.DeepClone();
                if (protocol == WireProtocol.Cbor)
                {
                    http.Response.ContentType = "application/cbor";
                    http.Response.Headers["smithy-protocol"] = "rpc-v2-cbor";
                    await http.Response.Body.WriteAsync(CborBridge.Write(json));
                    break;
                }
                http.Response.ContentType = protocol == WireProtocol.Json
                    ? http.Request.ContentType is { } requested && requested.StartsWith("application/x-amz-json-", StringComparison.Ordinal) ? requested : "application/x-amz-json-1.1"
                    : "application/json";
                await http.Response.WriteAsync(json.ToJsonString(Wire.Options));
                break;
            case WireProtocol.Query when service is IQueryErrorShape shaped:
                http.Response.ContentType = "text/xml";
                await http.Response.WriteAsync(shaped.FormatQueryError(e, requestId));
                break;
            case WireProtocol.Query:
                XNamespace ns = service?.XmlNamespace ?? "";
                http.Response.ContentType = "text/xml";
                var error = new XElement(ns + "Error", new XElement(ns + "Type", e.Status >= 500 ? "Receiver" : "Sender"), new XElement(ns + "Code", e.Code), new XElement(ns + "Message", e.Message));
                foreach (var (k, v) in e.Details) error.Add(new XElement(ns + k, v));
                await http.Response.WriteAsync(new XElement(ns + "ErrorResponse", error, new XElement(ns + "RequestId", requestId)).ToString(SaveOptions.DisableFormatting));
                break;
            default:
                if (HttpMethods.IsHead(http.Request.Method) || e.Status == 304) return;
                http.Response.ContentType = "application/xml";
                var xml = new XElement("Error", new XElement("Code", e.Code), new XElement("Message", e.Message), new XElement("Resource", http.Request.Path.Value), new XElement("RequestId", requestId));
                foreach (var (k, v) in e.Details) xml.Add(new XElement(k, v));
                await http.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + xml.ToString(SaveOptions.DisableFormatting));
                break;
        }
    }
}
