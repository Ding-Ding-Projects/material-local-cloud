using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;

namespace LocalCloud.Core;

public enum IamMode { Off, Log, Enforce }

/// <summary>Protocol family of one request, chosen by the gateway.</summary>
public enum WireProtocol { Query, Json, Cbor, RestXml, RestJson }

public interface IAwsService
{
    /// <summary>The signing name, such as s3 or monitoring.</summary>
    string Name { get; }

    /// <summary>Protocols the service answers. The first is used when the request does not say.</summary>
    IReadOnlyList<WireProtocol> Protocols { get; }

    /// <summary>X-Amz-Target prefixes or CBOR service names that select this service when a request is unsigned.</summary>
    IReadOnlyList<string> Targets { get; }

    /// <summary>XML namespace for Query responses.</summary>
    string XmlNamespace { get; }

    /// <summary>Operations that are built and covered by tests.</summary>
    IReadOnlyCollection<string> Operations { get; }

    Task HandleAsync(AwsContext context);
}

/// <summary>Everything the engine offers to a service.</summary>
public sealed class EngineServices
{
    public required StoreProvider Stores { get; init; }
    public required BlobStore Blobs { get; init; }
    public required EngineClock Clock { get; init; }
    public required EngineOptions Options { get; init; }
    public required TargetDispatcher Targets { get; init; }
    public required RequestLog Log { get; init; }
    public required MasterKey Keys { get; init; }

    /// <summary>Set by the IAM service.</summary>
    public ICredentialStore? Credentials { get; set; }

    /// <summary>Set by the KMS service; encrypts for other services with a named key.</summary>
    public IKeyService? KeyService { get; set; }

    private readonly Dictionary<Type, object> _shared = new();
    public void Share<T>(T value) where T : class => _shared[typeof(T)] = value;
    public T? Shared<T>() where T : class => _shared.TryGetValue(typeof(T), out var v) ? (T)v : null;
}

public interface IKeyService
{
    byte[] Encrypt(Principal caller, string account, string region, string? keyId, byte[] plaintext, IReadOnlyDictionary<string, string> context, out string keyArn);
    byte[] Decrypt(Principal caller, string account, string region, byte[] ciphertext, IReadOnlyDictionary<string, string> context);
}

public sealed class EngineOptions
{
    public string DataFolder { get; set; } = "";
    public int Port { get; set; } = 4566;
    public string DefaultRegion { get; set; } = "us-east-1";
    public string DefaultAccount { get; set; } = "000000000000";
    public IamMode IamMode { get; set; } = IamMode.Enforce;
    public bool AllowLan { get; set; }
    public string BaseUrl => $"http://127.0.0.1:{Port}";
}

/// <summary>Engine time. It can be moved forward to exercise schedules and expiry.</summary>
public sealed class EngineClock
{
    private long _offsetTicks;
    public DateTimeOffset Now => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks));
    public TimeSpan Offset => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));
    public event Action? Moved;
    public void Set(TimeSpan offset) { Interlocked.Exchange(ref _offsetTicks, offset.Ticks); Moved?.Invoke(); }
}

/// <summary>Delivers a message from one service to the resource behind an ARN.</summary>
public sealed class TargetDispatcher
{
    public sealed record Delivery
    {
        public required string TargetArn { get; init; }
        public required string SourceArn { get; init; }
        public required string SourceService { get; init; }
        public required string Payload { get; init; }
        public string? MessageGroupId { get; init; }
        public string? DeduplicationId { get; init; }
        public IReadOnlyDictionary<string, (string Type, string Value)> Attributes { get; init; } = new Dictionary<string, (string, string)>();
        public Principal? Caller { get; init; }

        /// <summary>True when the result of the target is needed, such as a synchronous function call.</summary>
        public bool WaitForResult { get; init; }
    }

    private readonly Dictionary<string, Func<Delivery, CancellationToken, Task<string?>>> _handlers = new(StringComparer.Ordinal);

    public void Register(string arnService, Func<Delivery, CancellationToken, Task<string?>> handler) => _handlers[arnService] = handler;

    public Task<string?> SendAsync(Delivery delivery, CancellationToken cancel = default)
    {
        var parts = delivery.TargetArn.Split(':', 6);
        if (parts.Length < 6 || !_handlers.TryGetValue(parts[2], out var handler))
            throw new AwsException("InvalidParameterValue", $"No local service can receive {delivery.TargetArn}.");
        return handler(delivery, cancel);
    }
}

