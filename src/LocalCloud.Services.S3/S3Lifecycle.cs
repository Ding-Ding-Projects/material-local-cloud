using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    private sealed record LifecycleRule(string? Id, string Prefix, Dictionary<string, string> Tags, long? MinSize, long? MaxSize, int? Days, DateTimeOffset? Date, bool ExpiredMarker,
        int? NoncurrentDays, int? NewerNoncurrent, int? AbortDays);

    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);
    private DateTime _lastSweep = DateTime.UtcNow;

    private void OnClockMoved() { try { _wake.Release(); } catch (SemaphoreFullException) { } }

    private static int? PositiveDays(XElement? parent, string name)
    {
        if (Text(parent, name) is not { } text) return null;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days >= 1 ? days : throw S3Errors.InvalidArgument("'" + name + "' for " + parent!.Name.LocalName + " action must be a positive integer.", name, text);
    }

    private static List<LifecycleRule> ParseLifecycle(XElement root, bool strict)
    {
        var rules = new List<LifecycleRule>();
        var ids = new HashSet<string>();
        foreach (var rule in Children(root, "Rule"))
        {
            var status = Text(rule, "Status");
            if (status is not ("Enabled" or "Disabled")) throw S3Errors.MalformedXml();
            if (Text(rule, "ID") is { } id)
            {
                if (id.Length > 255) throw S3Errors.InvalidArgument("ID length should not exceed allowed limit of 255", "ID", id);
                if (strict && !ids.Add(id)) throw S3Errors.Invalid("Rule ID must be unique. Found same ID for more than one rule.");
            }
            string prefix = Text(rule, "Prefix") ?? "";
            var tags = new Dictionary<string, string>();
            long? min = null, max = null;
            if (Child(rule, "Filter") is { } filter)
            {
                void Read(XElement f)
                {
                    if (Text(f, "Prefix") is { } p) prefix = p;
                    foreach (var tag in Children(f, "Tag")) tags[Text(tag, "Key") ?? throw S3Errors.MalformedXml()] = Text(tag, "Value") ?? "";
                    if (Text(f, "ObjectSizeGreaterThan") is { } gt) min = long.Parse(gt, CultureInfo.InvariantCulture);
                    if (Text(f, "ObjectSizeLessThan") is { } lt) max = long.Parse(lt, CultureInfo.InvariantCulture);
                }
                Read(filter);
                if (Child(filter, "And") is { } and) Read(and);
            }
            var expiration = Child(rule, "Expiration");
            int? days = PositiveDays(expiration, "Days");
            DateTimeOffset? date = null;
            if (Text(expiration, "Date") is { } dateText)
            {
                if (!DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) || parsed.TimeOfDay != TimeSpan.Zero)
                    throw S3Errors.InvalidArgument("'Date' must be at midnight GMT", "Date", dateText);
                date = parsed;
            }
            var marker = string.Equals(Text(expiration, "ExpiredObjectDeleteMarker"), "true", StringComparison.OrdinalIgnoreCase);
            if (marker && (days is not null || date is not null)) throw S3Errors.MalformedXml();
            var noncurrent = Child(rule, "NoncurrentVersionExpiration");
            var abort = Child(rule, "AbortIncompleteMultipartUpload");
            var noncurrentDays = PositiveDays(noncurrent, "NoncurrentDays");
            int? newer = Text(noncurrent, "NewerNoncurrentVersions") is { } n ? int.Parse(n, CultureInfo.InvariantCulture) : null;
            var abortDays = PositiveDays(abort, "DaysAfterInitiation");
            var hasAction = expiration is not null || noncurrent is not null || abort is not null || Child(rule, "Transition") is not null || Child(rule, "NoncurrentVersionTransition") is not null;
            if (!hasAction) throw S3Errors.MalformedXml();
            if (abort is not null && tags.Count > 0) throw S3Errors.Invalid("AbortIncompleteMultipartUpload cannot be specified with tags");
            rules.Add(new LifecycleRule(Text(rule, "ID"), prefix, tags, min, max, days, date, marker, noncurrentDays, newer, abortDays));
            if (status == "Disabled") rules[^1] = rules[^1] with { Days = null, Date = null, ExpiredMarker = false, NoncurrentDays = null, AbortDays = null };
        }
        return rules;
    }

    private async Task PutLifecycleAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var xml = await ReadConfigDocumentAsync(c, bucket, "s3:PutLifecycleConfiguration", root =>
        {
            if (root.Name.LocalName != "LifecycleConfiguration") throw S3Errors.MalformedXml();
            var count = Children(root, "Rule").Count();
            if (count is 0 or > 1000) throw S3Errors.MalformedXml();
            ParseLifecycle(root, true);
        });
        SetConfig(bucket.Name, "lifecycle", xml);
        c.Http.Response.Headers["x-amz-transition-default-minimum-object-size"] = "all_storage_classes_128K";
    }

    private Task GetLifecycleAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetLifecycleConfiguration", ObjectArn(bucket.Name));
        var xml = Config(bucket.Name, "lifecycle") ?? throw S3Errors.Make("NoSuchLifecycleConfiguration", "The lifecycle configuration does not exist", 404, ("BucketName", bucket.Name));
        c.Http.Response.Headers["x-amz-transition-default-minimum-object-size"] = "all_storage_classes_128K";
        return Xml(c, Stored(xml));
    }

    /// <summary>The first midnight UTC at or after the object's age reaches the given number of days.</summary>
    private static DateTimeOffset DueAt(DateTimeOffset from, int days)
    {
        var due = from.AddDays(days);
        return due.TimeOfDay == TimeSpan.Zero ? due : new DateTimeOffset(due.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
    }

    private static bool Selected(LifecycleRule rule, ObjectRow row) =>
        row.Tags is var t && rule.Tags.All(p => t.TryGetValue(p.Key, out var v) && v == p.Value) && (rule.MinSize is not { } min || row.Size > min) && (rule.MaxSize is not { } max || row.Size < max);

    /// <summary>Applies every enabled lifecycle rule once, using the engine clock. Returns how many objects, versions or uploads were removed.</summary>
    public async Task<int> RunLifecycleAsync(CancellationToken cancel = default)
    {
        var removed = 0;
        var buckets = Db.Read(s => s.Query("SELECT b.name,b.account,b.region,b.created,b.versioning,b.ownership,c.body FROM buckets b JOIN bucket_config c ON c.bucket=b.name AND c.kind='lifecycle'",
            rd => (new Bucket(rd.GetString(0), rd.GetString(1), rd.GetString(2), rd.GetInt64(3), rd.GetString(4), rd.GetString(5)), rd.GetString(6))));
        foreach (var (bucket, xml) in buckets)
        {
            cancel.ThrowIfCancellationRequested();
            List<LifecycleRule> rules;
            try { rules = ParseLifecycle(ParseXml(Encoding.UTF8.GetBytes(xml)).Root!, false); }
            catch (AwsException) { continue; }
            foreach (var rule in rules)
                removed += await ApplyRuleAsync(bucket, rule, cancel);
        }
        return removed;
    }

    private async Task<int> ApplyRuleAsync(Bucket bucket, LifecycleRule rule, CancellationToken cancel)
    {
        var removed = 0;
        var now = _engine.Clock.Now;
        var nowMs = now.ToUnixTimeMilliseconds();
        if (rule.Days is not null || rule.Date is not null)
        {
            var after = "";
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                var batch = Db.Read(s => s.Query("SELECT " + ObjectRow.Columns + " FROM objects WHERE bucket=$b AND latest=1 AND marker=0 AND key>$a AND substr(key,1,length($p))=$p ORDER BY key LIMIT 500",
                    ObjectRow.Read, ("$b", bucket.Name), ("$a", after), ("$p", rule.Prefix)));
                if (batch.Count == 0) break;
                after = batch[^1].Key;
                foreach (var row in batch)
                {
                    if (!Selected(rule, row)) continue;
                    var due = rule.Date ?? DueAt(row.ModifiedTime, rule.Days!.Value);
                    if (now < due) continue;
                    var done = Db.Write(s => LatestRow(s, bucket.Name, row.Key) is { Marker: false } current && current.Version == row.Version ? DeleteCore(s, bucket.Name, row.Key, null, nowMs) : default);
                    if (done.Created is not null) { Notify(null, bucket, "LifecycleExpiration:DeleteMarkerCreated", done.Created); removed++; }
                    else if (done.Removed is not null) { Notify(null, bucket, "LifecycleExpiration:Delete", done.Removed); removed++; }
                }
            }
        }
        if (rule.ExpiredMarker)
        {
            var markers = Db.Read(s => s.Query("SELECT " + ObjectRow.Columns + " FROM objects o WHERE bucket=$b AND latest=1 AND marker=1 AND substr(key,1,length($p))=$p AND (SELECT count(*) FROM objects x WHERE x.bucket=o.bucket AND x.key=o.key)=1 LIMIT 1000",
                ObjectRow.Read, ("$b", bucket.Name), ("$p", rule.Prefix)));
            foreach (var row in markers)
            {
                var done = Db.Write(s => VersionRow(s, bucket.Name, row.Key, row.Version) is { Marker: true } && s.Scalar<long>("SELECT count(*) FROM objects WHERE bucket=$b AND key=$k", ("$b", bucket.Name), ("$k", row.Key)) == 1
                    ? DeleteCore(s, bucket.Name, row.Key, row.Version, nowMs) : default);
                if (done.Removed is not null) { Notify(null, bucket, "LifecycleExpiration:Delete", done.Removed); removed++; }
            }
        }
        if (rule.NoncurrentDays is not null)
        {
            var after = "";
            while (true)
            {
                cancel.ThrowIfCancellationRequested();
                // Whole key groups only, so the successor of each version is always present.
                var keys = Db.Read(s => s.Query("SELECT DISTINCT key FROM objects WHERE bucket=$b AND latest=0 AND key>$a AND substr(key,1,length($p))=$p ORDER BY key LIMIT 200",
                    rd => rd.GetString(0), ("$b", bucket.Name), ("$a", after), ("$p", rule.Prefix)));
                if (keys.Count == 0) break;
                after = keys[^1];
                foreach (var key in keys)
                {
                    var versions = Db.Read(s => s.Query("SELECT " + ObjectRow.Columns + " FROM objects WHERE bucket=$b AND key=$k ORDER BY seq DESC", ObjectRow.Read, ("$b", bucket.Name), ("$k", key)));
                    var retained = 0;
                    for (var i = 1; i < versions.Count; i++)
                    {
                        var row = versions[i];
                        retained++;
                        if (rule.NewerNoncurrent is { } keep && retained <= keep) continue;
                        if (!Selected(rule, row) || now < DueAt(versions[i - 1].ModifiedTime, rule.NoncurrentDays.Value)) continue;
                        var done = Db.Write(s => VersionRow(s, bucket.Name, key, row.Version) is { Latest: false } ? DeleteCore(s, bucket.Name, key, row.Version, nowMs) : default);
                        if (done.Removed is not null) { Notify(null, bucket, "LifecycleExpiration:Delete", done.Removed); removed++; }
                    }
                }
            }
        }
        if (rule.AbortDays is not null)
        {
            var stale = Db.Read(s => s.Query("SELECT id,initiated FROM uploads WHERE bucket=$b AND substr(key,1,length($p))=$p LIMIT 1000", rd => (Id: rd.GetString(0), At: rd.GetInt64(1)), ("$b", bucket.Name), ("$p", rule.Prefix)));
            foreach (var (id, at) in stale)
            {
                if (now < DueAt(DateTimeOffset.FromUnixTimeMilliseconds(at), rule.AbortDays.Value)) continue;
                Db.Write(s => { s.Run("DELETE FROM parts WHERE upload=$u", ("$u", id)); s.Run("DELETE FROM uploads WHERE id=$u", ("$u", id)); });
                removed++;
            }
        }
        await Task.CompletedTask;
        return removed;
    }

    /// <summary>
    /// Removes blobs that no object version or upload part refers to. Blobs younger than <paramref name="grace"/> are kept, so an
    /// upload that has written its body but not yet recorded it is never touched.
    /// </summary>
    public int SweepBlobs(TimeSpan grace)
    {
        var live = new HashSet<string>(StringComparer.Ordinal);
        Db.Read<int>(s =>
        {
            foreach (var json in s.Query("SELECT segments FROM objects", rd => rd.GetString(0)))
                foreach (var segment in JsonSerializer.Deserialize<List<Segment>>(json)!) live.Add(segment.Id);
            foreach (var id in s.Query("SELECT blob FROM parts", rd => rd.GetString(0))) live.Add(id);
            return 0;
        });
        return _blobs.Sweep(live, DateTime.UtcNow - grace);
    }

    public async Task RunAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try { await _wake.WaitAsync(TimeSpan.FromSeconds(30), stop); }
            catch (OperationCanceledException) { return; }
            try
            {
                await RunLifecycleAsync(stop);
                if (DateTime.UtcNow - _lastSweep > TimeSpan.FromMinutes(10)) { SweepBlobs(TimeSpan.FromMinutes(30)); _lastSweep = DateTime.UtcNow; }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "s3", "background", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message, []));
            }
        }
    }
}
