using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;
using LocalCloud.Services.Iam;

namespace LocalCloud.Services.Lambda;

public sealed partial class LambdaService
{
    private const int SyncPayloadLimit = 6 * 1024 * 1024;
    private const int AsyncPayloadLimit = 1024 * 1024;
    private readonly ConcurrencyGate _gate = new();
    private readonly ConcurrentDictionary<string, byte> _asyncRunning = new(StringComparer.Ordinal);

    private static string PoolKey(string account, string region, string name, string version, FunctionConfig f) => $"{account}/{region}/{name}/{version}/{f.RevisionId}";

    private sealed record RunOutcome(ExecResult? Result, string Version, string Arn, string? ThrottleReason, Resolved Resolved);

    // ================================================================ Invoke

    private async Task Invoke(AwsContext c, Dictionary<string, string> args)
    {
        var (name, qualifier) = ParseFunction(c, args["name"], QueryQualifier(c));
        var arn = FunctionArn(c.AccountId, c.Region, name, qualifier);
        var stored = c.Store().Read(s => s.Get<FunctionPolicy>("policy", PolicyId(name, qualifier)));
        c.Authorize("lambda:InvokeFunction", arn, stored is { Statements.Count: > 0 } ? Policy.Parse("function-policy", PolicyDocument(stored)) : null, c.AccountId);

        var type = Header(c, "X-Amz-Invocation-Type") is { Length: > 0 } t ? t : "RequestResponse";
        if (type is not ("RequestResponse" or "Event" or "DryRun")) throw Invalid($"1 validation error detected: Value '{type}' at 'invocationType' failed to satisfy constraint: Member must satisfy enum value set: [Event, RequestResponse, DryRun]");
        var logType = Header(c, "X-Amz-Log-Type") is { Length: > 0 } l ? l : "None";
        if (logType is not ("None" or "Tail")) throw Invalid($"1 validation error detected: Value '{logType}' at 'logType' failed to satisfy constraint: Member must satisfy enum value set: [Tail, None]");
        string? clientContext = null;
        if (Header(c, "X-Amz-Client-Context") is { Length: > 0 } encoded)
        {
            if (encoded.Length > 3583) throw new AwsException("InvalidRequestContentException", "Client context must be smaller than 3583 bytes before Base64 encoding.");
            try
            {
                clientContext = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
                if (JsonNode.Parse(clientContext) is not JsonObject) throw new JsonException();
            }
            catch (Exception e) when (e is FormatException or JsonException) { throw new AwsException("InvalidRequestContentException", "Client context is not valid Base64-encoded JSON."); }
        }
        var limit = type == "Event" ? AsyncPayloadLimit : SyncPayloadLimit;
        if (c.Body.Length > limit) throw new AwsException("RequestTooLargeException", $"Request must be smaller than {limit} bytes for the InvokeFunction operation", 413);
        var payload = c.Body.Length == 0 ? "{}"u8.ToArray() : c.Body;
        try { using var _ = JsonDocument.Parse(payload); }
        catch (JsonException e) { throw new AwsException("InvalidRequestContentException", "Could not parse request body into json: Could not parse payload into json: " + e.Message); }

        var resolved = c.Store().Read(s => Resolve(s, c.AccountId, c.Region, name, qualifier, false));
        if (resolved.Version == "$LATEST" && c.Now < resolved.Config.ReadyAt && resolved.Config.Creating)
            throw Conflict("The operation cannot be performed at this time. The function is currently in the following state: Pending");
        if (type == "DryRun") { await NoContent(c, 204); return; }
        if (type == "Event")
        {
            Enqueue(c.AccountId, c.Region, name, qualifier, Encoding.UTF8.GetString(payload), clientContext, "", c.Now);
            await NoContent(c, 202);
            return;
        }

        var outcome = await RunCoreAsync(c.AccountId, c.Region, name, qualifier, payload, clientContext, c.RequestId);
        if (outcome.ThrottleReason is { } reason) throw Throttled(reason);
        var result = outcome.Result!;
        var response = c.Http.Response;
        response.StatusCode = 200;
        response.Headers["X-Amz-Executed-Version"] = outcome.Version;
        var body = result.Body;
        var failure = result.FunctionError;
        if (result.ResponseTooLarge || body.Length > SyncPayloadLimit)
        {
            body = Encoding.UTF8.GetBytes(new JsonObject { ["errorType"] = "Function.ResponseSizeTooLarge", ["errorMessage"] = "Response payload size exceeded maximum allowed payload size (6291556 bytes)." }.ToJsonString());
            failure = "Unhandled";
        }
        if (failure is not null) response.Headers["X-Amz-Function-Error"] = failure;
        if (logType == "Tail") response.Headers["X-Amz-Log-Result"] = Convert.ToBase64String(Tail(FullLog(c.RequestId, result, outcome), 4096));
        response.ContentType = "application/json";
        await response.Body.WriteAsync(body, c.Cancel);
    }

