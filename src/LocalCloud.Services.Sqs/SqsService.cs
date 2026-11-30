using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.Sqs;

/// <summary>The queue service: JSON and Query protocols over one set of operations.</summary>
public sealed partial class SqsService : IAwsService, IBackgroundWork
{
    internal const string Schema = """
        CREATE TABLE IF NOT EXISTS messages(
          seq INTEGER PRIMARY KEY AUTOINCREMENT, queue TEXT NOT NULL, id TEXT NOT NULL, body TEXT NOT NULL, md5 TEXT NOT NULL,
          attrs TEXT, attrs_md5 TEXT, trace TEXT, trace_md5 TEXT, grp TEXT, dedup TEXT, sender TEXT NOT NULL,
          sent INTEGER NOT NULL, visible INTEGER NOT NULL, receives INTEGER NOT NULL DEFAULT 0, first_received INTEGER, handle TEXT, source TEXT);
        CREATE INDEX IF NOT EXISTS messages_visible ON messages(queue, visible);
        CREATE INDEX IF NOT EXISTS messages_handle ON messages(handle);
        CREATE INDEX IF NOT EXISTS messages_id ON messages(queue, id);
        CREATE TABLE IF NOT EXISTS dedup(queue TEXT NOT NULL, key TEXT NOT NULL, id TEXT NOT NULL, seq INTEGER NOT NULL, until INTEGER NOT NULL, PRIMARY KEY(queue, key)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS attempts(queue TEXT NOT NULL, attempt TEXT NOT NULL, until INTEGER NOT NULL, handles TEXT NOT NULL, PRIMARY KEY(queue, attempt)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS moves(
          handle TEXT PRIMARY KEY, source TEXT NOT NULL, destination TEXT, rate INTEGER, status TEXT NOT NULL, moved INTEGER NOT NULL,
          total INTEGER NOT NULL, reason TEXT, started INTEGER NOT NULL) WITHOUT ROWID;
        """;

    private readonly EngineServices _engine;
    private readonly QueueSignals _signals = new();
    private readonly Dictionary<string, Func<AwsContext, JsonObject, Task<JsonObject>>> _operations;

    public SqsService(EngineServices engine)
    {
        _engine = engine;
        engine.Clock.Moved += _signals.PulseAll;
        engine.Share<IQueueAccess>(new SqsQueueAccess(this));
        engine.Targets.Register("sqs", DeliverAsync);
        _operations = new(StringComparer.Ordinal)
        {
            ["CreateQueue"] = Sync(CreateQueue),
            ["DeleteQueue"] = Sync(DeleteQueue),
            ["ListQueues"] = Sync(ListQueues),
            ["GetQueueUrl"] = Sync(GetQueueUrl),
            ["GetQueueAttributes"] = Sync(GetQueueAttributes),
            ["SetQueueAttributes"] = Sync(SetQueueAttributes),
            ["PurgeQueue"] = Sync(PurgeQueue),
            ["AddPermission"] = Sync(AddPermission),
            ["RemovePermission"] = Sync(RemovePermission),
            ["TagQueue"] = Sync(TagQueue),
            ["UntagQueue"] = Sync(UntagQueue),
            ["ListQueueTags"] = Sync(ListQueueTags),
            ["SendMessage"] = Sync(SendMessage),
            ["SendMessageBatch"] = Sync(SendMessageBatch),
            ["ReceiveMessage"] = ReceiveMessage,
            ["DeleteMessage"] = Sync(DeleteMessage),
            ["DeleteMessageBatch"] = Sync(DeleteMessageBatch),
            ["ChangeMessageVisibility"] = Sync(ChangeMessageVisibility),
            ["ChangeMessageVisibilityBatch"] = Sync(ChangeMessageVisibilityBatch),
            ["ListDeadLetterSourceQueues"] = Sync(ListDeadLetterSourceQueues),
            ["StartMessageMoveTask"] = Sync(StartMessageMoveTask),
            ["ListMessageMoveTasks"] = Sync(ListMessageMoveTasks),
            ["CancelMessageMoveTask"] = Sync(CancelMessageMoveTask),
        };
    }

