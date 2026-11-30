using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;
using LocalCloud.Services.Iam;

namespace LocalCloud.Services.Lambda;

// Event source mappings: the engine polls a queue or a table stream and hands batches to a function.
// Configuration is stored; the polling workers are rebuilt from storage, so a restart resumes where it was.

public sealed partial class LambdaService
{
    private sealed record MappingWorker(CancellationTokenSource Stop, Task Run, DateTimeOffset Stamp);

    private readonly ConcurrentDictionary<string, MappingWorker> _workers = new(StringComparer.Ordinal);
    private static readonly TimeSpan MappingTransition = TimeSpan.FromMilliseconds(400);
    private const int MaxPollers = 16;
    private const int BatchPayloadLimit = 5 * 1024 * 1024;

    private void RegisterMappingRoutes()
    {
        Map("POST", "/2015-03-31/event-source-mappings", "CreateEventSourceMapping", CreateMapping);
        Map("GET", "/2015-03-31/event-source-mappings", "ListEventSourceMappings", ListMappings);
        Map("GET", "/2015-03-31/event-source-mappings/{uuid}", "GetEventSourceMapping", GetMapping);
        Map("PUT", "/2015-03-31/event-source-mappings/{uuid}", "UpdateEventSourceMapping", UpdateMapping);
        Map("DELETE", "/2015-03-31/event-source-mappings/{uuid}", "DeleteEventSourceMapping", DeleteMapping);
    }

    private static string MappingArn(string account, string region, string uuid) => $"arn:aws:lambda:{region}:{account}:event-source-mapping:{uuid}";

    // ================================================================ configuration

    private JsonObject MappingNode(string account, string region, EventSourceMapping m)
    {
        var node = new JsonObject
        {
            ["UUID"] = m.Uuid, ["EventSourceMappingArn"] = MappingArn(account, region, m.Uuid), ["EventSourceArn"] = m.SourceArn,
            ["FunctionArn"] = FunctionArn(account, region, m.Function, m.Qualifier.Length == 0 ? null : m.Qualifier),
            ["BatchSize"] = m.BatchSize, ["MaximumBatchingWindowInSeconds"] = m.BatchingWindow, ["LastModified"] = Wire.Epoch(m.LastModified),
            ["LastProcessingResult"] = m.LastProcessingResult, ["State"] = m.State, ["StateTransitionReason"] = m.StateTransitionReason,
        };
        if (m.FilterPatterns.Count > 0)
            node["FilterCriteria"] = new JsonObject { ["Filters"] = new JsonArray(m.FilterPatterns.Select(p => (JsonNode)new JsonObject { ["Pattern"] = p }).ToArray()) };
        if (m.MaximumConcurrency is { } cap) node["ScalingConfig"] = new JsonObject { ["MaximumConcurrency"] = cap };
        if (m.ReportBatchItemFailures) node["FunctionResponseTypes"] = new JsonArray("ReportBatchItemFailures");
        if (m.Kind == "dynamodb")
        {
            node["StartingPosition"] = m.StartingPosition;
            if (m.StartingTimestamp is { } t) node["StartingPositionTimestamp"] = Wire.Epoch(DateTimeOffset.FromUnixTimeMilliseconds(t));
            node["MaximumRetryAttempts"] = m.MaximumRetryAttempts;
            node["MaximumRecordAgeInSeconds"] = m.MaximumRecordAgeInSeconds;
            node["BisectBatchOnFunctionError"] = m.BisectBatchOnFunctionError;
            node["ParallelizationFactor"] = m.ParallelizationFactor;
            if (m.OnFailureDestination is { } d) node["DestinationConfig"] = new JsonObject { ["OnFailure"] = new JsonObject { ["Destination"] = d } };
        }
        return node;
    }

    private static string SourceKind(string arn)
    {
        var parts = arn.Split(':', 6);
        if (parts.Length == 6 && parts[0] == "arn" && parts[2] == "sqs" && parts[5].Length > 0 && !parts[5].Contains('/')) return "sqs";
        if (parts.Length == 6 && parts[2] == "dynamodb" && parts[5].StartsWith("table/", StringComparison.Ordinal) && parts[5].Contains("/stream/", StringComparison.Ordinal)) return "dynamodb";
        if (parts.Length == 6 && parts[2] is "kinesis" or "kafka" or "mq" or "docdb" or "rds") throw AwsException.NotBuilt("lambda", $"event sources of type {parts[2]}: only SQS queues and DynamoDB streams are built");
        throw Invalid($"Invalid event source ARN: {arn}");
    }

