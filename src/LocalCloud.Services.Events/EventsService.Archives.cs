using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Events;

public sealed partial class EventsService
{
    private const string ArchivePattern = @"^[\.\-_A-Za-z0-9]+$";
    private const int ReplayChunk = 500;

    private static string ArchiveNameOf(AwsContext c, string arn)
    {
        var parts = arn.Split(':', 6);
        if (parts.Length < 6 || parts[2] != "events" || !parts[5].StartsWith("archive/", StringComparison.Ordinal) || parts[4] != c.AccountId || parts[3] != c.Region)
            throw Req.Invalid($"{arn} is not an archive ARN of this account and region.");
        return parts[5]["archive/".Length..];
    }

    private static (long Count, long Bytes) Totals(ServiceStore.Session s, string archive)
    {
        var rows = s.Query("SELECT COUNT(*), COALESCE(SUM(size),0) FROM archived WHERE archive=$a", r => (r.GetInt64(0), r.GetInt64(1)), ("$a", archive));
        return rows[0];
    }

    private static JsonObject DescribeArchiveDoc(AwsContext c, ArchiveDoc a, (long Count, long Bytes) totals, bool full)
    {
        var o = new JsonObject
        {
            ["ArchiveName"] = a.Name, ["EventSourceArn"] = a.SourceArn, ["State"] = a.State, ["RetentionDays"] = a.Retention, ["SizeBytes"] = totals.Bytes, ["EventCount"] = totals.Count,
            ["CreationTime"] = Req.Seconds(a.Created),
        };
        if (!full) return o;
        o["ArchiveArn"] = ArchiveArn(c.AccountId, c.Region, a.Name);
        if (a.Description.Length > 0) o["Description"] = a.Description;
        if (a.Pattern is not null) o["EventPattern"] = a.Pattern;
        return o;
    }

    private JsonObject CreateArchive(AwsContext c)
    {
        var j = c.Json;
        var name = Req.Text(j, "ArchiveName", 1, 48, ArchivePattern);
        c.Authorize("events:CreateArchive", ArchiveArn(c.AccountId, c.Region, name));
        var source = Req.Text(j, "EventSourceArn", 1, 1600);
        if (!source.StartsWith("arn:", StringComparison.Ordinal)) throw Req.Invalid($"Parameter EventSourceArn is not valid. Reason: {source} is not an ARN.");
        var bus = BusFrom(c, source);
        var pattern = Req.Optional(j, "EventPattern", 1, 4096);
        if (pattern is not null) Compile(pattern);
        var retention = Req.Int(j, "RetentionDays", 0, 36_500) ?? 0;
        var now = c.Now.ToUnixTimeMilliseconds();
        var doc = new ArchiveDoc { Name = name, SourceArn = BusArn(c.AccountId, c.Region, bus), Description = Req.Optional(j, "Description", 0, 512) ?? "", Pattern = pattern, Retention = retention, Created = now };
        Db(c).Write(s =>
        {
            LoadBus(s, bus);
            if (s.Get<ArchiveDoc>("archive", name) is not null) throw Req.Exists($"Archive {name} already exists.");
            s.Put("archive", name, doc);
        });
        return new JsonObject { ["ArchiveArn"] = ArchiveArn(c.AccountId, c.Region, name), ["State"] = doc.State, ["CreationTime"] = Req.Seconds(now) };
    }

    private JsonObject DescribeArchive(AwsContext c)
    {
        var name = Req.Text(c.Json, "ArchiveName", 1, 48, ArchivePattern);
        c.Authorize("events:DescribeArchive", ArchiveArn(c.AccountId, c.Region, name));
        return Db(c).Read(s => DescribeArchiveDoc(c, s.Get<ArchiveDoc>("archive", name) ?? throw Req.Missing($"Archive {name} does not exist."), Totals(s, name), true));
    }

