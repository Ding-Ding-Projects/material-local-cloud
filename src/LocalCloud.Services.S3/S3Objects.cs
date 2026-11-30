using System.Globalization;
using System.Text;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    private const long MaxObjectBytes = 5L * 1024 * 1024 * 1024;

    private bool CanList(AwsContext c, Bucket bucket)
    {
        try { Gate(c, bucket, "s3:ListBucket", ObjectArn(bucket.Name)); return true; }
        catch (AwsException e) when (e.Code == "AccessDenied") { return false; }
    }

    /// <summary>
    /// Authorizes a read. For a key that does not exist, a caller who may list the bucket is told so (404) even when no grant names
    /// the missing object, while everyone else stays at 403 so absence is not revealed.
    /// </summary>
    private void GateRead(AwsContext c, Bucket bucket, string bucketName, string key, string? version, ObjectRow? row)
    {
        try { Gate(c, bucket, version is null ? "s3:GetObject" : "s3:GetObjectVersion", ObjectArn(bucketName, key), version is null ? null : [("s3:VersionId", version)], row?.Acl); }
        catch (AwsException e) when (row is null && e.Code == "AccessDenied" && CanList(c, bucket)) { }
    }

    private static List<(string, string)> PutConditions(AwsContext c, Dictionary<string, string> tags)
    {
        var list = new List<(string, string)>();
        void Add(string key, string? value) { if (value is not null) list.Add((key, value)); }
        Add("s3:x-amz-acl", H(c, "x-amz-acl"));
        Add("s3:x-amz-server-side-encryption", H(c, "x-amz-server-side-encryption"));
        Add("s3:x-amz-server-side-encryption-aws-kms-key-id", H(c, "x-amz-server-side-encryption-aws-kms-key-id"));
        Add("s3:x-amz-storage-class", H(c, "x-amz-storage-class"));
        Add("s3:x-amz-copy-source", H(c, "x-amz-copy-source"));
        Add("s3:x-amz-metadata-directive", H(c, "x-amz-metadata-directive"));
        foreach (var (k, v) in tags) list.Add(("s3:RequestObjectTag/" + k, v));
        if (tags.Count > 0) list.Add(("s3:RequestObjectTagKeys", string.Join(",", tags.Keys)));
        return list;
    }

    /// <summary>
    /// A stored value can only travel in a response header as printable ASCII. Anything else is written as an RFC 2047 encoded word,
    /// so a value some caller stored can never make the response itself fail.
    /// </summary>
    private static string HeaderSafe(string value)
    {
        static bool Plain(char ch) => ch is '	' or (>= ' ' and <= '~');
        if (value.All(Plain)) return value;
        var bytes = value.All(ch => ch <= 0xFF) ? Encoding.Latin1.GetBytes(value) : null;
        string text = value;
        if (bytes is not null)
        {
            try { text = new UTF8Encoding(false, true).GetString(bytes); }
            catch (ArgumentException) { text = value; }
        }
        return "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(text)) + "?=";
    }

    private static void WriteStoredHeaders(AwsContext c, Bucket bucket, ObjectRow row, bool includeChecksums)
    {
        var h = c.Http.Response.Headers;
        h.ETag = Quote(row.Etag);
        h.LastModified = Rfc1123(Seconds(row.ModifiedTime));
        if (Versioned(bucket, row)) h["x-amz-version-id"] = row.Version;
        foreach (var (name, value) in row.Headers) h[name] = HeaderSafe(value);
        if (row.StorageClass != "STANDARD") h["x-amz-storage-class"] = row.StorageClass;
        if (row.Encryption is not null) h["x-amz-server-side-encryption"] = row.Encryption;
        if (row.Kms is not null) h["x-amz-server-side-encryption-aws-kms-key-id"] = row.Kms;
        if (!includeChecksums) return;
        foreach (var a in Checksum.Algorithms)
            if (row.Checksums.TryGetValue(a, out var value)) h["x-amz-checksum-" + a] = value;
        if (row.Checksums.Keys.Any(k => Checksum.Algorithms.Contains(k)))
            h["x-amz-checksum-type"] = row.Checksums.GetValueOrDefault("type") ?? "FULL_OBJECT";
    }

    // ---------- put ----------

    private async Task PutObjectAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var tags = ParseTagHeader(H(c, "x-amz-tagging"));
        Gate(c, bucket, "s3:PutObject", ObjectArn(bucket.Name, key), PutConditions(c, tags));
        if (tags.Count > 0) Gate(c, bucket, "s3:PutObjectTagging", ObjectArn(bucket.Name, key));
        var headers = ReadObjectHeaders(c.Http.Request);
        var storage = ReadStorageClass(c);
        var acl = await ReadAclAsync(c, bucket, false, true);
        var (encryption, kms) = ResolveEncryption(c, bucket, key);
        var precondition = WriteCondition(c, key);

        var ingested = await IngestAsync(c, bucket, key, kms, MaxObjectBytes);
        var row = new ObjectRow
        {
            Key = key, Size = ingested.Blob.Length, Etag = ingested.Blob.Md5, Modified = c.Now.ToUnixTimeMilliseconds(), StorageClass = storage,
            Headers = headers, Tags = tags, Checksums = ingested.Checksums, Acl = acl, Segments = [new Segment(ingested.Blob.Id, ingested.Blob.Length, ingested.Blob.Dek)],
            Encryption = encryption, Kms = kms, Owner = bucket.Account,
        };
        Db.Write(s => Publish(s, bucket.Name, row, precondition));
        WriteStoredHeaders(c, bucket, new ObjectRow { Etag = row.Etag, Modified = row.Modified, Version = row.Version, Encryption = encryption, Kms = kms, Checksums = row.Checksums }, true);
        c.Http.Response.Headers.Remove("Last-Modified");
        Notify(c, bucket, "ObjectCreated:Put", row);
    }

    // ---------- get and head ----------

    private (long Start, long End)? ParseRange(string? header, long size)
    {
        if (header is null || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return null;
        var spec = header[6..].Trim();
        if (spec.Contains(',', StringComparison.Ordinal)) return null;
        AwsException Unsatisfiable() => S3Errors.Make("InvalidRange", "The requested range is not satisfiable", 416, ("ActualObjectSize", size.ToString(CultureInfo.InvariantCulture)), ("RangeRequested", header));
        if (spec.StartsWith('-'))
        {
            if (!long.TryParse(spec[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var suffix)) return null;
            if (suffix == 0 || size == 0) throw Unsatisfiable();
            return (Math.Max(0, size - suffix), size - 1);
        }
        var dash = spec.IndexOf('-');
        if (dash <= 0 || !long.TryParse(spec[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var start)) return null;
        long end = size - 1;
        if (dash < spec.Length - 1)
        {
            if (!long.TryParse(spec[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var given) || given < start) return null;
            end = Math.Min(given, size - 1);
        }
        if (start >= size) throw Unsatisfiable();
        return (start, end);
    }

    private async Task GetObjectAsync(AwsContext c, S3Request r, bool head)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var version = r.Param("versionId");
        var row = FindObject(bucket.Name, key, version);
        GateRead(c, bucket, bucket.Name, key, version, row);
        var overrides = new Dictionary<string, string>
        {
            ["response-content-type"] = "Content-Type", ["response-content-language"] = "Content-Language", ["response-expires"] = "Expires",
            ["response-cache-control"] = "Cache-Control", ["response-content-disposition"] = "Content-Disposition", ["response-content-encoding"] = "Content-Encoding",
        };
        if (c.Principal.IsAnonymous && overrides.Keys.Any(r.Has))
            throw S3Errors.Invalid("Request specific response headers cannot be used for anonymous GET requests.");
        foreach (var query in overrides.Keys)
            if (r.Param(query) is { } given && given.Any(ch => char.IsControl(ch) && ch != '	'))
                throw S3Errors.InvalidArgument("The response header override contains a control character.", query, "");
        if (row is null)
        {
            if (!CanList(c, bucket)) throw S3Errors.Denied();
            throw version is null ? S3Errors.NoSuchKey(key) : S3Errors.NoSuchVersion(key, version);
        }
        if (row.Marker)
        {
            var e = version is null ? S3Errors.NoSuchKey(key) : S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405, ("Method", head ? "HEAD" : "GET"), ("ResourceType", "DeleteMarker"));
            e.Headers["x-amz-delete-marker"] = "true";
            e.Headers["x-amz-version-id"] = row.Version;
            e.Headers["Last-Modified"] = Rfc1123(Seconds(row.ModifiedTime));
            if (version is not null) e.Headers["Allow"] = "DELETE";
            throw e;
        }
        var request = c.Http.Request;
        CheckReadConditions(row, H(c, "If-Match"), H(c, "If-None-Match"), H(c, "If-Modified-Since"), H(c, "If-Unmodified-Since"), false);
        if (row.StorageClass is "GLACIER" or "DEEP_ARCHIVE")
            throw S3Errors.Make("InvalidObjectState", "The operation is not valid for the object's storage class", 403, ("StorageClass", row.StorageClass));

        long start = 0, length = row.Size;
        var status = 200;
        string? contentRange = null;
        if (r.Param("partNumber") is { } partText)
        {
            if (!int.TryParse(partText, NumberStyles.None, CultureInfo.InvariantCulture, out var part) || part < 1) throw S3Errors.InvalidArgument("Part number must be an integer between 1 and 10000, inclusive", "partNumber", partText);
            if (row.Parts is null)
            {
                if (part != 1) throw S3Errors.Make("InvalidPartNumber", "The requested partnumber is not satisfiable", 416);
            }
            else
            {
                if (part > row.Segments.Count) throw S3Errors.Make("InvalidPartNumber", "The requested partnumber is not satisfiable", 416);
                start = row.Segments.Take(part - 1).Sum(s => s.Size);
                length = row.Segments[part - 1].Size;
                c.Http.Response.Headers["x-amz-mp-parts-count"] = row.Segments.Count.ToString(CultureInfo.InvariantCulture);
            }
            status = 206;
            contentRange = $"bytes {start}-{start + length - 1}/{row.Size}";
            if (length == 0) contentRange = $"bytes */{row.Size}";
        }
        else if (ParseRange(H(c, "Range"), row.Size) is { } range)
        {
            start = range.Start;
            length = range.End - range.Start + 1;
            status = 206;
            contentRange = $"bytes {range.Start}-{range.End}/{row.Size}";
        }

        var response = c.Http.Response;
        await using var stream = length > 0 || head ? OpenObject(c.Principal, bucket, key, row.Segments, start, length) : null;
        response.StatusCode = status;
        var wantChecksums = status == 200 && string.Equals(H(c, "x-amz-checksum-mode"), "ENABLED", StringComparison.OrdinalIgnoreCase);
        WriteStoredHeaders(c, bucket, row, wantChecksums);
        response.Headers.AcceptRanges = "bytes";
        response.ContentLength = length;
        if (contentRange is not null) response.Headers.ContentRange = contentRange;
        if (row.Tags.Count > 0 && !head) response.Headers["x-amz-tagging-count"] = row.Tags.Count.ToString(CultureInfo.InvariantCulture);
        foreach (var (query, header) in overrides)
            if (r.Param(query) is { } value) response.Headers[header] = value;
        if (head || stream is null) return;
        await stream.CopyToAsync(response.Body, 128 * 1024, c.Cancel);
    }

    // ---------- delete ----------

    /// <summary>Deletes or marks one key. Returns what happened so the caller can report headers and events.</summary>
    private static (bool Marker, string? Version, ObjectRow? Removed, ObjectRow? Created) DeleteCore(ServiceStore.Session s, string bucket, string key, string? version, long now)
    {
        var state = s.Scalar<string>("SELECT versioning FROM buckets WHERE name=$n", ("$n", bucket)) ?? throw S3Errors.NoSuchBucket(bucket);
        if (version is null)
        {
            if (state == "")
            {
                var current = LatestRow(s, bucket, key);
                if (current is null) return (false, null, null, null);
                s.Run("DELETE FROM objects WHERE bucket=$b AND key=$k", ("$b", bucket), ("$k", key));
                return (false, null, current, null);
            }
            var marker = new ObjectRow { Key = key, Marker = true, Modified = now, Etag = "", Segments = [] };
            Publish(s, bucket, marker);
            return (true, marker.Version, null, marker);
        }
        var row = VersionRow(s, bucket, key, version);
        if (row is null) return (false, version, null, null);
        s.Run("DELETE FROM objects WHERE bucket=$b AND key=$k AND version=$v", ("$b", bucket), ("$k", key), ("$v", version));
        if (row.Latest)
            s.Run("UPDATE objects SET latest=1 WHERE bucket=$b AND key=$k AND version=(SELECT version FROM objects WHERE bucket=$b AND key=$k ORDER BY seq DESC LIMIT 1)", ("$b", bucket), ("$k", key));
        return (row.Marker, version, row, null);
    }

    private Task DeleteObjectAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var version = r.Param("versionId");
        Gate(c, bucket, version is null ? "s3:DeleteObject" : "s3:DeleteObjectVersion", ObjectArn(bucket.Name, key), version is null ? null : [("s3:VersionId", version)]);
        if (H(c, "x-amz-bypass-governance-retention") is not null) throw AwsException.NotBuilt("s3", "Object Lock");
        var result = Db.Write(s => DeleteCore(s, bucket.Name, key, version, c.Now.ToUnixTimeMilliseconds()));
        var headers = c.Http.Response.Headers;
        if (result.Marker) headers["x-amz-delete-marker"] = "true";
        if (result.Version is not null) headers["x-amz-version-id"] = result.Version;
        c.Http.Response.StatusCode = 204;
        if (result.Created is not null) Notify(c, bucket, "ObjectRemoved:DeleteMarkerCreated", result.Created);
        else if (result.Removed is not null) Notify(c, bucket, "ObjectRemoved:Delete", result.Removed);
        return Task.CompletedTask;
    }

    private async Task DeleteObjectsAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var root = (await ReadXmlAsync(c)).Root!;
        var quiet = string.Equals(Text(root, "Quiet"), "true", StringComparison.OrdinalIgnoreCase);
        var objects = Children(root, "Object").ToList();
        if (objects.Count is 0 or > 1000) throw S3Errors.MalformedXml();
        var result = X("DeleteResult");
        foreach (var o in objects)
        {
            var key = Text(o, "Key") ?? throw S3Errors.MalformedXml();
            var version = Text(o, "VersionId");
            try
            {
                Gate(c, bucket, version is null ? "s3:DeleteObject" : "s3:DeleteObjectVersion", ObjectArn(bucket.Name, key), version is null ? null : [("s3:VersionId", version)]);
                var done = Db.Write(s => DeleteCore(s, bucket.Name, key, version, c.Now.ToUnixTimeMilliseconds()));
                if (!quiet)
                    result.Add(X("Deleted", X("Key", key), version is null ? null : X("VersionId", version), done.Marker && version is not null ? X("DeleteMarker", "true") : done.Marker ? X("DeleteMarker", "true") : null,
                        done.Marker && version is null ? X("DeleteMarkerVersionId", done.Version) : done.Marker ? X("DeleteMarkerVersionId", version) : null));
                if (done.Created is not null) Notify(c, bucket, "ObjectRemoved:DeleteMarkerCreated", done.Created);
                else if (done.Removed is not null) Notify(c, bucket, "ObjectRemoved:Delete", done.Removed);
            }
            catch (AwsException e) when (e.Code == "AccessDenied")
            {
                result.Add(X("Error", X("Key", key), version is null ? null : X("VersionId", version), X("Code", "AccessDenied"), X("Message", "Access Denied")));
            }
        }
        await Xml(c, result);
    }

    // ---------- tagging ----------

    private async Task PutObjectTaggingAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var version = r.Param("versionId");
        var tags = ParseTagSet(await ReadXmlAsync(c));
        Gate(c, bucket, version is null ? "s3:PutObjectTagging" : "s3:PutObjectVersionTagging", ObjectArn(bucket.Name, key),
            tags.Select(t => ("s3:RequestObjectTag/" + t.Key, t.Value)).Append(("s3:RequestObjectTagKeys", string.Join(",", tags.Keys))).Concat(version is null ? [] : [("s3:VersionId", version)]));
        var row = FindObject(bucket.Name, key, version) ?? throw (version is null ? S3Errors.NoSuchKey(key) : S3Errors.NoSuchVersion(key, version));
        if (row.Marker) throw S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405);
        Db.Write(s => s.Run("UPDATE objects SET tags=$t WHERE bucket=$b AND key=$k AND version=$v", ("$t", System.Text.Json.JsonSerializer.Serialize(tags)), ("$b", bucket.Name), ("$k", key), ("$v", row.Version)));
        if (Versioned(bucket, row)) c.Http.Response.Headers["x-amz-version-id"] = row.Version;
        row.Tags = tags;
        Notify(c, bucket, "ObjectTagging:Put", row);
    }

    private Task GetObjectTaggingAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var version = r.Param("versionId");
        var row = FindObject(bucket.Name, key, version);
        Gate(c, bucket, version is null ? "s3:GetObjectTagging" : "s3:GetObjectVersionTagging", ObjectArn(bucket.Name, key), version is null ? null : [("s3:VersionId", version)], row?.Acl);
        if (row is null) { if (!CanList(c, bucket)) throw S3Errors.Denied(); throw version is null ? S3Errors.NoSuchKey(key) : S3Errors.NoSuchVersion(key, version); }
        if (row.Marker) throw S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405);
        if (Versioned(bucket, row)) c.Http.Response.Headers["x-amz-version-id"] = row.Version;
        return Xml(c, X("Tagging", TagSetXml(row.Tags)));
    }

    private Task DeleteObjectTaggingAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var version = r.Param("versionId");
        Gate(c, bucket, version is null ? "s3:DeleteObjectTagging" : "s3:DeleteObjectVersionTagging", ObjectArn(bucket.Name, key), version is null ? null : [("s3:VersionId", version)]);
        var row = FindObject(bucket.Name, key, version) ?? throw (version is null ? S3Errors.NoSuchKey(key) : S3Errors.NoSuchVersion(key, version));
        Db.Write(s => s.Run("UPDATE objects SET tags='{}' WHERE bucket=$b AND key=$k AND version=$v", ("$b", bucket.Name), ("$k", key), ("$v", row.Version)));
        if (Versioned(bucket, row)) c.Http.Response.Headers["x-amz-version-id"] = row.Version;
        c.Http.Response.StatusCode = 204;
        row.Tags = new Dictionary<string, string>();
        Notify(c, bucket, "ObjectTagging:Delete", row);
        return Task.CompletedTask;
    }

    // ---------- attributes ----------

    private static XElement ChecksumElements(Dictionary<string, string> checksums, string prefix)
    {
        var holder = new XElement("holder");
        foreach (var a in Checksum.Algorithms)
            if (checksums.TryGetValue(a, out var v)) holder.Add(X(prefix + a.ToUpperInvariant(), v));
        return holder;
    }

    private async Task GetObjectAttributesAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var version = r.Param("versionId");
        var row = FindObject(bucket.Name, key, version);
        GateRead(c, bucket, bucket.Name, key, version, row);
        var wanted = (H(c, "x-amz-object-attributes") ?? throw S3Errors.InvalidArgument("Invalid Attribute Name specified.", "x-amz-object-attributes", ""))
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        foreach (var w in wanted)
            if (w is not ("ETag" or "Checksum" or "ObjectParts" or "StorageClass" or "ObjectSize")) throw S3Errors.InvalidArgument("Invalid Attribute Name specified.", "x-amz-object-attributes", w);
        if (wanted.Count == 0) throw S3Errors.InvalidArgument("Invalid Attribute Name specified.", "x-amz-object-attributes", "");
        if (row is null) { if (!CanList(c, bucket)) throw S3Errors.Denied(); throw version is null ? S3Errors.NoSuchKey(key) : S3Errors.NoSuchVersion(key, version); }
        if (row.Marker)
        {
            var e = version is null ? S3Errors.NoSuchKey(key) : S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405);
            e.Headers["x-amz-delete-marker"] = "true";
            throw e;
        }
        var response = X("GetObjectAttributesResponse");
        if (wanted.Contains("ETag")) response.Add(X("ETag", row.Etag));
        if (wanted.Contains("Checksum") && row.Checksums.Keys.Any(k => Checksum.Algorithms.Contains(k)))
            response.Add(X("Checksum", ChecksumElements(row.Checksums, "Checksum").Elements(), X("ChecksumType", row.Checksums.GetValueOrDefault("type") ?? "FULL_OBJECT")));
        if (wanted.Contains("ObjectParts") && row.Parts is not null)
        {
            var max = int.TryParse(H(c, "x-amz-max-parts"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? Math.Clamp(m, 1, 1000) : 1000;
            var marker = int.TryParse(H(c, "x-amz-part-number-marker"), NumberStyles.None, CultureInfo.InvariantCulture, out var pm) ? pm : 0;
            var page = row.Parts.Where(p => p.N > marker).Take(max + 1).ToList();
            var truncated = page.Count > max;
            if (truncated) page.RemoveAt(page.Count - 1);
            response.Add(X("ObjectParts", X("TotalPartsCount", row.Parts.Count), X("PartNumberMarker", marker), X("NextPartNumberMarker", page.Count > 0 ? page[^1].N : marker), X("MaxParts", max), X("IsTruncated", truncated ? "true" : "false"),
                page.Select(p => X("Part", X("PartNumber", p.N), X("Size", p.Size), ChecksumElements(p.Checksums, "Checksum").Elements()))));
        }
        if (wanted.Contains("StorageClass")) response.Add(X("StorageClass", row.StorageClass));
        if (wanted.Contains("ObjectSize")) response.Add(X("ObjectSize", row.Size));
        c.Http.Response.Headers.LastModified = Rfc1123(Seconds(row.ModifiedTime));
        if (Versioned(bucket, row)) c.Http.Response.Headers["x-amz-version-id"] = row.Version;
        await Xml(c, response);
    }

    // ---------- read access for other services ----------

    public async Task<byte[]?> ReadAsync(string account, string bucket, string key, string? versionId, CancellationToken cancel = default, long maxBytes = 64L * 1024 * 1024)
    {
        var owner = FindBucket(bucket);
        if (owner is null || owner.Account != account) return null;
        var row = FindObject(bucket, key, versionId);
        if (row is null || row.Marker) return null;
        if (row.Size > maxBytes) throw S3Errors.Make("EntityTooLarge", "The object is larger than the allowed size.", 400, ("MaxSizeAllowed", maxBytes.ToString(CultureInfo.InvariantCulture)));
        await using var stream = OpenObject(Principal.Root(owner.Account), owner, key, row.Segments, 0, row.Size);
        var memory = new MemoryStream((int)row.Size);
        await stream.CopyToAsync(memory, 128 * 1024, cancel);
        return memory.ToArray();
    }
}
