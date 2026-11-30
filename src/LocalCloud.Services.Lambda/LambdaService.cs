using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;
using LocalCloud.Services.Iam;

namespace LocalCloud.Services.Lambda;

/// <summary>
/// The function service. REST routing and shared helpers live here; functions, layers, invocation and
/// event source mappings are in the other files of this class.
/// </summary>
public sealed partial class LambdaService : IAwsService, IBackgroundWork, IDisposable
{
    public const int AccountConcurrency = 1000;
    public const int MinimumUnreserved = 100;
    private static readonly TimeSpan PendingFor = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan IdleFor = TimeSpan.FromMinutes(5);

    private delegate Task Handler(AwsContext c, Dictionary<string, string> args);
    private readonly record struct Route(string Method, string[] Pattern, string Operation, Handler Run);

    private readonly EngineServices _engine;
    private readonly CredentialStore _credentials;
    private readonly ExecutionManager _exec;
    private readonly List<Route> _routes = [];
    private readonly HashSet<string> _built = new(StringComparer.Ordinal);

    public LambdaService(EngineServices engine)
    {
        _engine = engine;
        _credentials = engine.Shared<CredentialStore>() ?? new CredentialStore(engine);
        engine.Share(_credentials);
        _exec = new ExecutionManager(engine);
        engine.Targets.Register("lambda", TargetAsync);
        RegisterFunctionRoutes();
        RegisterLayerRoutes();
        RegisterMappingRoutes();
    }