    private void ApplyMappingSettings(JsonObject b, EventSourceMapping m, bool create)
    {
        string[] common = ["BatchSize", "MaximumBatchingWindowInSeconds", "FilterCriteria", "Enabled", "FunctionResponseTypes", "ScalingConfig", "FunctionName"];
        string[] stream = ["StartingPosition", "StartingPositionTimestamp", "MaximumRetryAttempts", "MaximumRecordAgeInSeconds", "BisectBatchOnFunctionError", "ParallelizationFactor", "DestinationConfig"];
        RequireObjectKeys(b, "event source mapping", [.. common, .. stream, .. (create ? new[] { "EventSourceArn", "Tags" } : [])]);
        var sqs = m.Kind == "sqs";
        if (sqs) foreach (var k in stream.Where(k => b.ContainsKey(k))) throw Invalid($"Unrecognized option {k} for an SQS event source.");
        if (!sqs && b.ContainsKey("ScalingConfig")) throw Invalid("ScalingConfig applies to SQS event sources only.");
        if (b.Flag("Enabled") is { } enabled) m.Enabled = enabled;
        var fifo = sqs && m.SourceArn.EndsWith(".fifo", StringComparison.Ordinal);
        if (create) m.BatchSize = sqs ? 10 : 100;
        if (Int(b, "BatchSize") is { } size)
        {
            var max = fifo ? 10 : 10000;
            if (size < 1 || size > max) throw Invalid($"Invalid batch size: {size}. The batch size must be between 1 and {max} for this event source.");
            m.BatchSize = size;
        }
        if (Int(b, "MaximumBatchingWindowInSeconds") is { } window)
        {
            if (window < 0 || window > 300) throw Invalid($"Invalid maximum batching window: {window}. It must be between 0 and 300 seconds.");
            if (fifo && window > 0) throw Invalid("A batching window is not supported for FIFO queues.");
            m.BatchingWindow = window;
        }
        if (sqs && m.BatchSize > 10 && m.BatchingWindow == 0)
            throw Invalid("Maximum batch window in seconds must be greater than 0 if maximum batch size is greater than 10.");
        if (b.Object("ScalingConfig") is { } scaling)
        {
            RequireObjectKeys(scaling, "ScalingConfig", "MaximumConcurrency");
            if (Int(scaling, "MaximumConcurrency") is { } cap)
            {
                if (cap < 2 || cap > 1000) throw Invalid($"Invalid maximum concurrency: {cap}. It must be between 2 and 1000.");
                m.MaximumConcurrency = cap;
            }
            else m.MaximumConcurrency = null;
        }
        if (b.ContainsKey("FilterCriteria"))
        {
            m.FilterPatterns = [];
            if (b.Object("FilterCriteria") is { } criteria)
            {
                RequireObjectKeys(criteria, "FilterCriteria", "Filters");
                var filters = criteria.Array("Filters") ?? [];
                if (filters.Count > 5) throw Invalid("A mapping holds at most 5 filters.");
                foreach (var f in filters)
                {
                    var pattern = (f as JsonObject)?.Text("Pattern") ?? throw Invalid("Each filter needs a Pattern.");
                    try { _ = EventPattern.Parse(pattern); }
                    catch (FormatException e) { throw Invalid("Invalid filter pattern: " + e.Message); }
                    m.FilterPatterns.Add(pattern);
                }
            }
        }
        if (b.ContainsKey("FunctionResponseTypes"))
        {
            var types = b.Array("FunctionResponseTypes") ?? [];
            if (types.Any(t => t?.GetValue<string>() != "ReportBatchItemFailures")) throw Invalid("FunctionResponseTypes accepts only ReportBatchItemFailures.");
            m.ReportBatchItemFailures = types.Count > 0;
        }
        if (sqs) return;
        if (create)
        {
            m.StartingPosition = Str(b, "StartingPosition") ?? throw Invalid("StartingPosition is required for a DynamoDB stream.");
            if (m.StartingPosition is not ("TRIM_HORIZON" or "LATEST" or "AT_TIMESTAMP")) throw Invalid($"Value '{m.StartingPosition}' at 'startingPosition' failed to satisfy constraint: Member must satisfy enum value set: [AT_TIMESTAMP, LATEST, TRIM_HORIZON]");
            if (m.StartingPosition == "AT_TIMESTAMP")
                m.StartingTimestamp = b.Double("StartingPositionTimestamp") is { } ts ? (long)(ts * 1000) : throw Invalid("StartingPositionTimestamp is required for AT_TIMESTAMP.");
        }
        else if (b.ContainsKey("StartingPosition") || b.ContainsKey("StartingPositionTimestamp")) throw Invalid("The starting position cannot be changed after the mapping is created.");
        if (Int(b, "MaximumRetryAttempts") is { } retries)
        {
            if (retries < -1 || retries > 10000) throw Invalid("MaximumRetryAttempts must be between -1 and 10000.");
            m.MaximumRetryAttempts = retries;
        }
        if (Int(b, "MaximumRecordAgeInSeconds") is { } age)
        {
            if (age != -1 && (age < 60 || age > 604800)) throw Invalid("MaximumRecordAgeInSeconds must be -1 or between 60 and 604800.");
            m.MaximumRecordAgeInSeconds = age;
        }
        if (b.Flag("BisectBatchOnFunctionError") is { } bisect) m.BisectBatchOnFunctionError = bisect;
        if (Int(b, "ParallelizationFactor") is { } factor)
        {
            if (factor < 1 || factor > 10) throw Invalid("ParallelizationFactor must be between 1 and 10.");
            if (factor > 1) throw AwsException.NotBuilt("lambda", "ParallelizationFactor above 1: a stream here has one shard that one worker reads in order");
            m.ParallelizationFactor = factor;
        }
        if (b.ContainsKey("DestinationConfig"))
        {
            var destinations = b.Object("DestinationConfig") ?? [];
            RequireObjectKeys(destinations, "DestinationConfig", "OnFailure");
            m.OnFailureDestination = destinations.Object("OnFailure")?.Text("Destination");
        }
    }