    private static byte[] Tail(string text, int bytes)
    {
        var all = Encoding.UTF8.GetBytes(text);
        return all.Length <= bytes ? all : all[^bytes..];
    }

    // ================================================================ running a function

    private async Task<RunOutcome> RunCoreAsync(string account, string region, string name, string? qualifier, byte[] payload, string? clientContext, string requestId)
    {
        var store = StoreOf(account, region);
        var r = store.Read(s => Resolve(s, account, region, name, qualifier, true));
        var arn = FunctionArn(account, region, name, string.IsNullOrEmpty(qualifier) ? null : qualifier);
        var (lease, reason) = _gate.TryEnter(account, region, name, r.Function.Reserved, ReservedSum(account, region), AccountConcurrency);
        if (lease is null)
        {
            PutMetrics(account, region, name, qualifier, [("Throttles", 1, "Count")]);
            return new RunOutcome(null, r.Version, arn, reason, r);
        }
        using (lease)
        {
            var spec = BuildSpec(account, region, name, r, arn, false);
            var result = await _exec.InvokeAsync(spec, payload, requestId, clientContext, TimeSpan.FromSeconds(r.Config.Timeout));
            var outcome = new RunOutcome(result, r.Version, arn, null, r);
            Record(account, region, name, qualifier, requestId, outcome);
            return outcome;
        }
    }

    private ExecSpec BuildSpec(string account, string region, string name, Resolved r, string arn, bool provisioned)
    {
        var f = r.Config;
        var runtime = RuntimeLocator.Get(f.Runtime);
        var roleName = f.Role[(f.Role.LastIndexOf('/') + 1)..];
        return new ExecSpec
        {
            Account = account, Region = region, FunctionName = name, Version = r.Version, FunctionArn = arn, Handler = f.Handler,
            PoolKey = PoolKey(account, region, name, r.Version, f), CodeDir = EnsureCode(f.CodeBlob), OptDir = EnsureLayers(account, region, f.Layers),
            LogGroup = f.LogGroup ?? "/aws/lambda/" + name, Runtime = runtime, MemoryMb = f.MemorySize, TimeoutSeconds = f.Timeout, EphemeralMb = f.EphemeralSize,
            Environment = EnvironmentVariables(account, region, name, f), Provisioned = provisioned,
            Credentials = () =>
            {
                var role = _credentials.Account(account).Read(s => s.Get<RoleEntity>("role", roleName))
                    ?? throw new AwsException("ServiceException", $"The execution role {f.Role} of function {name} no longer exists.", 500);
                var key = new SessionKey
                {
                    Account = account, Role = roleName, Arn = $"arn:aws:sts::{account}:assumed-role/{roleName}/{name}", UserId = role.Id + ":" + name, Expires = _engine.Clock.Now.AddHours(6),
                };
                var (stored, secret, token) = _credentials.AddSession(key);
                return (stored.Id, secret, token);
            },
        };
    }

    private string EnsureCode(string blob)
    {
        var folder = Path.Combine(_engine.Options.DataFolder, "lambda", "code", blob);
        if (Directory.Exists(folder)) return folder;
        try
        {
            using var stream = _engine.Blobs.Open(blob);
            ZipExtractor.ExtractTo(stream, folder);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new AwsException("ServiceException", "The deployment package is no longer in storage.", 500);
        }
        return folder;
    }