    public string Name => "sqs";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Json, WireProtocol.Query];
    public IReadOnlyList<string> Targets { get; } = ["AmazonSQS"];
    public string XmlNamespace => "http://queue.amazonaws.com/doc/2012-11-05/";
    public IReadOnlyCollection<string> Operations => _operations.Keys;

    private static Func<AwsContext, JsonObject, Task<JsonObject>> Sync(Func<AwsContext, JsonObject, JsonObject> work) => (c, b) => Task.FromResult(work(c, b));

    public async Task HandleAsync(AwsContext c)
    {
        if (!_operations.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("sqs", c.Operation);
        var body = c.Protocol == WireProtocol.Query ? SqsWire.FromQuery(c.Query.All) : c.Json;
        JsonObject result;
        try { result = await handler(c, body); }
        catch (SqsFault fault) { throw ToException(c, fault); }
        catch (AwsException e) when (e.Code == "AccessDeniedException")
        {
            e.Details["x-amzn-query-error"] = "AccessDenied;Sender";
            throw;
        }
        if (c.Protocol == WireProtocol.Query) await c.WriteQueryAsync(c.Operation, SqsWire.ToXml(c.Operation, result));
        else await c.WriteJsonAsync(result);
    }

    private static AwsException ToException(AwsContext c, SqsFault fault)
    {
        var query = c.Protocol == WireProtocol.Query;
        var e = new AwsException(query ? fault.QueryCode : fault.Name, fault.Message, query ? fault.QueryStatus : fault.Status);
        if (!query)
        {
            e.Details["__type"] = "com.amazonaws.sqs#" + fault.Name;
            e.Details["x-amzn-query-error"] = fault.QueryCode + ";Sender";
        }
        return e;
    }

    // ----- Queue references -----

    internal sealed record QueueRef(string Account, string Region, string Name)
    {
        public string Arn => $"arn:aws:sqs:{Region}:{Account}:{Name}";
        public string Key => $"{Account}/{Region}/{Name}";
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,80}(\.fifo)?$")]
    private static partial Regex NamePattern();

    internal static bool ValidName(string name) => name.Length <= 80 && NamePattern().IsMatch(name);

    internal ServiceStore StoreOf(string account, string region) => _engine.Stores.Get(account, region, "sqs", Schema);

    internal string Url(QueueRef q) => $"{_engine.Options.BaseUrl}/{q.Account}/{q.Name}";

    private static SqsFault InvalidAddress(string url) =>
        new("InvalidAddress", "AWS.SimpleQueueService.InvalidAddress", $"The address {url} is not valid for this endpoint.", 404);

    private static QueueRef FromUrl(string url, string region)
    {
        var path = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.AbsolutePath : url;
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || parts[0].Length != 12 || !parts[0].All(char.IsAsciiDigit) || !ValidName(parts[1])) throw InvalidAddress(url);
        return new QueueRef(parts[0], region, parts[1]);
    }

    internal static QueueRef FromArn(string arn, string field)
    {
        var parts = arn.Split(':');
        if (parts.Length != 6 || parts[0] != "arn" || parts[2] != "sqs" || parts[4].Length != 12 || !ValidName(parts[5]))
            throw SqsFault.Invalid($"Value {arn} for parameter {field} is invalid. Reason: Must be a valid queue ARN.");
        return new QueueRef(parts[4], parts[3], parts[5]);
    }

    private QueueRef Resolve(AwsContext c, JsonObject b)
    {
        var url = SqsWire.Str(b, "QueueUrl");
        if (url is null && c.Protocol == WireProtocol.Query && c.Http.Request.Path.Value!.Split('/', StringSplitOptions.RemoveEmptyEntries).Length == 2) url = c.Http.Request.Path.Value;
        return FromUrl(url ?? throw SqsFault.Missing("QueueUrl"), c.Region);
    }

    private void Grant(AwsContext c, string action, QueueRef q, QueueEntity? queue)
    {
        var policy = queue?.Policy is { } text ? Policy.Parse("queue", text) : null;
        try { c.Authorize("sqs:" + action, q.Arn, policy, q.Account); }
        catch (AwsException e) when (e.Code == "AccessDeniedException")
        {
            e.Details["x-amzn-query-error"] = "AccessDenied;Sender";
            throw;
        }
    }

    /// <summary>Resolves the queue, checks the permission against its policy, then reports a missing queue.</summary>
    private (QueueRef Ref, QueueEntity Queue, ServiceStore Store) Open(AwsContext c, JsonObject b, string action)
    {
        var q = Resolve(c, b);
        var store = StoreOf(q.Account, q.Region);
        var entity = store.Read(s => s.Get<QueueEntity>("queue", q.Name));
        Grant(c, action, q, entity);
        return (q, entity ?? throw SqsFault.NoQueue(), store);
    }

    // ----- Wake-ups for long polling -----

    internal sealed class QueueSignals
    {
        private sealed class Box { public TaskCompletionSource Source = New(); }
        private readonly ConcurrentDictionary<string, Box> _boxes = new();
        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Wait(string key) => Volatile.Read(ref _boxes.GetOrAdd(key, _ => new Box()).Source).Task;

        public void Pulse(string key)
        {
            if (_boxes.TryGetValue(key, out var box)) Swap(box);
        }

        public void PulseAll()
        {
            foreach (var box in _boxes.Values) Swap(box);
        }

        private static void Swap(Box box) => Interlocked.Exchange(ref box.Source, New()).TrySetResult();
    }
}
