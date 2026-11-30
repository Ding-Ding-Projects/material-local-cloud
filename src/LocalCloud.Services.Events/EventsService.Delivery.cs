using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LocalCloud.Core;
using LocalCloud.Schedules;

namespace LocalCloud.Services.Events;

public sealed partial class EventsService
{
    private sealed record Counts(Dictionary<string, int> Triggered, Dictionary<string, int> Failed)
    {
        public Counts() : this(new(StringComparer.Ordinal), new(StringComparer.Ordinal)) { }
    }

    private static string Stamp(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static JsonObject Envelope(string account, string region, string source, string detailType, JsonNode detail, IEnumerable<string> resources, DateTimeOffset time) => new()
    {
        ["version"] = "0", ["id"] = Guid.NewGuid().ToString(), ["detail-type"] = detailType, ["source"] = source, ["account"] = account, ["time"] = Stamp(time),
        ["region"] = region, ["resources"] = new JsonArray(resources.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()), ["detail"] = detail,
    };

    // ---- PutEvents ---------------------------------------------------------------------------------------------------

    private JsonObject PutEvents(AwsContext c)
    {
        var list = c.Json.Array("Entries") ?? throw Req.Invalid("Parameter Entries is required.");
        if (list.Count is 0 or > EventsLimits.MaxEntries) throw Req.Invalid($"1 validation error detected: Value at 'entries' failed to satisfy constraint: Member must have length between 1 and {EventsLimits.MaxEntries}.");
        var results = new JsonArray();
        var failed = 0;
        var sizes = 0;
        var counts = new Counts();
        var now = c.Now;
        var accepted = new List<(string Bus, JsonObject Envelope)>();
        foreach (var node in list)
        {
            var e = node as JsonObject ?? throw Req.Invalid("An entry must be an object.");
            string? error = null, message = null;
            var source = e.Text("Source");
            var type = e.Text("DetailType");
            var detail = e.Text("Detail");
            var resources = e.Array("Resources")?.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").ToList() ?? [];
            JsonObject? parsed = null;
            if (string.IsNullOrEmpty(source)) (error, message) = ("InvalidArgument", "Parameter Source is not valid. Reason: Source is a required argument.");
            else if (string.IsNullOrEmpty(type)) (error, message) = ("InvalidArgument", "Parameter DetailType is not valid. Reason: DetailType is a required argument.");
            else if (string.IsNullOrEmpty(detail)) (error, message) = ("InvalidArgument", "Parameter Detail is not valid. Reason: Detail is a required argument.");
            else if (resources.Count > 10) (error, message) = ("InvalidArgument", "Parameter Resources is not valid. Reason: Resources can hold at most 10 entries.");
            else
            {
                try { parsed = JsonNode.Parse(detail) as JsonObject; }
                catch (JsonException) { parsed = null; }
                if (parsed is null) (error, message) = ("MalformedDetail", "Detail is malformed.");
            }
            var time = e.Double("Time") is { } seconds ? DateTimeOffset.FromUnixTimeMilliseconds((long)Math.Round(seconds * 1000)) : now;
            var size = 14 + Encoding.UTF8.GetByteCount(source ?? "") + Encoding.UTF8.GetByteCount(type ?? "") + Encoding.UTF8.GetByteCount(detail ?? "") + resources.Sum(Encoding.UTF8.GetByteCount);
            if (error is null && size > EventsLimits.MaxEntryBytes) (error, message) = ("InvalidArgument", $"Entry size exceeds the maximum allowed value of {EventsLimits.MaxEntryBytes}.");
            sizes += size;
            if (error is not null)
            {
                failed++;
                results.Add(new JsonObject { ["ErrorCode"] = error, ["ErrorMessage"] = message });
                continue;
            }
            var bus = BusFrom(c, e.Text("EventBusName"));
            var busDoc = Db(c).Read(s => LoadBus(s, bus));
            c.Authorize("events:PutEvents", BusArn(c.AccountId, c.Region, bus), busDoc.Policy is null ? null : Policy.Parse("bus", busDoc.Policy), c.AccountId);
            var envelope = Envelope(c.AccountId, c.Region, source!, type!, parsed!, resources, time);
            accepted.Add((bus, envelope));
            results.Add(new JsonObject { ["EventId"] = envelope["id"]!.GetValue<string>() });
        }
        if (sizes > EventsLimits.MaxEntryBytes) throw Req.Invalid("Total size of the entries in the request is over the limit.");
        Db(c).Write(s => { foreach (var (bus, envelope) in accepted) Ingest(s, c.AccountId, c.Region, bus, envelope, 0, true, null, now.ToUnixTimeMilliseconds(), counts); });
        Emit(c.AccountId, c.Region, counts);
        Kick();
        return new JsonObject { ["FailedEntryCount"] = failed, ["Entries"] = results };
    }

    /// <summary>Puts an event on a bus as an AWS service source. No caller authorisation is applied.</summary>
    public void Put(string account, string region, string bus, string source, string detailType, string detailJson, IReadOnlyList<string> resources, DateTimeOffset time)
    {
        JsonNode detail;
        try { detail = JsonNode.Parse(detailJson) ?? new JsonObject(); }
        catch (JsonException) { return; }
        var envelope = Envelope(account, region, source, detailType, detail, resources, time);
        var counts = new Counts();
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        var store = Db(account, region);
        var busDoc = store.Read(s => s.Get<BusDoc>("bus", bus));
        if (bus != "default" && busDoc is null) return;
        store.Write(s => Ingest(s, account, region, bus, envelope, 0, true, null, now, counts));
        Emit(account, region, counts);
        Kick();
    }

    // ---- matching and queueing ---------------------------------------------------------------------------------------

    /// <summary>Matches one event against the rules of a bus and queues a delivery for every target of every rule that matches.</summary>
    private int Ingest(ServiceStore.Session s, string account, string region, string bus, JsonObject envelope, int hops, bool archive, HashSet<string>? onlyRules, long now, Counts counts)
    {
        var matched = 0;
        foreach (var rule in s.List<RuleDoc>("rule", bus + "\n"))
        {
            if (rule.State != "ENABLED" || rule.Pattern is null) continue;
            var arn = RuleArn(account, region, bus, rule.Name);
            if (onlyRules is not null && !onlyRules.Contains(arn)) continue;
            if (!Compile(rule.Pattern).Matches(envelope)) continue;
            matched++;
            Enqueue(s, account, region, rule, envelope, hops, now, counts);
        }
        if (archive && envelope["replay-name"] is null)
        {
            var busArn = BusArn(account, region, bus);
            foreach (var a in s.List<ArchiveDoc>("archive"))
            {
                if (a.SourceArn != busArn || a.State != "ENABLED" || a.Pattern is not null && !Compile(a.Pattern).Matches(envelope)) continue;
                var text = envelope.ToJsonString(Wire.Options);
                var at = DateTimeOffset.TryParse(envelope["time"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t) ? t.ToUnixTimeMilliseconds() : now;
                s.Run("INSERT INTO archived(archive,ts,size,event) VALUES($a,$t,$z,$e)", ("$a", a.Name), ("$t", at), ("$z", Encoding.UTF8.GetByteCount(text)), ("$e", text));
            }
        }
        return matched;
    }

    private void Enqueue(ServiceStore.Session s, string account, string region, RuleDoc rule, JsonObject envelope, int hops, long now, Counts counts)
    {
        var ruleArn = RuleArn(account, region, rule.Bus, rule.Name);
        counts.Triggered[rule.Name] = counts.Triggered.GetValueOrDefault(rule.Name) + 1;
        foreach (var t in s.List<TargetDoc>("target", RuleKey(rule.Bus, rule.Name) + "\n"))
        {
            var payload = TargetInput.Render(t, envelope, ruleArn, rule.Name, DateTimeOffset.FromUnixTimeMilliseconds(now));
            if (payload is null) { counts.Failed[rule.Name] = counts.Failed.GetValueOrDefault(rule.Name) + 1; continue; }
            s.Run("INSERT INTO outbox(rule_arn,rule,target_id,target_arn,payload,grp,dedup,dlq,max_attempts,max_age,due,created,hops) VALUES($ra,$r,$ti,$ta,$p,$g,$d,$q,$ma,$mg,$due,$c,$h)",
                ("$ra", ruleArn), ("$r", rule.Name), ("$ti", t.Id), ("$ta", t.Arn), ("$p", payload), ("$g", t.GroupId), ("$d", envelope["id"]!.GetValue<string>()), ("$q", t.DeadLetterArn),
                ("$ma", t.MaxAttempts ?? EventsLimits.DefaultAttempts), ("$mg", t.MaxAge ?? EventsLimits.DefaultAge), ("$due", now), ("$c", now), ("$h", hops));
        }
    }

    private void Emit(string account, string region, Counts counts)
    {
        if (_engine.Shared<IMetricSink>() is not { } sink) return;
        var now = _engine.Clock.Now;
        var points = new List<MetricPoint>();
        foreach (var (rule, n) in counts.Triggered) points.Add(new MetricPoint("AWS/Events", "TriggeredRules", new Dictionary<string, string> { ["RuleName"] = rule }, n, "Count", now));
        foreach (var (rule, n) in counts.Failed) points.Add(new MetricPoint("AWS/Events", "FailedInvocations", new Dictionary<string, string> { ["RuleName"] = rule }, n, "Count", now));
        if (points.Count > 0) sink.Put(account, region, points);
    }

    /// <summary>Starts a delivery pass without making the caller wait for it.</summary>
    private void Kick() => _background.Add(Task.Run(() =>
    {
        try { Deliver(); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or ObjectDisposedException or AwsException) { }
    }));

    // ---- delivery ----------------------------------------------------------------------------------------------------

    private sealed record Row(long Id, string RuleArn, string Rule, string TargetId, string TargetArn, string Payload, string? Group, string? Dedup, string? Dlq, int MaxAttempts, int MaxAge, int Attempt, long Created, int Hops);

    /// <summary>Delivers every queued event that is due. A failed delivery is retried with a growing delay until its retry limit or age limit is reached, then goes to the dead-letter queue.</summary>
    public int Deliver()
    {
        var done = 0;
        _delivering.Wait();
        try
        {
            foreach (var (account, region) in _engine.Stores.Locations("events"))
            {
                var store = Db(account, region);
                var due = _engine.Clock.Now.ToUnixTimeMilliseconds();
                var rows = store.Read(s => s.Query(
                    "SELECT id, rule_arn, rule, target_id, target_arn, payload, grp, dedup, dlq, max_attempts, max_age, attempt, created, hops FROM outbox WHERE due<=$n ORDER BY id LIMIT 200",
                    r => new Row(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                        r.IsDBNull(8) ? null : r.GetString(8), r.GetInt32(9), r.GetInt32(10), r.GetInt32(11), r.GetInt64(12), r.GetInt32(13)), ("$n", due)));
                foreach (var row in rows)
                {
                    try
                    {
                        _hops.Value = row.Hops;
                        _engine.Targets.SendAsync(new TargetDispatcher.Delivery
                        {
                            TargetArn = row.TargetArn, SourceArn = row.RuleArn, SourceService = "events", Payload = row.Payload, MessageGroupId = row.Group, DeduplicationId = row.Dedup,
                        }).GetAwaiter().GetResult();
                        store.Write(s => s.Run("DELETE FROM outbox WHERE id=$i", ("$i", row.Id)));
                        Count(account, region, row.Rule, "Invocations");
                        done++;
                    }
                    catch (Exception e) when (e is AwsException or HttpRequestException or InvalidOperationException or ArgumentException)
                    {
                        Fail(account, region, store, row, e is AwsException a ? a.Code : e.GetType().Name, e.Message);
                    }
                    finally { _hops.Value = 0; }
                }
            }
        }
        finally { _delivering.Release(); }
        return done;
    }

    private void Fail(string account, string region, ServiceStore store, Row row, string code, string message)
    {
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        var attempt = row.Attempt + 1;
        Count(account, region, row.Rule, "FailedInvocations");
        var tooMany = attempt > row.MaxAttempts;
        var tooOld = now - row.Created > row.MaxAge * 1000L;
        if (!tooMany && !tooOld)
        {
            var delay = Math.Min(1000L << Math.Min(attempt - 1, 6), 60_000L);
            store.Write(s => s.Run("UPDATE outbox SET attempt=$a, due=$d, error=$e WHERE id=$i", ("$a", attempt), ("$d", now + delay), ("$e", code + ": " + message), ("$i", row.Id)));
            return;
        }
        if (row.Dlq is not null)
        {
            try
            {
                var attributes = new Dictionary<string, (string Type, string Value)>
                {
                    ["RULE_ARN"] = ("String", row.RuleArn), ["TARGET_ARN"] = ("String", row.TargetArn), ["ERROR_CODE"] = ("String", code), ["ERROR_MESSAGE"] = ("String", message.Length > 256 ? message[..256] : message),
                    ["RETRY_ATTEMPTS"] = ("String", row.Attempt.ToString(CultureInfo.InvariantCulture)),
                    ["EXHAUSTED_RETRY_CONDITION"] = ("String", tooMany ? "MaximumRetryAttempts" : "MaximumEventAgeInSeconds"),
                };
                _engine.Targets.SendAsync(new TargetDispatcher.Delivery { TargetArn = row.Dlq, SourceArn = row.RuleArn, SourceService = "events", Payload = row.Payload, MessageGroupId = row.Group ?? "dead-letter", DeduplicationId = row.Dedup, Attributes = attributes })
                    .GetAwaiter().GetResult();
                Count(account, region, row.Rule, "InvocationsSentToDlq");
            }
            catch (Exception e) when (e is AwsException or HttpRequestException or InvalidOperationException)
            {
                Count(account, region, row.Rule, "InvocationsFailedToBeSentToDlq");
            }
        }
        store.Write(s => s.Run("DELETE FROM outbox WHERE id=$i", ("$i", row.Id)));
    }

    private void Count(string account, string region, string rule, string metric) =>
        _engine.Shared<IMetricSink>()?.Put(account, region, [new MetricPoint("AWS/Events", metric, new Dictionary<string, string> { ["RuleName"] = rule }, 1, "Count", _engine.Clock.Now)]);

    /// <summary>A rule target that is another event bus: the payload is an event and goes through that bus like any other.</summary>
    private Task<string?> DeliverToBusAsync(TargetDispatcher.Delivery d, CancellationToken cancel)
    {
        var parts = d.TargetArn.Split(':', 6);
        if (parts.Length < 6 || !parts[5].StartsWith("event-bus/", StringComparison.Ordinal)) throw new AwsException("InvalidParameterValue", "The target is not an event bus.");
        var hops = _hops.Value + 1;
        if (hops > EventsLimits.MaxHops) throw new AwsException("ValidationException", "The event passed through too many buses.");
        var bus = parts[5]["event-bus/".Length..];
        var (account, region) = (parts[4], parts[3]);
        if (JsonNode.Parse(d.Payload) is not JsonObject envelope || envelope["detail"] is null) throw new AwsException("ValidationException", "The payload sent to an event bus must be an event.");
        var store = Db(account, region);
        var doc = store.Read(s => bus == "default" ? new BusDoc { Name = bus } : s.Get<BusDoc>("bus", bus)) ?? throw new AwsException("ResourceNotFoundException", $"Event bus {bus} does not exist.");
        var source = d.SourceArn.Split(':', 6) is { Length: 6 } p ? p[4] : account;
        if (source != account)
        {
            var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest
            {
                Principal = Principal.Root(source), Action = "events:PutEvents", Resource = d.TargetArn, ResourceAccount = account,
                ResourcePolicy = doc.Policy is null ? null : Policy.Parse("bus", doc.Policy),
            });
            if (!decision.Allowed) throw new AwsException("AccessDeniedException", $"Account {source} is not allowed to put events on {d.TargetArn}.", 403);
        }
        var counts = new Counts();
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        store.Write(s => Ingest(s, account, region, bus, envelope, hops, true, null, now, counts));
        Emit(account, region, counts);
        return Task.FromResult<string?>(null);
    }

    // ---- schedules ---------------------------------------------------------------------------------------------------

    private const long StaleSlotMs = 3_600_000;

    /// <summary>Fires every schedule slot that came due. The queue entries and the next slot are saved in one write, so a stop between slots loses none and repeats none.</summary>
    public int FireSchedules()
    {
        var fired = 0;
        var now = _engine.Clock.Now;
        foreach (var (account, region) in _engine.Stores.Locations("events"))
        {
            var counts = new Counts();
            Db(account, region).Write(s =>
            {
                foreach (var rule in s.List<RuleDoc>("rule", "default\n"))
                {
                    if (rule.Schedule is null || rule.State != "ENABLED" || rule.NextRun <= 0 || rule.NextRun > now.ToUnixTimeMilliseconds()) continue;
                    var schedule = Schedule.Parse(rule.Schedule);
                    var slot = DateTimeOffset.FromUnixTimeMilliseconds(rule.NextRun);
                    var arn = RuleArn(account, region, rule.Bus, rule.Name);
                    var guard = 0;
                    while (slot <= now && guard++ < 100_000)
                    {
                        if ((now - slot).TotalMilliseconds <= StaleSlotMs)
                        {
                            Enqueue(s, account, region, rule, Envelope(account, region, "aws.events", "Scheduled Event", new JsonObject(), [arn], slot), 0, now.ToUnixTimeMilliseconds(), counts);
                            fired++;
                        }
                        else if (schedule.Interval is { } every)
                        {
                            // Slots older than the catch-up window are dropped without visiting each one.
                            var behind = (long)Math.Ceiling(((now - slot).TotalMilliseconds - StaleSlotMs) / every.TotalMilliseconds);
                            if (behind > 0) slot += TimeSpan.FromTicks(every.Ticks * behind);
                            continue;
                        }
                        slot = schedule.Next(slot) ?? DateTimeOffset.MaxValue;
                        if (slot == DateTimeOffset.MaxValue) break;
                    }
                    rule.NextRun = slot == DateTimeOffset.MaxValue ? 0 : slot.ToUnixTimeMilliseconds();
                    s.Put("rule", RuleKey(rule.Bus, rule.Name), rule);
                }
            });
            Emit(account, region, counts);
        }
        return fired;
    }
}