    private JsonObject ListArchives(AwsContext c)
    {
        var j = c.Json;
        c.Authorize("events:ListArchives", "*");
        var prefix = Req.Optional(j, "NamePrefix", 1, 48);
        var source = j.Text("EventSourceArn") is { } arn ? BusArn(c.AccountId, c.Region, BusFrom(c, arn)) : null;
        var state = j.Text("State");
        var limit = Req.Int(j, "Limit", 1, 100) ?? 100;
        var all = Db(c).Read(s => s.List<ArchiveDoc>("archive").Select(a => (Doc: a, Totals: Totals(s, a.Name))).ToList());
        var filtered = all.Where(a => (prefix is null || a.Doc.Name.StartsWith(prefix, StringComparison.Ordinal)) && (source is null || a.Doc.SourceArn == source) && (state is null || a.Doc.State == state)).OrderBy(a => a.Doc.Name, StringComparer.Ordinal);
        var page = Req.Page(filtered, a => a.Doc.Name, j.Text("NextToken"), limit, out var next);
        var result = new JsonObject { ["Archives"] = new JsonArray(page.Select(a => (JsonNode)DescribeArchiveDoc(c, a.Doc, a.Totals, false)).ToArray()) };
        if (next is not null) result["NextToken"] = next;
        return result;
    }

    private JsonObject UpdateArchive(AwsContext c)
    {
        var j = c.Json;
        var name = Req.Text(j, "ArchiveName", 1, 48, ArchivePattern);
        c.Authorize("events:UpdateArchive", ArchiveArn(c.AccountId, c.Region, name));
        var pattern = Req.Optional(j, "EventPattern", 1, 4096);
        if (pattern is not null) Compile(pattern);
        ArchiveDoc doc = null!;
        Db(c).Write(s =>
        {
            doc = s.Get<ArchiveDoc>("archive", name) ?? throw Req.Missing($"Archive {name} does not exist.");
            if (j.ContainsKey("Description")) doc.Description = Req.Optional(j, "Description", 0, 512) ?? "";
            if (pattern is not null) doc.Pattern = pattern;
            if (Req.Int(j, "RetentionDays", 0, 36_500) is { } days) doc.Retention = days;
            s.Put("archive", name, doc);
        });
        return new JsonObject { ["ArchiveArn"] = ArchiveArn(c.AccountId, c.Region, name), ["State"] = doc.State, ["CreationTime"] = Req.Seconds(doc.Created) };
    }

    private JsonObject DeleteArchive(AwsContext c)
    {
        var name = Req.Text(c.Json, "ArchiveName", 1, 48, ArchivePattern);
        c.Authorize("events:DeleteArchive", ArchiveArn(c.AccountId, c.Region, name));
        Db(c).Write(s =>
        {
            if (!s.Delete("archive", name)) throw Req.Missing($"Archive {name} does not exist.");
            s.Run("DELETE FROM archived WHERE archive=$a", ("$a", name));
        });
        return new JsonObject();
    }

    /// <summary>Removes archived events older than the retention of their archive. Returns how many were removed.</summary>
    public int ExpireArchives()
    {
        var removed = 0;
        var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
        foreach (var (account, region) in _engine.Stores.Locations("events"))
            Db(account, region).Write(s =>
            {
                foreach (var a in s.List<ArchiveDoc>("archive").Where(a => a.Retention > 0))
                    removed += s.Run("DELETE FROM archived WHERE archive=$a AND ts<$t", ("$a", a.Name), ("$t", now - a.Retention * 86_400_000L));
            });
        return removed;
    }

    // ---- replays -----------------------------------------------------------------------------------------------------