public sealed class AwsContext
{
    public required HttpContext Http { get; init; }
    public required EngineServices Engine { get; init; }
    public required IAwsService Service { get; init; }
    public required string Region { get; init; }
    public required string AccountId { get; init; }
    public required Principal Principal { get; init; }
    public required WireProtocol Protocol { get; init; }
    public required string RequestId { get; init; }
    public Signature? Signature { get; init; }
    public string? PayloadHash { get; init; }

    /// <summary>Operation name for Query, JSON and CBOR requests; REST services set it after routing.</summary>
    public string Operation { get; set; } = "";
    public string TargetPrefix { get; init; } = "";
    public bool QueryCompatible { get; init; }

    /// <summary>Whole body for buffered protocols; empty for streaming services.</summary>
    public byte[] Body { get; init; } = [];
    public JsonObject Json { get; init; } = new();
    public QueryParameters Query { get; init; } = new();

    /// <summary>Decoded body stream for streaming services (S3).</summary>
    public Stream BodyStream { get; init; } = Stream.Null;
    public CancellationToken Cancel => Http.RequestAborted;
    public DateTimeOffset Now => Engine.Clock.Now;
    public List<string> AuthorizationTrace { get; } = new();

    public ServiceStore Store(string schema = "", bool global = false) =>
        Engine.Stores.Get(AccountId, global ? "global" : Region, Service.Name, schema);

    public string Arn(string resource, string? service = null) => $"arn:aws:{service ?? Service.Name}:{Region}:{AccountId}:{resource}";

    /// <summary>Checks one permission. Every operation calls this before it touches state.</summary>
    public void Authorize(string action, string resource, Policy? resourcePolicy = null, string? resourceAccount = null,
        IEnumerable<(string Key, string Value)>? conditions = null, bool resourcePolicyRequired = false)
    {
        var context = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        void Add(string key, string? value)
        {
            if (value is null) return;
            if (!context.TryGetValue(key, out var list)) context[key] = list = [];
            list.Add(value);
        }
        Add("aws:CurrentTime", Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        Add("aws:EpochTime", Now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        Add("aws:SourceIp", Http.Connection.RemoteIpAddress?.MapToIPv4().ToString());
        Add("aws:UserAgent", Http.Request.Headers.UserAgent.ToString());
        Add("aws:SecureTransport", Http.Request.IsHttps ? "true" : "false");
        Add("aws:RequestedRegion", Region);
        Add("aws:username", Principal.UserName);
        Add("aws:userid", Principal.UserId);
        if (!Principal.IsAnonymous)
        {
            Add("aws:PrincipalArn", Principal.RoleArn ?? Principal.Arn);
            Add("aws:PrincipalAccount", Principal.AccountId);
        }
        foreach (var (k, v) in Principal.Tags) Add("aws:PrincipalTag/" + k, v);
        foreach (var (k, v) in conditions ?? []) Add(k, v);

        var mode = Engine.Options.IamMode;
        if (mode == IamMode.Off) return;
        var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest
        {
            Principal = Principal, Action = action, Resource = resource, ResourcePolicy = resourcePolicy, ResourceAccount = resourceAccount,
            ResourcePolicyRequired = resourcePolicyRequired,
            Context = context.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value, StringComparer.OrdinalIgnoreCase),
        });
        AuthorizationTrace.Add($"{action} on {resource}: {decision.Effect}");
        AuthorizationTrace.AddRange(decision.Trace);
        if (decision.Allowed || mode == IamMode.Log) return;
        var because = decision.Effect == Effect.ExplicitDeny ? "with an explicit deny" : "because no policy allows the action";
        throw new AwsException(DeniedCode, $"User: {Principal.Arn} is not authorized to perform: {action} on resource: {resource} {because}", Protocol is WireProtocol.Json or WireProtocol.Cbor ? 400 : 403);
    }

    private string DeniedCode => Protocol is WireProtocol.Json or WireProtocol.Cbor or WireProtocol.RestJson ? "AccessDeniedException" : "AccessDenied";

    public Task WriteJsonAsync(JsonNode? body, int status = 200)
    {
        Http.Response.StatusCode = status;
        Http.Response.ContentType = Http.Request.ContentType is { } type && type.StartsWith("application/x-amz-json", StringComparison.Ordinal) ? type : Protocol == WireProtocol.RestJson ? "application/json" : "application/x-amz-json-1.1";
        return Http.Response.WriteAsync((body ?? new JsonObject()).ToJsonString(Wire.Options), Cancel);
    }

