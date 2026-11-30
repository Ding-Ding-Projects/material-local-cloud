using System.Globalization;
using System.Text;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    /// <summary>Sorts after every key that starts with a given common prefix, so a whole group can be skipped in one step.</summary>
    private const string Sentinel = "\U0010FFFF";

    private static int ReadMax(S3Request r, string name, int fallback = 1000)
    {
        if (r.Param(name) is not { } text) return fallback;
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0)
            throw S3Errors.InvalidArgument("Provided " + name + " not an integer or within integer range", name, text);
        return Math.Min(value, fallback);
    }

    private sealed record Listing(List<ObjectRow> Objects, List<string> Prefixes, bool Truncated, string? Next, bool NextIsPrefix);

    /// <summary>Lists latest versions in key order with keyset paging. No more than max entries are read into memory.</summary>
    private static Listing ListCore(ServiceStore.Session s, string bucket, string prefix, string? delimiter, string after, int max)
    {
        var objects = new List<ObjectRow>();
        var prefixes = new List<string>();
        string? last = null;
        var lastIsPrefix = false;
        var truncated = false;
        var count = 0;
        const string Where = "bucket=$b AND latest=1 AND marker=0 AND key>$a AND key>=$p AND substr(key,1,length($p))=$p";
        while (count < max)
        {
            var wanted = Math.Min(max - count, 500);
            var rows = s.Query("SELECT " + ObjectRow.Columns + " FROM objects WHERE " + Where + " ORDER BY key LIMIT $n", ObjectRow.Read,
                ("$b", bucket), ("$a", after), ("$p", prefix), ("$n", wanted));
            if (rows.Count == 0) break;
            var restart = false;
            foreach (var row in rows)
            {
                var rest = row.Key[prefix.Length..];
                var at = delimiter is null ? -1 : rest.IndexOf(delimiter, StringComparison.Ordinal);
                if (at >= 0)
                {
                    var cp = prefix + rest[..(at + delimiter!.Length)];
                    prefixes.Add(cp);
                    last = cp; lastIsPrefix = true;
                    after = cp + Sentinel;
                    count++;
                    restart = true;
                    break;
                }
                objects.Add(row);
                last = row.Key; lastIsPrefix = false;
                after = row.Key;
                count++;
            }
            if (!restart && rows.Count < wanted) break;
        }
        if (count >= max && max > 0)
            truncated = s.Scalar<long>("SELECT count(*) FROM (SELECT 1 FROM objects WHERE " + Where + " LIMIT 1)", ("$b", bucket), ("$a", after), ("$p", prefix)) > 0;
        return new Listing(objects, prefixes, truncated, last, lastIsPrefix);
    }

    private XElement ContentsXml(ObjectRow o, bool encode, bool owner)
    {
        var element = X("Contents", X("Key", Shown(o.Key, encode)), X("LastModified", IsoMs(o.ModifiedTime)), X("ETag", Quote(o.Etag)));
        foreach (var a in Checksum.Algorithms) if (o.Checksums.ContainsKey(a)) element.Add(X("ChecksumAlgorithm", a.ToUpperInvariant()));
        if (o.Checksums.Keys.Any(k => Checksum.Algorithms.Contains(k))) element.Add(X("ChecksumType", o.Checksums.GetValueOrDefault("type") ?? "FULL_OBJECT"));
        element.Add(X("Size", o.Size), X("StorageClass", o.StorageClass));
        if (owner) element.Add(X("Owner", X("ID", o.Owner), X("DisplayName", o.Owner)));
        return element;
    }

    private async Task ListObjectsAsync(AwsContext c, S3Request r, bool v2)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var conditions = new List<(string, string)>();
        if (r.Param("prefix") is { } pf) conditions.Add(("s3:prefix", pf));
        if (r.Param("delimiter") is { } dl) conditions.Add(("s3:delimiter", dl));
        if (r.Param("max-keys") is { } mk) conditions.Add(("s3:max-keys", mk));
        Gate(c, bucket, "s3:ListBucket", ObjectArn(bucket.Name), conditions);
        var prefix = r.Param("prefix") ?? "";
        var delimiter = r.Param("delimiter") is { Length: > 0 } d ? d : null;
        var max = ReadMax(r, "max-keys");
        var encode = WantsEncoding(r);
        string after;
        if (v2)
        {
            if (r.Param("continuation-token") is { Length: > 0 } token)
            {
                try { after = Encoding.UTF8.GetString(Convert.FromBase64String(token)); }
                catch (FormatException) { throw S3Errors.InvalidArgument("The continuation token provided is incorrect", "continuation-token", token); }
            }
            else after = r.Param("start-after") ?? "";
        }
        else
        {
            after = r.Param("marker") ?? "";
            if (delimiter is not null && after.Length > 0 && after.EndsWith(delimiter, StringComparison.Ordinal) && after.StartsWith(prefix, StringComparison.Ordinal)) after += Sentinel;
        }
        var listing = max == 0 ? new Listing([], [], false, null, false) : Db.Read(s => ListCore(s, bucket.Name, prefix, delimiter, after, max));
        var owner = !v2 || string.Equals(r.Param("fetch-owner"), "true", StringComparison.OrdinalIgnoreCase);
        var root = X("ListBucketResult", X("Name", bucket.Name), X("Prefix", Shown(prefix, encode)));
        if (v2)
        {
            root.Add(X("KeyCount", listing.Objects.Count + listing.Prefixes.Count), X("MaxKeys", max));
            if (delimiter is not null) root.Add(X("Delimiter", Shown(delimiter, encode)));
            if (encode) root.Add(X("EncodingType", "url"));
            root.Add(X("IsTruncated", listing.Truncated ? "true" : "false"));
            if (r.Param("continuation-token") is { Length: > 0 } given) root.Add(X("ContinuationToken", given));
            if (listing.Truncated) root.Add(X("NextContinuationToken", Convert.ToBase64String(Encoding.UTF8.GetBytes(listing.NextIsPrefix ? listing.Next + Sentinel : listing.Next!))));
            if (r.Param("start-after") is { } start) root.Add(X("StartAfter", Shown(start, encode)));
        }
        else
        {
            root.Add(X("Marker", Shown(r.Param("marker") ?? "", encode)));
            if (listing.Truncated && delimiter is not null) root.Add(X("NextMarker", Shown(listing.Next!, encode)));
            root.Add(X("MaxKeys", max));
            if (delimiter is not null) root.Add(X("Delimiter", Shown(delimiter, encode)));
            if (encode) root.Add(X("EncodingType", "url"));
            root.Add(X("IsTruncated", listing.Truncated ? "true" : "false"));
        }
        foreach (var o in listing.Objects) root.Add(ContentsXml(o, encode, owner));
        foreach (var p in listing.Prefixes) root.Add(X("CommonPrefixes", X("Prefix", Shown(p, encode))));
        await Xml(c, root);
    }

    private async Task ListVersionsAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var conditions = new List<(string, string)>();
        if (r.Param("prefix") is { } pf) conditions.Add(("s3:prefix", pf));
        if (r.Param("delimiter") is { } dl) conditions.Add(("s3:delimiter", dl));
        if (r.Param("max-keys") is { } mk) conditions.Add(("s3:max-keys", mk));
        Gate(c, bucket, "s3:ListBucketVersions", ObjectArn(bucket.Name), conditions);
        var prefix = r.Param("prefix") ?? "";
        var delimiter = r.Param("delimiter") is { Length: > 0 } d ? d : null;
        var max = ReadMax(r, "max-keys");
        var encode = WantsEncoding(r);
        var keyMarker = r.Param("key-marker") ?? "";
        var versionMarker = r.Param("version-id-marker");
        var versions = new List<ObjectRow>();
        var prefixes = new List<string>();
        var truncated = false;
        string? nextKey = null, nextVersion = null;
        if (max > 0)
            Db.Read<int>(s =>
            {
                var afterKey = keyMarker;
                long afterSeq = long.MinValue;
                var useSeq = false;
                if (versionMarker is not null && keyMarker.Length > 0 && s.Scalar<long?>("SELECT seq FROM objects WHERE bucket=$b AND key=$k AND version=$v", ("$b", bucket.Name), ("$k", keyMarker), ("$v", versionMarker)) is { } seq)
                { afterSeq = seq; useSeq = true; }
                else if (delimiter is not null && afterKey.Length > 0 && afterKey.EndsWith(delimiter, StringComparison.Ordinal)) afterKey += Sentinel;
                var count = 0;
                while (true)
                {
                    var rows = s.Query("SELECT " + ObjectRow.Columns + " FROM objects WHERE bucket=$b AND key>=$p AND substr(key,1,length($p))=$p AND (key>$k OR ($u AND key=$k AND seq<$s)) ORDER BY key, seq DESC LIMIT 501",
                        ObjectRow.Read, ("$b", bucket.Name), ("$p", prefix), ("$k", afterKey), ("$u", useSeq ? 1 : 0), ("$s", afterSeq));
                    if (rows.Count == 0) return 0;
                    var restart = false;
                    foreach (var row in rows.Take(500))
                    {
                        var rest = row.Key[prefix.Length..];
                        var at = delimiter is null ? -1 : rest.IndexOf(delimiter, StringComparison.Ordinal);
                        var cp = at >= 0 ? prefix + rest[..(at + delimiter!.Length)] : null;
                        if (count >= max) { truncated = true; return 0; }
                        count++;
                        if (cp is not null)
                        {
                            prefixes.Add(cp);
                            nextKey = cp; nextVersion = null;
                            afterKey = cp + Sentinel; useSeq = false;
                            restart = true;
                            break;
                        }
                        versions.Add(row);
                        nextKey = row.Key; nextVersion = row.Version;
                        afterKey = row.Key; afterSeq = row.Seq; useSeq = true;
                    }
                    if (!restart && rows.Count <= 500) return 0;
                }
            });
        var root = X("ListVersionsResult", X("Name", bucket.Name), X("Prefix", Shown(prefix, encode)), X("KeyMarker", Shown(keyMarker, encode)), X("VersionIdMarker", versionMarker ?? ""));
        if (truncated) root.Add(X("NextKeyMarker", Shown(nextKey!, encode)), X("NextVersionIdMarker", nextVersion ?? ""));
        root.Add(X("MaxKeys", max));
        if (delimiter is not null) root.Add(X("Delimiter", Shown(delimiter, encode)));
        if (encode) root.Add(X("EncodingType", "url"));
        root.Add(X("IsTruncated", truncated ? "true" : "false"));
        foreach (var o in versions)
        {
            var owner = X("Owner", X("ID", o.Owner), X("DisplayName", o.Owner));
            if (o.Marker) root.Add(X("DeleteMarker", X("Key", Shown(o.Key, encode)), X("VersionId", o.Version), X("IsLatest", o.Latest ? "true" : "false"), X("LastModified", IsoMs(o.ModifiedTime)), owner));
            else root.Add(X("Version", X("Key", Shown(o.Key, encode)), X("VersionId", o.Version), X("IsLatest", o.Latest ? "true" : "false"), X("LastModified", IsoMs(o.ModifiedTime)), X("ETag", Quote(o.Etag)), X("Size", o.Size), X("StorageClass", o.StorageClass), owner));
        }
        foreach (var p in prefixes) root.Add(X("CommonPrefixes", X("Prefix", Shown(p, encode))));
        await Xml(c, root);
    }
}