    private bool RoleAllows(string account, string role, string function, string action, string resource)
    {
        if (_engine.Options.IamMode != IamMode.Enforce) return true;
        var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest
        {
            Principal = RolePrincipal(account, role, function), Action = action, Resource = resource, ResourceAccount = account,
            Context = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase),
        });
        return decision.Allowed;
    }

    private bool SourceAllowed(string account, string role, string function, string kind, string sourceArn) => kind == "sqs"
        ? new[] { "sqs:ReceiveMessage", "sqs:DeleteMessage", "sqs:GetQueueAttributes" }.All(a => RoleAllows(account, role, function, a, sourceArn))
        : new[] { "dynamodb:GetRecords", "dynamodb:GetShardIterator", "dynamodb:DescribeStream", "dynamodb:ListStreams" }.All(a => RoleAllows(account, role, function, a, sourceArn));

    private async Task CreateMapping(AwsContext c, Dictionary<string, string> args)
    {
        var b = c.Json;
        var (name, qualifier) = ParseFunction(c, Str(b, "FunctionName") ?? throw Invalid("FunctionName is required."));
        var source = Str(b, "EventSourceArn") ?? throw Invalid("EventSourceArn is required.");
        var kind = SourceKind(source);
        c.Authorize("lambda:CreateEventSourceMapping", FunctionArn(c.AccountId, c.Region, name, qualifier));
        var parts = source.Split(':');
        if (parts[3] != c.Region || parts[4] != c.AccountId) throw Invalid($"The event source {source} must be in the same region and account as the function.");
        var m = new EventSourceMapping
        {
            Uuid = Guid.NewGuid().ToString(), Function = name, Qualifier = qualifier ?? "", SourceArn = source, Kind = kind, State = "Creating",
            LastModified = c.Now, ReadyAt = c.Now + MappingTransition,
        };
        ApplyMappingSettings(b, m, true);
        var exists = kind == "sqs"
            ? (_engine.Shared<IQueueAccess>() ?? throw AwsException.NotBuilt("lambda", "SQS event sources: the SQS service is not connected")).Exists(source)
            : (_engine.Shared<IStreamAccess>() ?? throw AwsException.NotBuilt("lambda", "DynamoDB stream event sources: the DynamoDB service is not connected")).EnabledStreams(c.AccountId, c.Region).Contains(source, StringComparer.Ordinal);
        if (!exists) throw Invalid(kind == "sqs" ? $"Error occurred while ReceiveMessage. SQS Error Code: AWS.SimpleQueueService.NonExistentQueue. SQS Error Message: The specified queue does not exist." : $"Stream not found: {source}");
        var resolved = c.Store().Read(s => Resolve(s, c.AccountId, c.Region, name, qualifier, false));
        if (!SourceAllowed(c.AccountId, resolved.Config.Role, name, kind, source))
            throw Invalid(kind == "sqs" ? "The provided execution role does not have permissions to call ReceiveMessage on SQS" : $"Cannot access stream {source}. Please ensure the role can perform the GetRecords, GetShardIterator, DescribeStream, and ListStreams Actions on your stream in IAM.");
        if (!m.Enabled) m.State = "Creating";
        if (kind == "dynamodb" && m.StartingPosition == "LATEST")
            c.Store().Write(s => s.Put("esmpos", m.Uuid, new ShardCheckpoint { Position = _engine.Shared<IStreamAccess>()!.LastSequence(c.AccountId, c.Region, source).ToString(CultureInfo.InvariantCulture) }));
        c.Store().Write(s =>
        {
            var duplicate = s.List<EventSourceMapping>("esm").FirstOrDefault(x => x.Function == name && x.Qualifier == m.Qualifier && x.SourceArn == source && x.State != "Deleting");
            if (duplicate is not null)
                throw Conflict($"An event source mapping with event source ({source}) and function ({FunctionArn(c.AccountId, c.Region, name, qualifier)}) already exists. Please update or delete the existing mapping with UUID {duplicate.Uuid}");
            s.Put("esm", m.Uuid, m);
        });
        await Reply(c, MappingNode(c.AccountId, c.Region, m), 202);
    }

    private EventSourceMapping Load(AwsContext c, string uuid)
    {
        if (!Guid.TryParse(uuid, out _)) throw Invalid($"1 validation error detected: Value '{uuid}' at 'uuid' failed to satisfy constraint: Member must satisfy regular expression pattern: [a-f0-9]{{8}}-[a-f0-9]{{4}}-[a-f0-9]{{4}}-[a-f0-9]{{4}}-[a-f0-9]{{12}}");
        return c.Store().Read(s => s.Get<EventSourceMapping>("esm", uuid)) ?? throw Missing($"The resource you requested does not exist.");
    }

    private Task GetMapping(AwsContext c, Dictionary<string, string> args)
    {
        var m = Load(c, args["uuid"]);
        c.Authorize("lambda:GetEventSourceMapping", MappingArn(c.AccountId, c.Region, m.Uuid));
        return Reply(c, MappingNode(c.AccountId, c.Region, m));
    }

    private Task ListMappings(AwsContext c, Dictionary<string, string> args)
    {
        c.Authorize("lambda:ListEventSourceMappings", "*");
        var q = c.Http.Request.Query;
        string? function = null, qualifier = null;
        if (q["FunctionName"].ToString() is { Length: > 0 } fn) (function, qualifier) = ParseFunction(c, fn);
        var sourceFilter = q["EventSourceArn"].ToString();
        var all = c.Store().Read(s => s.List<EventSourceMapping>("esm")).Where(m => function is null || (m.Function == function && (qualifier is null || m.Qualifier == qualifier)))
            .Where(m => sourceFilter.Length == 0 || m.SourceArn == sourceFilter).OrderBy(m => m.Uuid, StringComparer.Ordinal).ToList();
        var (page, next) = Page(all, m => m.Uuid, Marker(c), MaxItems(c, 100, 100));
        var body = new JsonObject { ["EventSourceMappings"] = new JsonArray(page.Select(m => (JsonNode)MappingNode(c.AccountId, c.Region, m)).ToArray()) };
        if (next is not null) body["NextMarker"] = next;
        return Reply(c, body);
    }

    private Task UpdateMapping(AwsContext c, Dictionary<string, string> args)
    {
        var uuid = Load(c, args["uuid"]).Uuid;
        c.Authorize("lambda:UpdateEventSourceMapping", MappingArn(c.AccountId, c.Region, uuid));
        var b = c.Json;
        var updated = c.Store().Write(s =>
        {
            var m = s.Get<EventSourceMapping>("esm", uuid) ?? throw Missing("The resource you requested does not exist.");
            if (m.State == "Deleting") throw new AwsException("ResourceInUseException", $"Cannot update the event source mapping because it is in use. State: Deleting", 400);
            var wasEnabled = m.Enabled;
            if (Str(b, "FunctionName") is { } fn)
            {
                var (name, qualifier) = ParseFunction(c, fn);
                _ = Resolve(s, c.AccountId, c.Region, name, qualifier, false);
                m.Function = name;
                m.Qualifier = qualifier ?? "";
            }
            ApplyMappingSettings(b, m, false);
            var now = c.Now;
            m.LastModified = now;
            m.ReadyAt = now + MappingTransition;
            m.State = m.Enabled == wasEnabled ? "Updating" : m.Enabled ? "Enabling" : "Disabling";
            m.StateTransitionReason = "User action";
            s.Put("esm", uuid, m);
            return m;
        });
        return Reply(c, MappingNode(c.AccountId, c.Region, updated), 202);
    }

    private Task DeleteMapping(AwsContext c, Dictionary<string, string> args)
    {
        var uuid = Load(c, args["uuid"]).Uuid;
        c.Authorize("lambda:DeleteEventSourceMapping", MappingArn(c.AccountId, c.Region, uuid));
        var deleted = c.Store().Write(s =>
        {
            var m = s.Get<EventSourceMapping>("esm", uuid) ?? throw Missing("The resource you requested does not exist.");
            if (m.State == "Deleting") throw new AwsException("ResourceInUseException", "Cannot delete the event source mapping because it is in use. State: Deleting", 400);
            m.State = "Deleting";
            m.StateTransitionReason = "User action";
            m.LastModified = c.Now;
            m.DeleteAt = c.Now + MappingTransition;
            s.Put("esm", uuid, m);
            return m;
        });
        return Reply(c, MappingNode(c.AccountId, c.Region, deleted), 202);
    }

    // ================================================================ workers

    private async Task ReconcileMappingsAsync()
    {
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (account, region) in _engine.Stores.Locations("lambda"))
        {
            var store = StoreOf(account, region);
            var now = _engine.Clock.Now;
            foreach (var seen in store.Read(s => s.List<EventSourceMapping>("esm")))
            {
                var m = seen;
                if (m.State == "Deleting" && m.DeleteAt is { } at && now >= at)
                {
                    store.Write(s => { s.Delete("esm", m.Uuid); s.Delete("esmpos", m.Uuid); });
                    continue;
                }
                if (m.State is "Creating" or "Enabling" or "Disabling" or "Updating" && now >= m.ReadyAt)
                {
                    store.Write(s =>
                    {
                        if (s.Get<EventSourceMapping>("esm", m.Uuid) is { } fresh && fresh.State == m.State && fresh.LastModified == m.LastModified)
                        {
                            fresh.State = fresh.Enabled ? "Enabled" : "Disabled";
                            fresh.StateTransitionReason = "User action";
                            s.Put("esm", m.Uuid, fresh);
                            m = fresh;
                        }
                    });
                }
                var key = $"{account}/{region}/{m.Uuid}";
                if (m.Enabled && m.State is "Enabled" or "Updating")
                {
                    live.Add(key);
                    if (_workers.TryGetValue(key, out var existing) && existing.Stamp == m.LastModified && !existing.Run.IsCompleted) continue;
                    if (_workers.TryRemove(key, out var old)) await old.Stop.CancelAsync();
                    var stop = new CancellationTokenSource();
                    var snapshot = m;
                    _workers[key] = new MappingWorker(stop, Task.Run(() => RunMappingAsync(account, region, snapshot, stop.Token)), m.LastModified);
                }
            }
        }
        foreach (var key in _workers.Keys.Where(k => !live.Contains(k)).ToList())
            if (_workers.TryRemove(key, out var gone)) await gone.Stop.CancelAsync();
    }

    private async Task StopMappingsAsync()
    {
        var all = _workers.ToArray();
        _workers.Clear();
        foreach (var (_, w) in all) await w.Stop.CancelAsync();
        try { await Task.WhenAll(all.Select(w => w.Value.Run)).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (Exception e) when (e is TimeoutException or OperationCanceledException or AwsException) { }
    }

    private void SetResult(string account, string region, string uuid, string result)
    {
        try
        {
            StoreOf(account, region).Write(s =>
            {
                if (s.Get<EventSourceMapping>("esm", uuid) is { } m && m.LastProcessingResult != result)
                {
                    m.LastProcessingResult = result;
                    s.Put("esm", uuid, m);
                }
            });
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException or IOException) { }
    }

    private async Task RunMappingAsync(string account, string region, EventSourceMapping m, CancellationToken stop)
    {
        try
        {
            if (m.Kind == "sqs") await RunSqsAsync(account, region, m, stop);
            else await RunStreamAsync(account, region, m, stop);
        }
        catch (OperationCanceledException) { }
        catch (Exception e) when (e is AwsException or Microsoft.Data.Sqlite.SqliteException or ObjectDisposedException or IOException)
        {
            _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "lambda", "EventSourceMapping", region, account, "", "", m.Uuid, 500, 0, 0, e.Message, []));
        }
    }

    private static async Task DelayAsync(TimeSpan time, CancellationToken stop)
    {
        try { await Task.Delay(time, stop); }
        catch (OperationCanceledException) { }
    }

    private string? RoleOf(string account, string region, EventSourceMapping m)
    {
        try { return StoreOf(account, region).Read(s => Resolve(s, account, region, m.Function, m.Qualifier.Length == 0 ? null : m.Qualifier, false)).Config.Role; }
        catch (AwsException) { return null; }
    }

    // ---------------------------------------------------------------- SQS

    /// <summary>
    /// One collector builds batches (so a batching window gathers messages from the whole queue) and hands each to a delivery
    /// that runs beside the others. The number of deliveries at once is the maximum concurrency, or five when none is set,
    /// and one for a FIFO queue so its order holds.
    /// </summary>
    private async Task RunSqsAsync(string account, string region, EventSourceMapping m, CancellationToken stop)
    {
        var access = _engine.Shared<IQueueAccess>() ?? throw AwsException.NotBuilt("lambda", "SQS event sources");
        var patterns = m.FilterPatterns.Select(EventPattern.Parse).ToList();
        var fifo = m.SourceArn.EndsWith(".fifo", StringComparison.Ordinal);
        var slots = new SemaphoreSlim(fifo ? 1 : m.MaximumConcurrency ?? 5);
        var running = new ConcurrentDictionary<Task, byte>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await slots.WaitAsync(stop);
                var handedOver = false;
                try
                {
                    var batch = await CollectBatchAsync(account, region, m, access, stop);
                    if (batch is null || batch.Count == 0) continue;
                    handedOver = true;
                    var delivery = Task.Run(async () =>
                    {
                        try { await DeliverQueueBatchAsync(account, region, m, access, patterns, batch, stop); }
                        catch (OperationCanceledException) { }
                        catch (AwsException e) { SetResult(account, region, m.Uuid, "PROBLEM: " + e.Message); }
                        finally { slots.Release(); }
                    });
                    running[delivery] = 0;
                    _ = delivery.ContinueWith(t => running.TryRemove(t, out _), TaskScheduler.Default);
                }
                finally { if (!handedOver) slots.Release(); }
            }
        }
        finally
        {
            try { await Task.WhenAll(running.Keys).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException) { }
        }
    }

    private async Task<List<QueueMessage>?> CollectBatchAsync(string account, string region, EventSourceMapping m, IQueueAccess access, CancellationToken stop)
    {
        try
        {
            if (RoleOf(account, region, m) is not { } role) { SetResult(account, region, m.Uuid, "PROBLEM: The function does not exist."); await DelayAsync(TimeSpan.FromSeconds(1), stop); return null; }
            if (!SourceAllowed(account, role, m.Function, "sqs", m.SourceArn))
            {
                SetResult(account, region, m.Uuid, "PROBLEM: The provided execution role does not have permissions to call ReceiveMessage on SQS");
                await DelayAsync(TimeSpan.FromSeconds(2), stop);
                return null;
            }
            var batch = new List<QueueMessage>(await access.ReceiveAsync(m.SourceArn, Math.Min(10, m.BatchSize), TimeSpan.FromSeconds(1), null, stop));
            if (batch.Count == 0) return null;
            var timer = Stopwatch.StartNew();
            var window = TimeSpan.FromSeconds(m.BatchingWindow);
            long bytes = batch.Sum(x => (long)x.Body.Length);
            while (batch.Count < m.BatchSize && bytes < BatchPayloadLimit && !stop.IsCancellationRequested)
            {
                var remaining = window - timer.Elapsed;
                if (m.BatchingWindow > 0 && remaining <= TimeSpan.Zero) break;
                var more = await access.ReceiveAsync(m.SourceArn, Math.Min(10, m.BatchSize - batch.Count), m.BatchingWindow > 0 ? TimeSpan.FromMilliseconds(Math.Min(1000, remaining.TotalMilliseconds)) : TimeSpan.Zero, null, stop);
                if (more.Count == 0 && m.BatchingWindow == 0) break;
                batch.AddRange(more);
                bytes += more.Sum(x => (long)x.Body.Length);
            }
            return batch;
        }
        catch (AwsException e)
        {
            SetResult(account, region, m.Uuid, "PROBLEM: " + e.Message);
            await DelayAsync(TimeSpan.FromSeconds(1), stop);
            return null;
        }
    }

    private static JsonObject QueueRecord(QueueMessage q, string arn, string region)
    {
        var attributes = new JsonObject
        {
            ["ApproximateReceiveCount"] = q.ReceiveCount.ToString(CultureInfo.InvariantCulture), ["SentTimestamp"] = q.SentAt.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
            ["SenderId"] = "AIDAIENQZJOLO23YVJ4VO", ["ApproximateFirstReceiveTimestamp"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture),
        };
        if (q.GroupId is not null) attributes["MessageGroupId"] = q.GroupId;
        if (q.DeduplicationId is not null) attributes["MessageDeduplicationId"] = q.DeduplicationId;
        var message = new JsonObject();
        foreach (var (name, (type, value)) in q.Attributes)
        {
            var node = new JsonObject { ["stringListValues"] = new JsonArray(), ["binaryListValues"] = new JsonArray(), ["dataType"] = type };
            if (type.StartsWith("Binary", StringComparison.Ordinal)) node["binaryValue"] = value; else node["stringValue"] = value;
            message[name] = node;
        }
        return new JsonObject
        {
            ["messageId"] = q.MessageId, ["receiptHandle"] = q.ReceiptHandle, ["body"] = q.Body, ["attributes"] = attributes, ["messageAttributes"] = message,
            ["md5OfBody"] = q.BodyMd5, ["eventSource"] = "aws:sqs", ["eventSourceARN"] = arn, ["awsRegion"] = region,
        };
    }

    /// <summary>The record as a filter sees it: the body is parsed when it is JSON, so patterns can look inside it.</summary>
    private static JsonObject FilterView(JsonObject record)
    {
        var copy = (JsonObject)record.DeepClone();
        if (copy["body"] is JsonValue v && v.GetValueKind() == JsonValueKind.String)
        {
            try { if (JsonNode.Parse(v.GetValue<string>()) is { } parsed) copy["body"] = parsed; }
            catch (JsonException) { }
        }
        return copy;
    }

    private async Task DeliverQueueBatchAsync(string account, string region, EventSourceMapping m, IQueueAccess access, List<EventPattern> patterns, List<QueueMessage> batch, CancellationToken stop)
    {
        var records = batch.Select(q => (Message: q, Record: QueueRecord(q, m.SourceArn, region))).ToList();
        if (patterns.Count > 0)
        {
            var dropped = records.Where(r => !EventPattern.MatchesAny(patterns, FilterView(r.Record))).ToList();
            foreach (var (message, _) in dropped) TryDelete(access, m.SourceArn, message.ReceiptHandle);
            records = records.Except(dropped).ToList();
            if (records.Count == 0) return;
        }
        var payload = new JsonObject { ["Records"] = new JsonArray(records.Select(r => (JsonNode)r.Record.DeepClone()).ToArray()) };
        RunOutcome outcome;
        try { outcome = await RunCoreAsync(account, region, m.Function, m.Qualifier.Length == 0 ? null : m.Qualifier, Encoding.UTF8.GetBytes(payload.ToJsonString(Wire.Options)), null, Guid.NewGuid().ToString()); }
        catch (AwsException e)
        {
            SetResult(account, region, m.Uuid, "PROBLEM: " + e.Message);
            await DelayAsync(TimeSpan.FromSeconds(1), stop);
            return;
        }
        if (outcome.ThrottleReason is not null)
        {
            SetResult(account, region, m.Uuid, "PROBLEM: Function throttled");
            await DelayAsync(TimeSpan.FromSeconds(1), stop);
            return;
        }
        var result = outcome.Result!;
        if (result.FunctionError is not null)
        {
            // The messages stay in flight and come back after the visibility timeout, which is what lets the queue count receives and redrive them.
            SetResult(account, region, m.Uuid, "PROBLEM: Function call failed");
            return;
        }
        var failed = new HashSet<string>(StringComparer.Ordinal);
        if (m.ReportBatchItemFailures && !ReadBatchFailures(result.Body, records.Select(r => r.Message.MessageId).ToHashSet(StringComparer.Ordinal), "itemIdentifier", out failed))
        {
            SetResult(account, region, m.Uuid, "PROBLEM: Function call failed. The batch item failure response was not valid.");
            return;
        }
        foreach (var (message, _) in records)
            if (!failed.Contains(message.MessageId)) TryDelete(access, m.SourceArn, message.ReceiptHandle);
        SetResult(account, region, m.Uuid, failed.Count > 0 ? "PROBLEM: Partial batch failure" : "OK");
    }

    private static void TryDelete(IQueueAccess access, string arn, string handle)
    {
        try { access.Delete(arn, handle); }
        catch (AwsException) { }
    }

    /// <summary>Reads {"batchItemFailures":[{"itemIdentifier":"..."}]}. No body, null or an empty list means every item succeeded; an unknown or malformed identifier makes the response invalid.</summary>
    private static bool ReadBatchFailures(byte[] body, HashSet<string> known, string field, out HashSet<string> failures)
    {
        failures = new HashSet<string>(StringComparer.Ordinal);
        JsonNode? node;
        try { node = JsonNode.Parse(body); }
        catch (JsonException) { return true; }
        if (node is not JsonObject o || o["batchItemFailures"] is null) return true;
        if (o["batchItemFailures"] is not JsonArray list) return false;
        foreach (var item in list)
        {
            if (item is not JsonObject entry || entry[field] is not JsonValue v || v.GetValueKind() != JsonValueKind.String) return false;
            var id = v.GetValue<string>();
            if (id.Length == 0 || !known.Contains(id)) return false;
            failures.Add(id);
        }
        return true;
    }

    // ---------------------------------------------------------------- streams

    private static string SequenceText(JsonObject record) => record["dynamodb"]!["SequenceNumber"]!.GetValue<string>();

    private static long SequenceOf(JsonObject record) => long.Parse(SequenceText(record), CultureInfo.InvariantCulture);

    private long LoadPosition(string account, string region, EventSourceMapping m, IStreamAccess access)
    {
        if (StoreOf(account, region).Read(s => s.Get<ShardCheckpoint>("esmpos", m.Uuid)) is { } saved) return long.Parse(saved.Position, CultureInfo.InvariantCulture);
        long position = 0;
        if (m.StartingPosition == "AT_TIMESTAMP" && m.StartingTimestamp is { } at)
        {
            var seconds = at / 1000d;
            while (true)
            {
                var page = access.Read(account, region, m.SourceArn, position, 500);
                var older = page.Records.TakeWhile(r => r["dynamodb"]?["ApproximateCreationDateTime"]?.GetValue<double>() < seconds).ToList();
                if (older.Count == 0) break;
                position = SequenceOf(older[^1]);
                if (older.Count < page.Records.Count) break;
            }
        }
        SavePosition(account, region, m, position);
        return position;
    }

    private void SavePosition(string account, string region, EventSourceMapping m, long position) =>
        StoreOf(account, region).Write(s => s.Put("esmpos", m.Uuid, new ShardCheckpoint { Position = position.ToString(CultureInfo.InvariantCulture) }));

    private async Task RunStreamAsync(string account, string region, EventSourceMapping m, CancellationToken stop)
    {
        var access = _engine.Shared<IStreamAccess>() ?? throw AwsException.NotBuilt("lambda", "DynamoDB stream event sources");
        var patterns = m.FilterPatterns.Select(EventPattern.Parse).ToList();
        var position = LoadPosition(account, region, m, access);
        Stopwatch? waiting = null;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (RoleOf(account, region, m) is not { } role) { SetResult(account, region, m.Uuid, "PROBLEM: The function does not exist."); await DelayAsync(TimeSpan.FromSeconds(1), stop); continue; }
                if (!SourceAllowed(account, role, m.Function, "dynamodb", m.SourceArn))
                {
                    SetResult(account, region, m.Uuid, $"PROBLEM: Cannot access stream {m.SourceArn}. Please ensure the role can perform the GetRecords, GetShardIterator, DescribeStream, and ListStreams Actions on your stream in IAM.");
                    await DelayAsync(TimeSpan.FromSeconds(2), stop);
                    continue;
                }
                var read = access.Read(account, region, m.SourceArn, position, Math.Min(m.BatchSize, 10000));
                if (read.Records.Count == 0) { waiting = null; await DelayAsync(TimeSpan.FromMilliseconds(150), stop); continue; }
                if (m.BatchingWindow > 0 && read.Records.Count < m.BatchSize)
                {
                    waiting ??= Stopwatch.StartNew();
                    if (waiting.Elapsed < TimeSpan.FromSeconds(m.BatchingWindow)) { await DelayAsync(TimeSpan.FromMilliseconds(150), stop); continue; }
                }
                waiting = null;
                var last = SequenceOf(read.Records[^1]);
                var matched = read.Records.Where(r => EventPattern.MatchesAny(patterns, r)).Select(r => (Seq: SequenceOf(r), Record: r)).ToList();
                if (matched.Count > 0)
                {
                    var resolved = await DeliverStreamAsync(account, region, m, matched, stop);
                    if (resolved is null) return;
                    last = Math.Max(last, resolved.Value);
                }
                position = last;
                SavePosition(account, region, m, position);
            }
            catch (OperationCanceledException) { return; }
            catch (AwsException e)
            {
                SetResult(account, region, m.Uuid, "PROBLEM: " + e.Message);
                await DelayAsync(TimeSpan.FromSeconds(1), stop);
            }
        }
    }

    /// <summary>Invokes with a batch of stream records until it is resolved, by success, by exhausted retries or by age. Returns the last sequence number that is settled, or null when stopped.</summary>
    private async Task<long?> DeliverStreamAsync(string account, string region, EventSourceMapping m, List<(long Seq, JsonObject Record)> records, CancellationToken stop)
    {
        var attempts = 0;
        var qualifier = m.Qualifier.Length == 0 ? null : m.Qualifier;
        while (!stop.IsCancellationRequested)
        {
            if (m.MaximumRecordAgeInSeconds >= 0)
            {
                var cutoff = _engine.Clock.Now.ToUnixTimeMilliseconds() / 1000d - m.MaximumRecordAgeInSeconds;
                var expired = records.Where(r => r.Record["dynamodb"]?["ApproximateCreationDateTime"]?.GetValue<double>() < cutoff).ToList();
                if (expired.Count > 0)
                {
                    await SendStreamFailureAsync(account, region, m, expired, "RecordAgeExceeded", attempts, null);
                    records = records.Except(expired).ToList();
                    if (records.Count == 0) return expired[^1].Seq;
                }
            }
            var payload = new JsonObject { ["Records"] = new JsonArray(records.Select(r => (JsonNode)r.Record.DeepClone()).ToArray()) };
            RunOutcome outcome;
            try { outcome = await RunCoreAsync(account, region, m.Function, qualifier, Encoding.UTF8.GetBytes(payload.ToJsonString(Wire.Options)), null, Guid.NewGuid().ToString()); }
            catch (AwsException e)
            {
                SetResult(account, region, m.Uuid, "PROBLEM: " + e.Message);
                await DelayAsync(TimeSpan.FromSeconds(1), stop);
                continue;
            }
            if (outcome.ThrottleReason is not null) { SetResult(account, region, m.Uuid, "PROBLEM: Function throttled"); await DelayAsync(TimeSpan.FromSeconds(1), stop); continue; }
            var result = outcome.Result!;
            var failedRecords = new List<(long Seq, JsonObject Record)>();
            string? error = null;
            if (result.FunctionError is not null) { failedRecords = records; error = result.FunctionError; }
            else if (m.ReportBatchItemFailures)
            {
                if (!ReadBatchFailures(result.Body, records.Select(r => SequenceText(r.Record)).ToHashSet(StringComparer.Ordinal), "itemIdentifier", out var failed))
                { failedRecords = records; error = "Unhandled"; }
                else if (failed.Count > 0)
                {
                    var lowest = failed.Min(f => long.Parse(f, CultureInfo.InvariantCulture));
                    failedRecords = records.Where(r => r.Seq >= lowest).ToList();
                    error = "Unhandled";
                }
            }
            if (error is null) { SetResult(account, region, m.Uuid, "OK"); return records[^1].Seq; }
            SetResult(account, region, m.Uuid, "PROBLEM: Function call failed");
            if (failedRecords.Count < records.Count) { records = failedRecords; attempts = 0; }
            attempts++;
            if (m.BisectBatchOnFunctionError && records.Count > 1)
            {
                var half = records.Count / 2;
                var left = await DeliverStreamAsync(account, region, m, records[..half], stop);
                if (left is null) return null;
                return await DeliverStreamAsync(account, region, m, records[half..], stop);
            }
            if (m.MaximumRetryAttempts >= 0 && attempts > m.MaximumRetryAttempts)
            {
                await SendStreamFailureAsync(account, region, m, records, "RetryAttemptsExhausted", attempts, result);
                return records[^1].Seq;
            }
            await DelayAsync(TimeSpan.FromMilliseconds(Math.Min(5000, 200 * Math.Pow(2, Math.Min(attempts, 5)))), stop);
        }
        return null;
    }

    private async Task SendStreamFailureAsync(string account, string region, EventSourceMapping m, List<(long Seq, JsonObject Record)> records, string condition, int attempts, ExecResult? result)
    {
        if (m.OnFailureDestination is not { } target) return;
        var first = records[0].Record["dynamodb"]?["ApproximateCreationDateTime"]?.GetValue<double>() ?? 0;
        var lastTime = records[^1].Record["dynamodb"]?["ApproximateCreationDateTime"]?.GetValue<double>() ?? 0;
        var context = new JsonObject { ["statusCode"] = 200 };
        if (result?.FunctionError is { } failure) context["functionError"] = failure;
        var record = new JsonObject
        {
            ["version"] = "1.0", ["timestamp"] = Wire.Iso(_engine.Clock.Now),
            ["requestContext"] = new JsonObject
            {
                ["requestId"] = Guid.NewGuid().ToString(), ["functionArn"] = FunctionArn(account, region, m.Function, m.Qualifier.Length == 0 ? null : m.Qualifier),
                ["condition"] = condition, ["approximateInvokeCount"] = attempts,
            },
            ["responseContext"] = context,
            ["DDBStreamBatchInfo"] = new JsonObject
            {
                ["shardId"] = "shardId-000000000000-00000000", ["startSequenceNumber"] = SequenceText(records[0].Record), ["endSequenceNumber"] = SequenceText(records[^1].Record),
                ["approximateArrivalOfFirstRecord"] = Wire.Iso(DateTimeOffset.FromUnixTimeMilliseconds((long)(first * 1000))), ["approximateArrivalOfLastRecord"] = Wire.Iso(DateTimeOffset.FromUnixTimeMilliseconds((long)(lastTime * 1000))),
                ["batchSize"] = records.Count, ["streamArn"] = m.SourceArn,
            },
        };
        var resolved = StoreOf(account, region).Read(s => Resolve(s, account, region, m.Function, m.Qualifier.Length == 0 ? null : m.Qualifier, false));
        await SendDestinationAsync(account, region, m.Function, resolved, target, record, new AsyncItem { Payload = record.ToJsonString(Wire.Options) });
    }
}