    public Task WriteCborAsync(JsonNode? body, int status = 200)
    {
        Http.Response.StatusCode = status;
        Http.Response.ContentType = "application/cbor";
        Http.Response.Headers["smithy-protocol"] = "rpc-v2-cbor";
        return Http.Response.Body.WriteAsync(CborBridge.Write(body ?? new JsonObject()), Cancel).AsTask();
    }

    public Task WriteQueryAsync(string operation, params object?[] content)
    {
        XNamespace ns = Service.XmlNamespace;
        var response = new XElement(ns + (operation + "Response"));
        if (content.Length > 0) response.Add(Namespaced(new XElement(operation + "Result", content), ns));
        response.Add(new XElement(ns + "ResponseMetadata", new XElement(ns + "RequestId", RequestId)));
        return WriteXmlAsync(response);
    }

    public Task WriteXmlAsync(XElement body, int status = 200)
    {
        Http.Response.StatusCode = status;
        Http.Response.ContentType = Protocol == WireProtocol.Query ? "text/xml" : "application/xml";
        return Http.Response.WriteAsync("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + body.ToString(SaveOptions.DisableFormatting), Cancel);
    }

    public static XElement Namespaced(XElement element, XNamespace ns)
    {
        foreach (var e in element.DescendantsAndSelf()) if (e.Name.Namespace == XNamespace.None) e.Name = ns + e.Name.LocalName;
        return element;
    }
}

public static class Wire
{
    public static readonly JsonSerializerOptions Options = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Seconds with milliseconds, the timestamp form of the JSON protocols.</summary>
    public static double Epoch(DateTimeOffset time) => Math.Round(time.ToUnixTimeMilliseconds() / 1000d, 3);
    public static string Iso(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    public static string? Text(this JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) && v is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
    public static string Required(this JsonObject o, string name) => o.Text(name) is { Length: > 0 } v ? v : throw AwsException.Invalid($"{name} is required.");
    public static long? Number(this JsonObject o, string name) => o.Double(name) is { } d ? (long)d : null;

    /// <summary>Reads any JSON or CBOR number, whatever CLR type the decoder produced.</summary>
    public static double? Double(this JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) ? v.AsDouble() : null;

    public static double? AsDouble(this JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.Number
        ? double.Parse(value.ToJsonString(), CultureInfo.InvariantCulture) : null;
    public static bool? Flag(this JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) && v is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False && v is JsonValue b ? b.GetValue<bool>() : null;
    public static JsonObject? Object(this JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) ? v as JsonObject : null;
    public static JsonArray? Array(this JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) ? v as JsonArray : null;
}

/// <summary>Form parameters of the Query protocol with helpers for members and maps.</summary>
public sealed class QueryParameters
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    public QueryParameters() { }
    public QueryParameters(IEnumerable<KeyValuePair<string, string>> values) { foreach (var (k, v) in values) _values[k] = v; }
    public string? this[string name] => _values.TryGetValue(name, out var v) ? v : null;
    public string Required(string name) => this[name] is { Length: > 0 } v ? v : throw new AwsException("ValidationError", $"{name} is required.");
    public IReadOnlyDictionary<string, string> All => _values;

    /// <summary>Reads Name.member.N or Name.N.</summary>
    public List<string> List(string name)
    {
        var result = new List<string>();
        for (var i = 1; ; i++)
        {
            if ((this[$"{name}.member.{i}"] ?? this[$"{name}.{i}"]) is not { } value) return result;
            result.Add(value);
        }
    }

    /// <summary>Reads structures Name.member.N.Field as sub-parameter sets.</summary>
    public List<QueryParameters> Structures(string name)
    {
        var result = new List<QueryParameters>();
        for (var i = 1; ; i++)
        {
            string[] prefixes = [$"{name}.member.{i}.", $"{name}.entry.{i}.", $"{name}.{i}."];
            var found = prefixes.Select(p => _values.Where(v => v.Key.StartsWith(p, StringComparison.Ordinal)).Select(v => new KeyValuePair<string, string>(v.Key[p.Length..], v.Value)).ToList()).FirstOrDefault(l => l.Count > 0);
            if (found is null) return result;
            result.Add(new QueryParameters(found));
        }
    }
}