    public string Name => "lambda";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.RestJson];
    public IReadOnlyList<string> Targets { get; } = [];
    public string XmlNamespace => "";
    public IReadOnlyCollection<string> Operations => _built;

    private void Map(string method, string pattern, string operation, Handler run, bool built = true)
    {
        _routes.Add(new Route(method, pattern.Split('/', StringSplitOptions.RemoveEmptyEntries), operation, run));
        if (built) _built.Add(operation);
    }

    public async Task HandleAsync(AwsContext c)
    {
        var parts = c.Http.Request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var method = c.Http.Request.Method;
        foreach (var route in _routes)
        {
            if (route.Method != method || route.Pattern.Length != parts.Length) continue;
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            var ok = true;
            for (var i = 0; i < parts.Length && ok; i++)
            {
                var p = route.Pattern[i];
                if (p.StartsWith('{')) args[p[1..^1]] = parts[i];
                else ok = p == parts[i];
            }
            if (!ok) continue;
            c.Operation = route.Operation;
            await route.Run(c, args);
            return;
        }
        c.Operation = method + " " + c.Http.Request.Path;
        if (parts.Length > 0 && Regex.IsMatch(parts[0], @"^\d{4}-\d{2}-\d{2}$")) throw new AwsException("NotImplemented", $"lambda:{c.Operation} is not built in Material Local Cloud.", 501);
        throw new AwsException("UnknownOperationException", "The operation is unknown.", 404);
    }

    public void Dispose() => _exec.Dispose();

    // ---------------------------------------------------------------- errors

    internal static AwsException Invalid(string message) => new("InvalidParameterValueException", message);
    internal static AwsException Conflict(string message) => new("ResourceConflictException", message, 409);
    internal static AwsException Precondition(string message) => new("PreconditionFailedException", message, 412);
    internal static AwsException Throttled(string reason) => new("TooManyRequestsException", "Rate Exceeded.", 429) { Details = { ["Reason"] = reason } };
    private static AwsException Missing(string what) => new("ResourceNotFoundException", what, 404);
    private AwsException FunctionMissing(string account, string region, string name, string? qualifier = null) =>
        Missing($"Function not found: {FunctionArn(account, region, name, qualifier)}");

    // ---------------------------------------------------------------- names and ARNs

    private static string FunctionArn(string account, string region, string name, string? qualifier = null) =>
        $"arn:aws:lambda:{region}:{account}:function:{name}" + (string.IsNullOrEmpty(qualifier) ? "" : ":" + qualifier);

    private static string LayerArn(string account, string region, string layer) => $"arn:aws:lambda:{region}:{account}:layer:{layer}";

    [GeneratedRegex(@"^[a-zA-Z0-9-_]{1,64}$")]
    private static partial Regex NamePattern();
    [GeneratedRegex(@"^[a-zA-Z0-9-_]{1,140}$")]
    private static partial Regex LayerNamePattern();

    /// <summary>Accepts a name, a name with a qualifier, a partial ARN or a full ARN.</summary>
    private static (string Name, string? Qualifier) ParseFunction(AwsContext c, string value, string? queryQualifier = null)
    {
        string name = value;
        string? qualifier = null;
        var parts = value.Split(':');
        if (value.StartsWith("arn:", StringComparison.Ordinal))
        {
            if (parts.Length is not (7 or 8) || parts[2] != "lambda" || parts[5] != "function") throw Invalid($"1 validation error detected: Value '{value}' at 'functionName' failed to satisfy constraint: Member must satisfy regular expression pattern.");
            if (parts[3] != c.Region || parts[4] != c.AccountId) throw Invalid($"Cross-region or cross-account function ARNs are not served by this endpoint: {value}");
            name = parts[6];
            qualifier = parts.Length == 8 ? parts[7] : null;
        }
        else if (parts.Length == 3 && parts[1] == "function") { name = parts[2]; if (parts[0] != c.AccountId) throw Invalid("Cross-account function names are not served by this endpoint."); }
        else if (parts.Length == 4 && parts[1] == "function") { name = parts[2]; qualifier = parts[3]; }
        else if (parts.Length == 2) { name = parts[0]; qualifier = parts[1]; }
        else if (parts.Length != 1) throw Invalid($"1 validation error detected: Value '{value}' at 'functionName' failed to satisfy constraint: Member must satisfy regular expression pattern.");
        if (!NamePattern().IsMatch(name)) throw Invalid($"1 validation error detected: Value '{name}' at 'functionName' failed to satisfy constraint: Member must satisfy regular expression pattern: (arn:(aws[a-zA-Z-]*)?:lambda:)?([a-z]{{2}}(-gov)?-[a-z]+-\\d{{1}}:)?(\\d{{12}}:)?(function:)?([a-zA-Z0-9-_]+)(:(\\$LATEST|[a-zA-Z0-9-_]+))?");
        if (queryQualifier is { Length: > 0 })
        {
            if (qualifier is not null && qualifier != queryQualifier) throw Invalid("The derived qualifier from the function name does not match the specified qualifier.");
            qualifier = queryQualifier;
        }
        return (name, qualifier);
    }

    private static string? QueryQualifier(AwsContext c) => c.Http.Request.Query["Qualifier"] is { Count: > 0 } q && q[0] is { Length: > 0 } v ? v : null;

    private static string Header(AwsContext c, string name) => c.Http.Request.Headers[name].ToString();

    private string NewRevision() => Guid.NewGuid().ToString();

    private static string Stamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'+0000'", CultureInfo.InvariantCulture);

    private static string Sha256Base64(Stream data)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToBase64String(sha.ComputeHash(data));
    }

    // ---------------------------------------------------------------- JSON input helpers

    private static string? Str(JsonObject o, string name) => o.Text(name);
    private static int? Int(JsonObject o, string name) => o.Number(name) is { } n ? checked((int)n) : null;

    private static void RequireObjectKeys(JsonObject o, string where, params string[] allowed)
    {
        foreach (var (k, _) in o)
            if (!allowed.Contains(k, StringComparer.Ordinal)) throw Invalid($"Unrecognized field '{k}' in {where}.");
    }

    private Task Reply(AwsContext c, JsonNode body, int status = 200) => c.WriteJsonAsync(body, status);

    private static Task NoContent(AwsContext c, int status = 204)
    {
        c.Http.Response.StatusCode = status;
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------- paging

    private static (List<T> Page, string? Next) Page<T>(IEnumerable<T> sorted, Func<T, string> key, string? marker, int max)
    {
        var list = sorted.ToList();
        var start = 0;
        if (marker is { Length: > 0 })
        {
            string after;
            try { after = Encoding.UTF8.GetString(Convert.FromBase64String(marker)); }
            catch (FormatException) { throw Invalid("Invalid marker."); }
            start = list.FindIndex(x => string.CompareOrdinal(key(x), after) > 0);
            if (start < 0) start = list.Count;
        }
        var page = list.Skip(start).Take(max).ToList();
        var next = start + page.Count < list.Count && page.Count > 0 ? Convert.ToBase64String(Encoding.UTF8.GetBytes(key(page[^1]))) : null;
        return (page, next);
    }

    private static int MaxItems(AwsContext c, int fallback = 50, int ceiling = 10000)
    {
        if (c.Http.Request.Query["MaxItems"].ToString() is not { Length: > 0 } text) return fallback;
        return int.TryParse(text, out var n) && n is >= 1 && n <= ceiling ? n : throw Invalid($"1 validation error detected: Value '{text}' at 'maxItems' failed to satisfy constraint: Member must have value between 1 and {ceiling}");
    }

    private static string? Marker(AwsContext c) => c.Http.Request.Query["Marker"].ToString() is { Length: > 0 } m ? m : null;

    // ---------------------------------------------------------------- stores for background work

    internal ServiceStore StoreOf(string account, string region) => _engine.Stores.Get(account, region, "lambda");

    // ---------------------------------------------------------------- background work

    public async Task RunAsync(CancellationToken stop)
    {
        var tasks = new List<Task>
        {
            Loop(stop, TimeSpan.FromSeconds(1), () => _exec.Reap(IdleFor)),
            LoopAsync(stop, TimeSpan.FromMilliseconds(300), ReconcileProvisionedAsync),
            LoopAsync(stop, TimeSpan.FromMilliseconds(200), PollAsyncQueueAsync),
            LoopAsync(stop, TimeSpan.FromMilliseconds(250), ReconcileMappingsAsync),
        };
        try { await Task.WhenAll(tasks); }
        catch (OperationCanceledException) { }
        await StopMappingsAsync();
    }

    private static Task Loop(CancellationToken stop, TimeSpan every, Action work) => LoopAsync(stop, every, () => { work(); return Task.CompletedTask; });

    private async Task LoopAsync(CancellationToken stop, TimeSpan every, Func<Task> work)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await work(); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) when (e is not OutOfMemoryException) { _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "lambda", "background", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, [])); }
            try { await Task.Delay(every, stop); }
            catch (OperationCanceledException) { return; }
        }
    }

    // ---------------------------------------------------------------- JSON shapes

    private JsonObject ConfigNode(string account, string region, string name, FunctionConfig f, string version, string? qualifier, bool latest)
    {
        var now = _engine.Clock.Now;
        var state = "Active";
        var update = "Successful";
        if (latest && now < f.ReadyAt) { if (f.Creating) state = "Pending"; else update = "InProgress"; }
        var node = new JsonObject
        {
            ["FunctionName"] = name,
            ["FunctionArn"] = FunctionArn(account, region, name, qualifier is { Length: > 0 } ? qualifier : version == "$LATEST" ? null : version),
            ["Runtime"] = f.Runtime, ["Role"] = f.Role, ["Handler"] = f.Handler, ["CodeSize"] = f.CodeSize, ["Description"] = f.Description,
            ["Timeout"] = f.Timeout, ["MemorySize"] = f.MemorySize, ["LastModified"] = Stamp(f.LastModified), ["CodeSha256"] = f.CodeSha256,
            ["Version"] = version, ["TracingConfig"] = new JsonObject { ["Mode"] = f.TracingMode }, ["RevisionId"] = f.RevisionId,
            ["State"] = state, ["LastUpdateStatus"] = update, ["PackageType"] = "Zip", ["Architectures"] = new JsonArray(f.Architecture),
            ["EphemeralStorage"] = new JsonObject { ["Size"] = f.EphemeralSize },
            ["SnapStart"] = new JsonObject { ["ApplyOn"] = "None", ["OptimizationStatus"] = "Off" },
            ["LoggingConfig"] = new JsonObject { ["LogFormat"] = f.LogFormat, ["LogGroup"] = f.LogGroup ?? "/aws/lambda/" + name },
        };
        if (state == "Pending") { node["StateReason"] = "The function is being created."; node["StateReasonCode"] = "Creating"; }
        if (f.SealedEnvironment is not null)
            node["Environment"] = new JsonObject { ["Variables"] = EnvNode(account, region, name, f) };
        if (f.Layers.Count > 0)
            node["Layers"] = new JsonArray(f.Layers.Select(l => (JsonNode)new JsonObject { ["Arn"] = l, ["CodeSize"] = LayerSize(account, region, l) }).ToArray());
        if (f.DeadLetterTarget is not null) node["DeadLetterConfig"] = new JsonObject { ["TargetArn"] = f.DeadLetterTarget };
        return node;
    }

    private JsonObject EnvNode(string account, string region, string name, FunctionConfig f)
    {
        var variables = new JsonObject();
        foreach (var (k, v) in EnvironmentVariables(account, region, name, f)) variables[k] = v;
        return variables;
    }

    internal Dictionary<string, string> EnvironmentVariables(string account, string region, string name, FunctionConfig f)
    {
        if (f.SealedEnvironment is null) return [];
        var text = Encoding.UTF8.GetString(_engine.Keys.Open(f.SealedEnvironment, EnvPurpose(account, region, name)));
        return JsonSerializer.Deserialize<Dictionary<string, string>>(text) ?? [];
    }

    private static string EnvPurpose(string account, string region, string name) => $"lambda-env:{account}:{region}:{name}";

    private long LayerSize(string account, string region, string arn)
    {
        var parts = arn.Split(':');
        if (parts.Length != 8 || !long.TryParse(parts[7], out var version)) return 0;
        return StoreOf(account, region).Read(s => s.Get<LayerVersionRecord>("layerversion", $"{parts[6]}/{version:D10}"))?.CodeSize ?? 0;
    }

    /// <summary>Messages written to the log of the request log for background decisions that have no request.</summary>
    internal DateTimeOffset Now => _engine.Clock.Now;
}