    private static JsonObject DescribeReplayDoc(AwsContext c, ReplayDoc r, bool full)
    {
        var o = new JsonObject
        {
            ["ReplayName"] = r.Name, ["EventSourceArn"] = ArchiveArn(c.AccountId, c.Region, r.ArchiveName), ["State"] = r.State,
            ["EventStartTime"] = Req.Seconds(r.Start), ["EventEndTime"] = Req.Seconds(r.End),
        };
        if (r.StateReason is not null) o["StateReason"] = r.StateReason;
        if (r.LastReplayed is { } last) o["EventLastReplayedTime"] = Req.Seconds(last);
        if (r.Began is { } began) o["ReplayStartTime"] = Req.Seconds(began);
        if (r.Finished is { } done) o["ReplayEndTime"] = Req.Seconds(done);
        if (!full) return o;
        o["ReplayArn"] = ReplayArn(c.AccountId, c.Region, r.Name);
        if (r.Description.Length > 0) o["Description"] = r.Description;
        var destination = new JsonObject { ["Arn"] = r.DestinationArn };
        if (r.FilterArns.Count > 0) destination["FilterArns"] = new JsonArray(r.FilterArns.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray());
        o["Destination"] = destination;
        return o;
    }

    private JsonObject StartReplay(AwsContext c)
    {
        var j = c.Json;
        var name = Req.Text(j, "ReplayName", 1, 64, ArchivePattern);
        c.Authorize("events:StartReplay", ReplayArn(c.AccountId, c.Region, name));
        var archiveName = ArchiveNameOf(c, Req.Text(j, "EventSourceArn", 1, 1600));
        var destination = j.Object("Destination") ?? throw Req.Invalid("Parameter Destination is required.");
        var destinationArn = Req.Text(destination, "Arn", 1, 1600);
        var bus = BusFrom(c, destinationArn);
        var filters = Req.Strings(destination, "FilterArns");
        if (filters.Count > 10) throw Req.Invalid("FilterArns can hold at most 10 rules.");
        foreach (var f in filters)
            if (!f.StartsWith($"arn:aws:events:{c.Region}:{c.AccountId}:rule/", StringComparison.Ordinal)) throw Req.Invalid($"{f} is not a rule ARN of this account and region.");
        var start = Req.Time(j, "EventStartTime") ?? throw Req.Invalid("Parameter EventStartTime is required.");
        var end = Req.Time(j, "EventEndTime") ?? throw Req.Invalid("Parameter EventEndTime is required.");
        if (end <= start) throw Req.Invalid("EventEndTime must be after EventStartTime.");
        var now = c.Now.ToUnixTimeMilliseconds();
        var doc = new ReplayDoc { Name = name, Description = Req.Optional(j, "Description", 0, 512) ?? "", ArchiveName = archiveName, DestinationArn = BusArn(c.AccountId, c.Region, bus), FilterArns = filters, Start = start, End = end, Began = now };
        Db(c).Write(s =>
        {
            var archive = s.Get<ArchiveDoc>("archive", archiveName) ?? throw Req.Missing($"Archive {archiveName} does not exist.");
            if (archive.SourceArn != doc.DestinationArn) throw Req.Invalid("The destination must be the event bus the archive was made from.");
            if (s.Get<ReplayDoc>("replay", name) is not null) throw Req.Exists($"Replay {name} already exists.");
            s.Put("replay", name, doc);
        });
        return new JsonObject { ["ReplayArn"] = ReplayArn(c.AccountId, c.Region, name), ["State"] = doc.State, ["ReplayStartTime"] = Req.Seconds(now) };
    }

    private JsonObject DescribeReplay(AwsContext c)
    {
        var name = Req.Text(c.Json, "ReplayName", 1, 64, ArchivePattern);
        c.Authorize("events:DescribeReplay", ReplayArn(c.AccountId, c.Region, name));
        return DescribeReplayDoc(c, Db(c).Read(s => s.Get<ReplayDoc>("replay", name)) ?? throw Req.Missing($"Replay {name} does not exist."), true);
    }

