using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Logs;

/// <summary>CloudWatch Logs: groups, streams, ingestion, retrieval, filters, subscriptions and Insights queries.</summary>
public sealed partial class LogsService : IAwsService, IBackgroundWork, ILogSink
{
    private readonly EngineServices _engine;
    private readonly Dictionary<string, Func<AwsContext, JsonObject>> _ops;
    private readonly ConcurrentBag<Task> _deliveries = new();
    private readonly ConcurrentDictionary<string, FilterPattern> _patterns = new(StringComparer.Ordinal);

    public LogsService(EngineServices engine)
    {
        _engine = engine;
        engine.Share<ILogSink>(this);
        engine.Targets.Register("logs", DeliverFromTargetAsync);
        _ops = new(StringComparer.Ordinal)
        {
            ["CreateLogGroup"] = CreateLogGroup,
            ["DeleteLogGroup"] = DeleteLogGroup,
            ["DescribeLogGroups"] = DescribeLogGroups,
            ["CreateLogStream"] = CreateLogStream,
            ["DeleteLogStream"] = DeleteLogStream,
            ["DescribeLogStreams"] = DescribeLogStreams,
            ["PutLogEvents"] = PutLogEvents,
            ["GetLogEvents"] = GetLogEvents,
            ["FilterLogEvents"] = FilterLogEvents,
            ["PutRetentionPolicy"] = PutRetentionPolicy,
            ["DeleteRetentionPolicy"] = DeleteRetentionPolicy,
            ["PutMetricFilter"] = PutMetricFilter,
            ["DescribeMetricFilters"] = DescribeMetricFilters,
            ["DeleteMetricFilter"] = DeleteMetricFilter,
            ["TestMetricFilter"] = TestMetricFilter,
            ["PutSubscriptionFilter"] = PutSubscriptionFilter,
            ["DescribeSubscriptionFilters"] = DescribeSubscriptionFilters,
            ["DeleteSubscriptionFilter"] = DeleteSubscriptionFilter,
            ["TagLogGroup"] = TagLogGroup,
            ["UntagLogGroup"] = UntagLogGroup,
            ["ListTagsLogGroup"] = ListTagsLogGroup,
            ["TagResource"] = TagResource,
            ["UntagResource"] = UntagResource,
            ["ListTagsForResource"] = ListTagsForResource,
            ["AssociateKmsKey"] = AssociateKmsKey,
            ["DisassociateKmsKey"] = DisassociateKmsKey,
            ["StartQuery"] = StartQuery,
            ["GetQueryResults"] = GetQueryResults,
            ["StopQuery"] = StopQuery,
            ["DescribeQueries"] = DescribeQueries,
        };
    }