    private string? EnsureLayers(string account, string region, List<string> layers)
    {
        if (layers.Count == 0) return null;
        var store = StoreOf(account, region);
        var folders = new List<string>();
        foreach (var arn in layers)
        {
            var parts = arn.Split(':');
            var record = store.Read(s => s.Get<LayerVersionRecord>("layerversion", $"{parts[6]}/{long.Parse(parts[7]):D10}"))
                ?? throw new AwsException("ServiceException", $"The layer version {arn} no longer exists.", 500);
            var folder = Path.Combine(_engine.Options.DataFolder, "lambda", "layers", record.CodeBlob);
            if (!Directory.Exists(folder))
            {
                using var stream = _engine.Blobs.Open(record.CodeBlob);
                ZipExtractor.ExtractTo(stream, folder);
            }
            folders.Add(folder);
        }
        if (folders.Count == 1) return folders[0];
        // Several layers share one /opt: later layers win. The merged folder is built once and read-only.
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', folders))))[..32];
        var merged = Path.Combine(_engine.Options.DataFolder, "lambda", "opt", key);
        if (Directory.Exists(merged)) return merged;
        var temp = merged + ".part-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(temp);
        foreach (var folder in folders) CopyTree(folder, temp);
        foreach (var file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)) File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        try { Directory.Move(temp, merged); }
        catch (IOException) when (Directory.Exists(merged)) { ZipExtractor.DeleteTree(temp); }
        return merged;
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var directory in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, directory)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            if (File.Exists(target)) File.SetAttributes(target, FileAttributes.Normal);
            File.Copy(file, target, true);
        }
    }

    // ================================================================ logs and metrics

    private string FullLog(string requestId, ExecResult result, RunOutcome outcome)
    {
        var text = new StringBuilder();
        text.Append($"START RequestId: {requestId} Version: {outcome.Version}\n");
        text.Append(result.Log);
        if (result.Log.Length > 0 && !result.Log.EndsWith('\n')) text.Append('\n');
        text.Append($"END RequestId: {requestId}\n");
        var billed = Math.Max(1, (int)Math.Ceiling(result.DurationMs));
        text.Append($"REPORT RequestId: {requestId}\tDuration: {result.DurationMs.ToString("F2", CultureInfo.InvariantCulture)} ms\tBilled Duration: {billed} ms\tMemory Size: {outcome.Resolved.Config.MemorySize} MB\tMax Memory Used: {result.PeakMemoryBytes / (1024 * 1024)} MB");
        if (result.ColdStart) text.Append($"\tInit Duration: {result.InitMs.ToString("F2", CultureInfo.InvariantCulture)} ms");
        text.Append('\n');
        return text.ToString();
    }

    private sealed class LogLine
    {
        public string Stream { get; set; } = "";
        public DateTimeOffset Time { get; set; }
        public string Message { get; set; } = "";
    }

    private long _logSequence;

    private void Record(string account, string region, string name, string? qualifier, string requestId, RunOutcome outcome)
    {
        var result = outcome.Result!;
        var now = _engine.Clock.Now;
        var lines = FullLog(requestId, result, outcome).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var group = outcome.Resolved.Config.LogGroup ?? "/aws/lambda/" + name;
        try
        {
            if (_engine.Shared<ILogSink>() is { } sink)
                sink.Write(account, region, group, result.LogStream, lines.Select(m => (now, m)).ToList());
            else
                StoreOf(account, region).Write(s =>
                {
                    foreach (var line in lines)
                        s.Put("log", $"{name}/{now.UtcTicks:D19}-{Interlocked.Increment(ref _logSequence):D9}", new LogLine { Stream = result.LogStream, Time = now, Message = line });
                    // Keep the newest few thousand lines of each function.
                    s.Run("DELETE FROM documents WHERE kind='log' AND substr(id,1,length($n)+1)=$n || '/' AND id NOT IN (SELECT id FROM documents WHERE kind='log' AND substr(id,1,length($n)+1)=$n || '/' ORDER BY id DESC LIMIT 5000)", ("$n", name));
                });
        }
        catch (Exception e) when (e is AwsException or Microsoft.Data.Sqlite.SqliteException) { }
        var dims = new List<(string, double, string)> { ("Invocations", 1, "Count"), ("Duration", result.DurationMs, "Milliseconds") };
        if (result.FunctionError is not null) dims.Add(("Errors", 1, "Count"));
        PutMetrics(account, region, name, qualifier, dims);
    }

    private void PutMetrics(string account, string region, string name, string? qualifier, IEnumerable<(string Name, double Value, string Unit)> values)
    {
        if (_engine.Shared<IMetricSink>() is not { } sink) return;
        var now = _engine.Clock.Now;
        var metrics = new List<MetricPoint>();
        foreach (var (n, v, u) in values)
        {
            metrics.Add(new MetricPoint("AWS/Lambda", n, new Dictionary<string, string> { ["FunctionName"] = name }, v, u, now));
            if (!string.IsNullOrEmpty(qualifier)) metrics.Add(new MetricPoint("AWS/Lambda", n, new Dictionary<string, string> { ["FunctionName"] = name, ["Resource"] = name + ":" + qualifier }, v, u, now));
        }
        metrics.Add(new MetricPoint("AWS/Lambda", "ConcurrentExecutions", new Dictionary<string, string> { ["FunctionName"] = name }, _gate.Running(account, region, name), "Count", now));
        sink.Put(account, region, metrics);
    }

    /// <summary>The newest lines of a function when no log service is connected. Mainly for tests and the console.</summary>
    public IReadOnlyList<string> ReadLogs(string account, string region, string function, int max = 200) =>
        StoreOf(account, region).Read(s => s.List<LogLine>("log", function + "/")).TakeLast(max).Select(l => l.Message).ToList();

    // ================================================================ asynchronous invocation

    private static string AsyncId(DateTimeOffset due, string tail) => $"{due.UtcTicks:D19}-{tail}";

    private void Enqueue(string account, string region, string name, string? qualifier, string payload, string? clientContext, string sourceArn, DateTimeOffset enqueued)
    {
        var item = new AsyncItem
        {
            Id = Guid.NewGuid().ToString(), RequestId = Guid.NewGuid().ToString(), Function = name, Qualifier = qualifier ?? "", Payload = payload,
            ClientContext = clientContext, Enqueued = enqueued, SourceArn = sourceArn,
        };
        StoreOf(account, region).Write(s => s.Put("async", AsyncId(enqueued, item.Id), item));
    }

    private async Task PollAsyncQueueAsync()
    {
        foreach (var (account, region) in _engine.Stores.Locations("lambda"))
        {
            var store = StoreOf(account, region);
            var due = store.Read(s => s.Query("SELECT id, body FROM documents WHERE kind='async' AND id<=$max ORDER BY id LIMIT 25",
                r => (Id: r.GetString(0), Body: r.GetString(1)), ("$max", AsyncId(_engine.Clock.Now, "~"))));
            foreach (var (id, body) in due)
            {
                var key = $"{account}/{region}/{id}";
                if (!_asyncRunning.TryAdd(key, 0)) continue;
                _ = Task.Run(async () =>
                {
                    try { await ProcessAsyncAsync(account, region, id, JsonSerializer.Deserialize<AsyncItem>(body, ServiceStore.Json)!); }
                    catch (Exception e) when (e is AwsException or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException or IOException) { }
                    finally { _asyncRunning.TryRemove(key, out _); }
                });
            }
        }
    }

    private void Reschedule(string account, string region, string id, AsyncItem item, TimeSpan delay) =>
        StoreOf(account, region).Write(s =>
        {
            s.Delete("async", id);
            s.Put("async", AsyncId(_engine.Clock.Now + delay, item.Id), item);
        });

    private async Task ProcessAsyncAsync(string account, string region, string id, AsyncItem item)
    {
        var store = StoreOf(account, region);
        var qualifier = item.Qualifier.Length == 0 ? null : item.Qualifier;
        Resolved resolved;
        try { resolved = store.Read(s => Resolve(s, account, region, item.Function, qualifier, false)); }
        catch (AwsException) { store.Write(s => s.Delete("async", id)); return; }
        var eic = store.Read(s => s.Get<EventInvokeConfig>("eic", $"{item.Function}/{qualifier ?? "$LATEST"}"));
        var retries = eic?.MaximumRetryAttempts ?? 2;
        var maxAge = eic?.MaximumEventAgeInSeconds ?? 21600;
        var now = _engine.Clock.Now;
        var arn = FunctionArn(account, region, item.Function, qualifier ?? "$LATEST");
        if (now - item.Enqueued > TimeSpan.FromSeconds(maxAge))
        {
            await FinishAsync(account, region, id, item, resolved, eic, arn, "EventAgeExceeded", null, resolved.Version);
            return;
        }
        RunOutcome outcome;
        try { outcome = await RunCoreAsync(account, region, item.Function, qualifier, Encoding.UTF8.GetBytes(item.Payload), item.ClientContext, item.RequestId); }
        catch (AwsException e) when (e.Code is "ServiceException" or "ResourceNotFoundException")
        {
            var failed = new ExecResult { Body = Encoding.UTF8.GetBytes(new JsonObject { ["errorMessage"] = e.Message, ["errorType"] = e.Code }.ToJsonString()), FunctionError = "Unhandled" };
            item.Attempts++;
            if (item.Attempts <= retries) Reschedule(account, region, id, item, TimeSpan.FromSeconds(60 * item.Attempts));
            else await FinishAsync(account, region, id, item, resolved, eic, arn, "RetriesExhausted", failed, resolved.Version);
            return;
        }
        if (outcome.ThrottleReason is not null)
        {
            item.Throttles++;
            Reschedule(account, region, id, item, TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Min(item.Throttles, 6)))));
            return;
        }
        if (outcome.Result!.FunctionError is null)
        {
            store.Write(s => s.Delete("async", id));
            if (eic?.OnSuccess is { } target)
                await SendDestinationAsync(account, region, item.Function, resolved, target, DestinationRecord(item, arn, "Success", item.Attempts + 1, outcome.Result, outcome.Version), item);
            return;
        }
        item.Attempts++;
        if (item.Attempts <= retries) { Reschedule(account, region, id, item, TimeSpan.FromSeconds(60 * item.Attempts)); return; }
        await FinishAsync(account, region, id, item, resolved, eic, arn, "RetriesExhausted", outcome.Result, outcome.Version);
    }

    private async Task FinishAsync(string account, string region, string id, AsyncItem item, Resolved resolved, EventInvokeConfig? eic, string arn, string condition, ExecResult? result, string version)
    {
        StoreOf(account, region).Write(s => s.Delete("async", id));
        // Attempts already counts every failed invocation, so it is the invoke count (at least one).
        var record = DestinationRecord(item, arn, condition, Math.Max(1, item.Attempts), result, version);
        if (eic?.OnFailure is { } target) await SendDestinationAsync(account, region, item.Function, resolved, target, record, item);
        if (resolved.Config.DeadLetterTarget is { } dead) await SendDestinationAsync(account, region, item.Function, resolved, dead, null, item);
    }

    private static JsonObject DestinationRecord(AsyncItem item, string arn, string condition, int attempts, ExecResult? result, string version)
    {
        static JsonNode? Parse(string text) { try { return JsonNode.Parse(text); } catch (JsonException) { return text; } }
        var context = new JsonObject { ["statusCode"] = 200, ["executedVersion"] = version };
        if (result?.FunctionError is { } failure) context["functionError"] = failure;
        var record = new JsonObject
        {
            ["version"] = "1.0", ["timestamp"] = Wire.Iso(DateTimeOffset.UtcNow),
            ["requestContext"] = new JsonObject { ["requestId"] = item.RequestId, ["functionArn"] = arn, ["condition"] = condition, ["approximateInvokeCount"] = attempts },
            ["requestPayload"] = Parse(item.Payload), ["responseContext"] = context,
        };
        if (result is not null) record["responsePayload"] = Parse(Encoding.UTF8.GetString(result.Body));
        return record;
    }

    /// <summary>Delivers a destination record, or the original event when the target is a dead letter queue (record is null).</summary>
    private async Task SendDestinationAsync(string account, string region, string name, Resolved resolved, string target, JsonObject? record, AsyncItem item)
    {
        try
        {
            await _engine.Targets.SendAsync(new TargetDispatcher.Delivery
            {
                TargetArn = target, SourceArn = FunctionArn(account, region, name), SourceService = "lambda",
                Payload = record?.ToJsonString(Wire.Options) ?? item.Payload, Caller = RolePrincipal(account, resolved.Config.Role, name),
            });
        }
        catch (Exception e) when (e is AwsException or InvalidOperationException)
        {
            _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "lambda", "DeliverDestination", region, account, "", "", target, 500, 0, 0, e.Message, []));
        }
    }

    private Principal RolePrincipal(string account, string roleArn, string functionName)
    {
        var roleName = roleArn[(roleArn.LastIndexOf('/') + 1)..];
        var role = _credentials.Account(account).Read(s => s.Get<RoleEntity>("role", roleName));
        return _credentials.ForSession(new SessionKey
        {
            Account = account, Role = roleName, Arn = $"arn:aws:sts::{account}:assumed-role/{roleName}/{functionName}", UserId = (role?.Id ?? "") + ":" + functionName,
        }) ?? Principal.Service("lambda", account);
    }

    // ================================================================ invocation from other services

    /// <summary>Deliveries from queues, topics, rules and destinations. The caller needs a resource policy that allows it.</summary>
    private async Task<string?> TargetAsync(TargetDispatcher.Delivery d, CancellationToken cancel)
    {
        var parts = d.TargetArn.Split(':');
        if (parts.Length < 7 || parts[2] != "lambda" || parts[5] != "function") throw new AwsException("InvalidParameterValue", $"{d.TargetArn} is not a function ARN.");
        var region = parts[3];
        var account = parts[4];
        var name = parts[6];
        var qualifier = parts.Length > 7 ? parts[7] : null;
        if (_engine.Options.IamMode == IamMode.Enforce)
        {
            var policy = StoreOf(account, region).Read(s => s.Get<FunctionPolicy>("policy", PolicyId(name, qualifier)));
            var caller = d.Caller ?? Principal.Service(d.SourceService, account);
            var context = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase) { ["aws:SourceArn"] = [d.SourceArn] };
            if (d.SourceArn.Split(':') is { Length: > 4 } sp && sp[4].Length > 0) context["aws:SourceAccount"] = [sp[4]];
            var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest
            {
                Principal = caller, Action = "lambda:InvokeFunction", Resource = d.TargetArn, ResourceAccount = account, Context = context,
                ResourcePolicy = policy is { Statements.Count: > 0 } ? Policy.Parse("function-policy", PolicyDocument(policy)) : null,
            });
            if (!decision.Allowed) throw AwsException.Denied($"{caller.Arn} is not authorized to perform: lambda:InvokeFunction on resource: {d.TargetArn}");
        }
        if (!d.WaitForResult)
        {
            StoreOf(account, region).Read(s => Resolve(s, account, region, name, qualifier, false));
            Enqueue(account, region, name, qualifier, d.Payload, null, d.SourceArn, _engine.Clock.Now);
            return null;
        }
        var outcome = await RunCoreAsync(account, region, name, qualifier, Encoding.UTF8.GetBytes(d.Payload), null, Guid.NewGuid().ToString());
        if (outcome.ThrottleReason is { } reason) throw Throttled(reason);
        var text = Encoding.UTF8.GetString(outcome.Result!.Body);
        if (outcome.Result.FunctionError is { } failure) throw new AwsException(failure, text, 502);
        return text;
    }

    // ================================================================ provisioned concurrency

    private async Task ReconcileProvisionedAsync()
    {
        var valid = new HashSet<string>(StringComparer.Ordinal);
        var seen = false;
        foreach (var (account, region) in _engine.Stores.Locations("lambda"))
        {
            var store = StoreOf(account, region);
            foreach (var p in store.Read(s => s.List<ProvisionedRecord>("provisioned")))
            {
                seen = true;
                try
                {
                    var r = store.Read(s => Resolve(s, account, region, p.Function, p.Qualifier, false));
                    var spec = BuildSpec(account, region, p.Function, r, FunctionArn(account, region, p.Function, p.Qualifier), true);
                    valid.Add(spec.PoolKey);
                    await _exec.EnsureWarmAsync(spec, p.Requested);
                }
                catch (AwsException) { }
            }
        }
        if (seen || _exec.LiveCount() > 0) _exec.DropStaleWarm(valid);
    }
}