    private JsonObject ListReplays(AwsContext c)
    {
        var j = c.Json;
        c.Authorize("events:ListReplays", "*");
        var prefix = Req.Optional(j, "NamePrefix", 1, 64);
        var state = j.Text("State");
        var source = j.Text("EventSourceArn") is { } arn ? ArchiveNameOf(c, arn) : null;
        var limit = Req.Int(j, "Limit", 1, 100) ?? 100;
        var all = Db(c).Read(s => s.List<ReplayDoc>("replay"));
        var filtered = all.Where(r => (prefix is null || r.Name.StartsWith(prefix, StringComparison.Ordinal)) && (state is null || r.State == state) && (source is null || r.ArchiveName == source)).OrderBy(r => r.Name, StringComparer.Ordinal);
        var page = Req.Page(filtered, r => r.Name, j.Text("NextToken"), limit, out var next);
        var result = new JsonObject { ["Replays"] = new JsonArray(page.Select(r => (JsonNode)DescribeReplayDoc(c, r, false)).ToArray()) };
        if (next is not null) result["NextToken"] = next;
        return result;
    }

    private JsonObject CancelReplay(AwsContext c)
    {
        var name = Req.Text(c.Json, "ReplayName", 1, 64, ArchivePattern);
        c.Authorize("events:CancelReplay", ReplayArn(c.AccountId, c.Region, name));
        ReplayDoc doc = null!;
        Db(c).Write(s =>
        {
            doc = s.Get<ReplayDoc>("replay", name) ?? throw Req.Missing($"Replay {name} does not exist.");
            if (doc.State is not ("STARTING" or "RUNNING")) throw new AwsException("IllegalStatusException", $"Replay {name} is {doc.State} and cannot be cancelled.");
            doc.Cancel = true;
            doc.State = "CANCELLING";
            s.Put("replay", name, doc);
        });
        return new JsonObject { ["ReplayArn"] = ReplayArn(c.AccountId, c.Region, name), ["State"] = doc.State };
    }

    /// <summary>Moves every running replay forward by one chunk of archived events.</summary>
    public int ProcessReplays()
    {
        var replayed = 0;
        foreach (var (account, region) in _engine.Stores.Locations("events"))
        {
            var store = Db(account, region);
            foreach (var name in store.Read(s => s.List<ReplayDoc>("replay").Where(r => r.State is "STARTING" or "RUNNING" or "CANCELLING").Select(r => r.Name).ToList()))
            {
                var counts = new Counts();
                var now = _engine.Clock.Now.ToUnixTimeMilliseconds();
                store.Write(s =>
                {
                    var r = s.Get<ReplayDoc>("replay", name);
                    if (r is null || r.State is not ("STARTING" or "RUNNING" or "CANCELLING")) return;
                    if (r.Cancel) { r.State = "CANCELLED"; r.StateReason = "Cancelled by request."; r.Finished = now; s.Put("replay", name, r); return; }
                    r.State = "RUNNING";
                    var from = r.LastReplayed ?? r.Start;
                    var rows = s.Query("SELECT seq, ts, event FROM archived WHERE archive=$a AND ts>=$s AND ts<$e AND (ts>$t OR (ts=$t AND seq>$q)) ORDER BY ts, seq LIMIT " + ReplayChunk,
                        x => (Seq: x.GetInt64(0), Ts: x.GetInt64(1), Event: x.GetString(2)), ("$a", r.ArchiveName), ("$s", r.Start), ("$e", r.End), ("$t", from), ("$q", r.LastReplayed is null ? -1 : r.Cursor));
                    var only = r.FilterArns.Count > 0 ? r.FilterArns.ToHashSet(StringComparer.Ordinal) : null;
                    var bus = r.DestinationArn.Split('/')[^1];
                    foreach (var row in rows)
                    {
                        var envelope = (JsonObject)JsonNode.Parse(row.Event)!;
                        envelope["replay-name"] = name;
                        Ingest(s, account, region, bus, envelope, 0, false, only, now, counts);
                        r.Cursor = row.Seq;
                        r.LastReplayed = row.Ts;
                        replayed++;
                    }
                    if (rows.Count < ReplayChunk) { r.State = "COMPLETED"; r.StateReason = "Replay completed."; r.Finished = now; }
                    s.Put("replay", name, r);
                });
                Emit(account, region, counts);
            }
        }
        return replayed;
    }
}