    public string Name => "logs";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.Json];
    public IReadOnlyList<string> Targets { get; } = ["Logs_20140328"];
    public string XmlNamespace => "";
    public IReadOnlyCollection<string> Operations => _ops.Keys;

    public Task HandleAsync(AwsContext c)
    {
        if (!_ops.TryGetValue(c.Operation, out var handler)) throw AwsException.NotBuilt("logs", c.Operation);
        return c.WriteJsonAsync(handler(c));
    }

    // ---- shared helpers ----------------------------------------------------------------------------------------------

    private static ServiceStore Db(AwsContext c) => c.Store(LogsLimits.Schema);
    private ServiceStore Db(string account, string region) => _engine.Stores.Get(account, region, "logs", LogsLimits.Schema);

    private static string GroupArn(string account, string region, string group) => $"arn:aws:logs:{region}:{account}:log-group:{group}";
    private static string StreamArn(string account, string region, string group, string stream) => $"{GroupArn(account, region, group)}:log-stream:{stream}";
    private static string Key(string group, string name) => group + "\n" + name;

    private static string CheckGroupName(string name)
    {
        if (name.Length is < 1 or > 512 || !name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' or '/' or '#'))
            throw Req.Invalid("The log group name must be 1 to 512 characters of letters, digits and . - _ / #.");
        return name;
    }

    private static string CheckStreamName(string name)
    {
        if (name.Length is < 1 or > 512 || name.Contains(':') || name.Contains('*')) throw Req.Invalid("The log stream name must be 1 to 512 characters and cannot contain : or *.");
        return name;
    }

    /// <summary>Accepts logGroupName, or logGroupIdentifier holding a name or an ARN.</summary>
    private static string GroupName(JsonObject j, string member = "logGroupName")
    {
        var value = j.Text(member) ?? j.Text("logGroupIdentifier") ?? throw Req.Invalid($"{member} is required.");
        if (value.StartsWith("arn:", StringComparison.Ordinal)) value = GroupFromArn(value);
        return CheckGroupName(value);
    }

    private static string GroupFromArn(string arn)
    {
        var parts = arn.Split(':', 7);
        if (parts.Length < 7 || parts[2] != "logs" || parts[5] != "log-group") throw Req.Invalid("The ARN does not name a log group.");
        var name = parts[6];
        if (name.EndsWith(":*", StringComparison.Ordinal)) name = name[..^2];
        return name;
    }

    private static GroupDoc LoadGroup(ServiceStore.Session s, string name) =>
        s.Get<GroupDoc>("group", name) ?? throw Req.Missing("The specified log group does not exist.");

    private FilterPattern Compile(string pattern)
    {
        if (_patterns.TryGetValue(pattern, out var found)) return found;
        var parsed = FilterPattern.Parse(pattern);
        if (_patterns.Count > 500) _patterns.Clear();
        return _patterns[pattern] = parsed;
    }

    private static List<T> Page<T>(IEnumerable<T> sorted, Func<T, string> key, string? token, int limit, out string? next)
    {
        var rest = token is null ? sorted : sorted.Where(i => string.CompareOrdinal(key(i), token) > 0);
        var list = rest.Take(limit + 1).ToList();
        next = null;
        if (list.Count > limit) { list.RemoveAt(limit); next = key(list[^1]); }
        return list;
    }

    private static JsonArray Items(IEnumerable<JsonNode?> nodes) => new(nodes.ToArray());

    private static string EventId(string group, string stream, long seq)
    {
        var hash = 1469598103934665603UL;
        foreach (var ch in group + "\n" + stream) hash = (hash ^ ch) * 1099511628211UL;
        return hash.ToString("D20", CultureInfo.InvariantCulture) + seq.ToString("D18", CultureInfo.InvariantCulture);
    }

    // ---- groups ------------------------------------------------------------------------------------------------------

    private JsonObject CreateLogGroup(AwsContext c)
    {
        var name = CheckGroupName(Req.Text(c.Json, "logGroupName"));
        c.Authorize("logs:CreateLogGroup", GroupArn(c.AccountId, c.Region, name) + ":*");
        var doc = new GroupDoc { Name = name, Created = c.Now.ToUnixTimeMilliseconds(), KmsKeyId = Req.Optional(c.Json, "kmsKeyId", 256) };
        if (c.Json.Text("logGroupClass") is { } cls)
        {
            if (cls is not ("STANDARD" or "INFREQUENT_ACCESS")) throw Req.Invalid("logGroupClass must be STANDARD or INFREQUENT_ACCESS.");
            doc.Class = cls;
        }
        doc.Tags = ReadTags(c.Json.Object("tags"), []);
        if (doc.KmsKeyId is not null) CheckKey(c, doc.KmsKeyId);
        Db(c).Write(s =>
        {
            if (s.Get<GroupDoc>("group", name) is not null) throw Req.Exists("The specified log group already exists");
            s.Put("group", name, doc);
        });
        return new JsonObject();
    }

    private JsonObject DeleteLogGroup(AwsContext c)
    {
        var name = GroupName(c.Json);
        c.Authorize("logs:DeleteLogGroup", GroupArn(c.AccountId, c.Region, name) + ":*");
        Db(c).Write(s =>
        {
            LoadGroup(s, name);
            s.Run("DELETE FROM events WHERE grp=$g", ("$g", name));
            foreach (var d in s.List<StreamDoc>("stream", name + "\n")) s.Delete("stream", Key(name, d.Name));
            foreach (var d in s.List<MetricFilterDoc>("mfilter", name + "\n")) s.Delete("mfilter", Key(name, d.Name));
            foreach (var d in s.List<SubscriptionDoc>("sfilter", name + "\n")) s.Delete("sfilter", Key(name, d.Name));
            s.Delete("group", name);
        });
        return new JsonObject();
    }

    private JsonObject DescribeLogGroups(AwsContext c)
    {
        var j = c.Json;
        c.Authorize("logs:DescribeLogGroups", $"arn:aws:logs:{c.Region}:{c.AccountId}:log-group::log-stream:");
        var prefix = Req.Optional(j, "logGroupNamePrefix", 512);
        var pattern = Req.Optional(j, "logGroupNamePattern", 512);
        if (prefix is not null && pattern is not null) throw Req.Invalid("logGroupNamePrefix and logGroupNamePattern cannot be used together.");
        var limit = Req.Int(j, "limit", 1, 50, 50);
        var cls = j.Text("logGroupClass");
        var token = j.Text("nextToken");
        var (groups, counts, bytes) = Db(c).Read(s =>
        {
            var all = s.List<GroupDoc>("group");
            var counts = s.List<MetricFilterDoc>("mfilter").GroupBy(f => f.Group).ToDictionary(g => g.Key, g => g.Count());
            var bytes = s.List<StreamDoc>("stream").GroupBy(f => f.Group).ToDictionary(g => g.Key, g => g.Sum(x => x.Bytes));
            return (all, counts, bytes);
        });
        var filtered = groups.Where(g => (prefix is null || g.Name.StartsWith(prefix, StringComparison.Ordinal))
            && (pattern is null || g.Name.Contains(pattern, StringComparison.Ordinal)) && (cls is null || g.Class == cls)).OrderBy(g => g.Name, StringComparer.Ordinal);
        var page = Page(filtered, g => g.Name, token, limit, out var next);
        var result = new JsonObject
        {
            ["logGroups"] = Items(page.Select(g =>
            {
                var o = new JsonObject
                {
                    ["logGroupName"] = g.Name, ["creationTime"] = g.Created, ["metricFilterCount"] = counts.GetValueOrDefault(g.Name),
                    ["arn"] = GroupArn(c.AccountId, c.Region, g.Name) + ":*", ["logGroupArn"] = GroupArn(c.AccountId, c.Region, g.Name),
                    ["storedBytes"] = bytes.GetValueOrDefault(g.Name), ["logGroupClass"] = g.Class,
                };
                if (g.Retention is { } days) o["retentionInDays"] = days;
                if (g.KmsKeyId is not null) o["kmsKeyId"] = g.KmsKeyId;
                return o;
            })),
        };
        if (next is not null) result["nextToken"] = next;
        return result;
    }

    private JsonObject PutRetentionPolicy(AwsContext c)
    {
        var name = GroupName(c.Json);
        var days = Req.Int(c.Json, "retentionInDays", 1, 100_000, -1);
        if (days < 0) throw Req.Invalid("retentionInDays is required.");
        if (!LogsLimits.RetentionDays.Contains(days)) throw Req.Invalid($"Invalid retention in days: {days}.");
        c.Authorize("logs:PutRetentionPolicy", GroupArn(c.AccountId, c.Region, name) + ":*");
        Db(c).Write(s => { var g = LoadGroup(s, name); g.Retention = days; s.Put("group", name, g); });
        return new JsonObject();
    }

    private JsonObject DeleteRetentionPolicy(AwsContext c)
    {
        var name = GroupName(c.Json);
        c.Authorize("logs:DeleteRetentionPolicy", GroupArn(c.AccountId, c.Region, name) + ":*");
        Db(c).Write(s => { var g = LoadGroup(s, name); g.Retention = null; s.Put("group", name, g); });
        return new JsonObject();
    }

    /// <summary>Removes events older than each group's retention. Returns the number removed.</summary>
    public int Expire()
    {
        var removed = 0;
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        foreach (var (account, region) in _engine.Stores.Locations("logs"))
        {
            Db(account, region).Write(s =>
            {
                foreach (var g in s.List<GroupDoc>("group"))
                    if (g.Retention is { } days)
                        removed += s.Run("DELETE FROM events WHERE grp=$g AND ts<$t", ("$g", g.Name), ("$t", now - days * 86_400_000L));
            });
        }
        return removed;
    }

    public async Task RunAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try { Expire(); }
                catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Waits for subscription deliveries that are still running. Used by tests.</summary>
    public async Task DrainAsync()
    {
        while (_deliveries.TryTake(out var task))
        {
            try { await task; }
            catch (Exception e) when (e is AwsException or HttpRequestException or InvalidOperationException) { }
        }
    }

    // ---- streams -----------------------------------------------------------------------------------------------------

    private JsonObject CreateLogStream(AwsContext c)
    {
        var group = GroupName(c.Json);
        var name = CheckStreamName(Req.Text(c.Json, "logStreamName"));
        c.Authorize("logs:CreateLogStream", StreamArn(c.AccountId, c.Region, group, name));
        Db(c).Write(s =>
        {
            LoadGroup(s, group);
            if (s.Get<StreamDoc>("stream", Key(group, name)) is not null) throw Req.Exists("The specified log stream already exists");
            s.Put("stream", Key(group, name), new StreamDoc { Group = group, Name = name, Created = c.Now.ToUnixTimeMilliseconds() });
        });
        return new JsonObject();
    }

    private JsonObject DeleteLogStream(AwsContext c)
    {
        var group = GroupName(c.Json);
        var name = CheckStreamName(Req.Text(c.Json, "logStreamName"));
        c.Authorize("logs:DeleteLogStream", StreamArn(c.AccountId, c.Region, group, name));
        Db(c).Write(s =>
        {
            LoadGroup(s, group);
            if (!s.Delete("stream", Key(group, name))) throw Req.Missing("The specified log stream does not exist.");
            s.Run("DELETE FROM events WHERE grp=$g AND stream=$s", ("$g", group), ("$s", name));
        });
        return new JsonObject();
    }

    private JsonObject DescribeLogStreams(AwsContext c)
    {
        var j = c.Json;
        var group = GroupName(j);
        c.Authorize("logs:DescribeLogStreams", GroupArn(c.AccountId, c.Region, group) + ":log-stream:");
        var prefix = Req.Optional(j, "logStreamNamePrefix", 512);
        var order = j.Text("orderBy") ?? "LogStreamName";
        if (order is not ("LogStreamName" or "LastEventTime")) throw Req.Invalid("orderBy must be LogStreamName or LastEventTime.");
        if (order == "LastEventTime" && prefix is not null) throw Req.Invalid("Cannot order by LastEventTime with a logStreamNamePrefix.");
        var descending = j.Flag("descending") ?? false;
        var limit = Req.Int(j, "limit", 1, 50, 50);
        var token = j.Text("nextToken");
        var streams = Db(c).Read(s => { LoadGroup(s, group); return s.List<StreamDoc>("stream", group + "\n"); });
        streams = streams.Where(x => prefix is null || x.Name.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        List<StreamDoc> page;
        string? next = null;
        if (order == "LogStreamName")
        {
            IEnumerable<StreamDoc> sorted = descending ? streams.OrderByDescending(x => x.Name, StringComparer.Ordinal) : streams.OrderBy(x => x.Name, StringComparer.Ordinal);
            if (token is not null) sorted = sorted.Where(x => descending ? string.CompareOrdinal(x.Name, token) < 0 : string.CompareOrdinal(x.Name, token) > 0);
            page = sorted.Take(limit + 1).ToList();
            if (page.Count > limit) { page.RemoveAt(limit); next = page[^1].Name; }
        }
        else
        {
            var sorted = (descending ? streams.OrderByDescending(x => x.Last ?? 0) : streams.OrderBy(x => x.Last ?? 0)).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
            var skip = token is not null && int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) ? offset : 0;
            page = sorted.Skip(skip).Take(limit).ToList();
            if (skip + limit < sorted.Count) next = (skip + limit).ToString(CultureInfo.InvariantCulture);
        }
        var result = new JsonObject
        {
            ["logStreams"] = Items(page.Select(x =>
            {
                var o = new JsonObject
                {
                    ["logStreamName"] = x.Name, ["creationTime"] = x.Created, ["arn"] = StreamArn(c.AccountId, c.Region, group, x.Name),
                    ["storedBytes"] = x.Bytes, ["uploadSequenceToken"] = (x.NextSeq - 1).ToString("D56", CultureInfo.InvariantCulture),
                };
                if (x.First is { } first) o["firstEventTimestamp"] = first;
                if (x.Last is { } last) o["lastEventTimestamp"] = last;
                if (x.LastIngested is { } ingested) o["lastIngestionTime"] = ingested;
                return o;
            })),
        };
        if (next is not null) result["nextToken"] = next;
        return result;
    }

    // ---- ingestion ---------------------------------------------------------------------------------------------------

    private sealed record Accepted(long Timestamp, string Message, long Seq);

    private sealed record IngestOutcome(List<Accepted> Accepted, List<MetricFilterDoc> MetricFilters, List<SubscriptionDoc> Subscriptions, int TooOldEnd, int ExpiredEnd, int TooNewStart);

    private JsonObject PutLogEvents(AwsContext c)
    {
        var j = c.Json;
        var group = GroupName(j);
        var stream = CheckStreamName(Req.Text(j, "logStreamName"));
        var array = j.Array("logEvents") ?? throw Req.Invalid("logEvents is required.");
        if (array.Count is < 1 or > LogsLimits.MaxEventsPerBatch) throw Req.Invalid($"logEvents must hold between 1 and {LogsLimits.MaxEventsPerBatch} events.");
        var events = new List<(long Ts, string Message)>(array.Count);
        long total = 0;
        foreach (var node in array)
        {
            if (node is not JsonObject o) throw Req.Invalid("Each log event must be an object.");
            var ts = Req.Long(o, "timestamp") ?? throw Req.Invalid("A log event needs a timestamp.");
            var message = o.Text("message") ?? throw Req.Invalid("A log event needs a message.");
            if (message.Length == 0) throw Req.Invalid("A log event message cannot be empty.");
            var size = Encoding.UTF8.GetByteCount(message) + LogsLimits.EventOverhead;
            if (size > LogsLimits.MaxEventBytes) throw Req.Invalid("A log event is larger than 256 KB.");
            total += size;
            events.Add((ts, message));
        }
        if (total > LogsLimits.MaxBatchBytes) throw Req.Invalid("The batch of log events is larger than 1 MB.");
        for (var i = 1; i < events.Count; i++)
            if (events[i].Ts < events[i - 1].Ts) throw Req.Invalid("Log events in a single PutLogEvents request must be in chronological order.");
        if (events[^1].Ts - events[0].Ts > LogsLimits.MaxBatchSpanMs) throw Req.Invalid("The batch of log events in a single PutLogEvents request cannot span more than 24 hours.");
        c.Authorize("logs:PutLogEvents", StreamArn(c.AccountId, c.Region, group, stream));

        var outcome = Ingest(Db(c), group, stream, events, c.Now.ToUnixTimeMilliseconds(), required: true);
        Emit(c.AccountId, c.Region, group, stream, outcome);
        var result = new JsonObject { ["nextSequenceToken"] = (outcome.Accepted.Count > 0 ? outcome.Accepted[^1].Seq : 0).ToString("D56", CultureInfo.InvariantCulture) };
        if (outcome.TooOldEnd > 0 || outcome.ExpiredEnd > 0 || outcome.TooNewStart < events.Count)
        {
            var info = new JsonObject();
            if (outcome.TooOldEnd > 0) info["tooOldLogEventEndIndex"] = outcome.TooOldEnd;
            if (outcome.TooNewStart < events.Count) info["tooNewLogEventStartIndex"] = outcome.TooNewStart;
            if (outcome.ExpiredEnd > 0) info["expiredLogEventEndIndex"] = outcome.ExpiredEnd;
            result["rejectedLogEventsInfo"] = info;
        }
        return result;
    }

    private IngestOutcome Ingest(ServiceStore store, string group, string stream, IReadOnlyList<(long Ts, string Message)> events, long now, bool required)
    {
        return store.Write(s =>
        {
            var groupDoc = required ? LoadGroup(s, group) : s.Get<GroupDoc>("group", group);
            if (groupDoc is null) { groupDoc = new GroupDoc { Name = group, Created = now }; s.Put("group", group, groupDoc); }
            var doc = s.Get<StreamDoc>("stream", Key(group, stream));
            if (doc is null)
            {
                if (required) throw Req.Missing("The specified log stream does not exist.");
                doc = new StreamDoc { Group = group, Name = stream, Created = now };
            }
            var tooOldEnd = events.TakeWhile(e => e.Ts < now - LogsLimits.TooOldMs).Count();
            var expiredEnd = groupDoc.Retention is { } days ? events.TakeWhile(e => e.Ts < now - days * 86_400_000L).Count() : 0;
            var tooNewStart = events.Count;
            for (var i = events.Count - 1; i >= 0 && events[i].Ts > now + LogsLimits.TooNewMs; i--) tooNewStart = i;
            var first = Math.Max(tooOldEnd, expiredEnd);
            var accepted = new List<Accepted>();
            for (var i = first; i < tooNewStart; i++)
            {
                var seq = doc.NextSeq++;
                s.Run("INSERT INTO events VALUES($g,$s,$q,$t,$i,$m)", ("$g", group), ("$s", stream), ("$q", seq), ("$t", events[i].Ts), ("$i", now), ("$m", events[i].Message));
                accepted.Add(new Accepted(events[i].Ts, events[i].Message, seq));
                doc.Bytes += Encoding.UTF8.GetByteCount(events[i].Message) + LogsLimits.EventOverhead;
                doc.First = doc.First is { } f ? Math.Min(f, events[i].Ts) : events[i].Ts;
                doc.Last = doc.Last is { } l ? Math.Max(l, events[i].Ts) : events[i].Ts;
            }
            if (accepted.Count > 0) doc.LastIngested = now;
            s.Put("stream", Key(group, stream), doc);
            return new IngestOutcome(accepted, s.List<MetricFilterDoc>("mfilter", group + "\n"), s.List<SubscriptionDoc>("sfilter", group + "\n"), tooOldEnd, expiredEnd, tooNewStart);
        });
    }

    /// <summary>Called by other services. Creates the group and stream when needed and applies the same filters as a client write.</summary>
    public void Write(string account, string region, string group, string stream, IReadOnlyList<(DateTimeOffset Time, string Message)> events)
    {
        if (events.Count == 0) return;
        CheckGroupName(group);
        CheckStreamName(stream);
        var ordered = events.Select(e => (Ts: e.Time.ToUnixTimeMilliseconds(), Message: e.Message.Length == 0 ? " " : e.Message)).OrderBy(e => e.Ts).ToList();
        var outcome = Ingest(Db(account, region), group, stream, ordered, _engine.Clock.Now.ToUnixTimeMilliseconds(), required: false);
        Emit(account, region, group, stream, outcome);
    }

    private Task<string?> DeliverFromTargetAsync(TargetDispatcher.Delivery delivery, CancellationToken cancel)
    {
        var parts = delivery.TargetArn.Split(':', 7);
        if (parts.Length < 7 || parts[5] != "log-group") throw Req.Invalid("The target is not a log group.");
        var group = GroupFromArn(delivery.TargetArn);
        var now = _engine.Clock.Now;
        Write(parts[4], parts[3], group, "events/" + now.UtcDateTime.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture), [(now, delivery.Payload)]);
        return Task.FromResult<string?>(null);
    }

    // ---- retrieval ---------------------------------------------------------------------------------------------------

    private static (long Ts, long Seq) ParsePosition(string token, char direction)
    {
        var parts = token.Split('/');
        if (parts.Length != 3 || parts[0].Length != 1 || parts[0][0] != direction
            || !long.TryParse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ts) || !long.TryParse(parts[2], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seq))
            throw Req.Invalid("The specified nextToken is invalid.");
        return (ts, seq);
    }

    private JsonObject GetLogEvents(AwsContext c)
    {
        var j = c.Json;
        var group = GroupName(j);
        var stream = CheckStreamName(Req.Text(j, "logStreamName"));
        c.Authorize("logs:GetLogEvents", StreamArn(c.AccountId, c.Region, group, stream));
        var start = Req.Long(j, "startTime") ?? 0;
        var end = Req.Long(j, "endTime") ?? long.MaxValue;
        if (end < start) throw Req.Invalid("endTime must not be before startTime.");
        var limit = Req.Int(j, "limit", 1, 10_000, 10_000);
        var head = j.Flag("startFromHead") ?? false;
        var token = j.Text("nextToken");
        char direction = token is null ? (head ? 'f' : 'b') : token[0];
        if (token is not null && direction is not ('f' or 'b')) throw Req.Invalid("The specified nextToken is invalid.");
        (long Ts, long Seq)? position = token is null ? null : ParsePosition(token, direction);

        var rows = Db(c).Read(s =>
        {
            LoadGroup(s, group);
            if (s.Get<StreamDoc>("stream", Key(group, stream)) is null) throw Req.Missing("The specified log stream does not exist.");
            var forward = direction == 'f';
            var sql = "SELECT ts, seq, ingested, message FROM events WHERE grp=$g AND stream=$s AND ts>=$a AND ts<$b";
            var parameters = new List<(string, object?)> { ("$g", group), ("$s", stream), ("$a", start), ("$b", end), ("$n", limit) };
            if (position is { } p)
            {
                sql += forward ? " AND (ts,seq) > ($pt,$ps)" : " AND (ts,seq) < ($pt,$ps)";
                parameters.Add(("$pt", p.Ts));
                parameters.Add(("$ps", p.Seq));
            }
            sql += forward ? " ORDER BY ts, seq LIMIT $n" : " ORDER BY ts DESC, seq DESC LIMIT $n";
            var list = s.Query(sql, r => (Ts: r.GetInt64(0), Seq: r.GetInt64(1), Ingested: r.GetInt64(2), Message: r.GetString(3)), parameters.ToArray());
            if (!forward) list.Reverse();
            return list;
        });
        var bytes = 0;
        var kept = new List<(long Ts, long Seq, long Ingested, string Message)>();
        foreach (var row in direction == 'f' ? rows : Enumerable.Reverse(rows))
        {
            bytes += Encoding.UTF8.GetByteCount(row.Message) + LogsLimits.EventOverhead;
            if (kept.Count > 0 && bytes > LogsLimits.MaxResponseBytes) break;
            kept.Add(row);
        }
        if (direction == 'b') kept.Reverse();
        var events = Items(kept.Select(r => new JsonObject { ["timestamp"] = r.Ts, ["message"] = r.Message, ["ingestionTime"] = r.Ingested }));
        string forwardToken, backwardToken;
        if (kept.Count > 0) { forwardToken = $"f/{kept[^1].Ts}/{kept[^1].Seq}"; backwardToken = $"b/{kept[0].Ts}/{kept[0].Seq}"; }
        else if (position is { } p) { forwardToken = $"f/{p.Ts}/{p.Seq}"; backwardToken = $"b/{p.Ts}/{p.Seq}"; }
        else { forwardToken = "f/0/0"; backwardToken = "b/0/0"; }
        return new JsonObject { ["events"] = events, ["nextForwardToken"] = forwardToken, ["nextBackwardToken"] = backwardToken };
    }

    private JsonObject FilterLogEvents(AwsContext c)
    {
        var j = c.Json;
        var group = GroupName(j);
        c.Authorize("logs:FilterLogEvents", GroupArn(c.AccountId, c.Region, group) + ":*");
        var names = j.Array("logStreamNames")?.Select(n => n?.GetValue<string>() ?? "").ToHashSet(StringComparer.Ordinal);
        var prefix = Req.Optional(j, "logStreamNamePrefix", 512);
        if (names is not null && prefix is not null) throw Req.Invalid("logStreamNames and logStreamNamePrefix cannot be used together.");
        if (names is { Count: > 100 }) throw Req.Invalid("logStreamNames can hold at most 100 names.");
        var start = Req.Long(j, "startTime") ?? 0;
        var end = Req.Long(j, "endTime") ?? long.MaxValue;
        if (end < start) throw Req.Invalid("endTime must not be before startTime.");
        var limit = Req.Int(j, "limit", 1, 10_000, 10_000);
        var pattern = Compile(j.Text("filterPattern") ?? "");
        (long Ts, string Stream, long Seq) position = (start - 1, "", long.MaxValue);
        if (j.Text("nextToken") is { } token)
        {
            try
            {
                var parts = JsonNode.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(token))) as JsonArray;
                position = (parts![0]!.GetValue<long>(), parts[1]!.GetValue<string>(), parts[2]!.GetValue<long>());
            }
            catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or NullReferenceException or InvalidOperationException or ArgumentOutOfRangeException)
            {
                throw Req.Invalid("The specified nextToken is invalid.");
            }
        }
        var found = new List<(long Ts, string Stream, long Seq, long Ingested, string Message)>();
        var searched = new HashSet<string>(StringComparer.Ordinal);
        long scannedBytes = 0, responseBytes = 0;
        (long Ts, string Stream, long Seq)? resume = null;
        Db(c).Read(s =>
        {
            LoadGroup(s, group);
            var cursor = position;
            var first = position.Seq == long.MaxValue && position.Stream.Length == 0;
            while (true)
            {
                var sql = "SELECT ts, stream, seq, ingested, message FROM events WHERE grp=$g AND ts>=$a AND ts<$b AND (ts,stream,seq) > ($pt,$ps,$pq) ORDER BY ts, stream, seq LIMIT 1000";
                var batch = s.Query(sql, r => (Ts: r.GetInt64(0), Stream: r.GetString(1), Seq: r.GetInt64(2), Ingested: r.GetInt64(3), Message: r.GetString(4)),
                    ("$g", group), ("$a", start), ("$b", end), ("$pt", first ? start - 1 : cursor.Ts), ("$ps", first ? "" : cursor.Stream), ("$pq", first ? -1L : cursor.Seq));
                first = false;
                if (batch.Count == 0) return 0;
                foreach (var row in batch)
                {
                    cursor = (row.Ts, row.Stream, row.Seq);
                    if (names is not null ? !names.Contains(row.Stream) : prefix is not null && !row.Stream.StartsWith(prefix, StringComparison.Ordinal)) continue;
                    searched.Add(row.Stream);
                    var size = Encoding.UTF8.GetByteCount(row.Message) + LogsLimits.EventOverhead;
                    scannedBytes += size;
                    if (pattern.Matches(row.Message))
                    {
                        found.Add(row);
                        responseBytes += size;
                    }
                    if (found.Count >= limit || responseBytes > LogsLimits.MaxResponseBytes || scannedBytes > LogsLimits.MaxResponseBytes)
                    {
                        resume = cursor;
                        return 0;
                    }
                }
                if (batch.Count < 1000) return 0;
            }
        });
        var more = false;
        if (resume is { } r)
            more = Db(c).Read(s => s.Scalar<long?>("SELECT 1 FROM events WHERE grp=$g AND ts>=$a AND ts<$b AND (ts,stream,seq) > ($pt,$ps,$pq) LIMIT 1",
                ("$g", group), ("$a", start), ("$b", end), ("$pt", r.Ts), ("$ps", r.Stream), ("$pq", r.Seq)) is not null);
        var result = new JsonObject
        {
            ["events"] = Items(found.Select(r => new JsonObject { ["logStreamName"] = r.Stream, ["timestamp"] = r.Ts, ["message"] = r.Message, ["ingestionTime"] = r.Ingested, ["eventId"] = EventId(group, r.Stream, r.Seq) })),
            ["searchedLogStreams"] = Items(searched.Order(StringComparer.Ordinal).Select(n => new JsonObject { ["logStreamName"] = n, ["searchedCompletely"] = !more })),
        };
        if (more && resume is { } at)
            result["nextToken"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(new JsonArray(at.Ts, at.Stream, at.Seq).ToJsonString()));
        return result;
    }
}
