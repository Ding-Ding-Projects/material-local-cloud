using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    private const long MinPartSize = 5 * 1024 * 1024;

    private UploadRow? FindUpload(string id) =>
        Db.Read(s => s.Query("SELECT " + UploadRow.Columns + " FROM uploads WHERE id=$i", UploadRow.Read, ("$i", id)).FirstOrDefault());

    private (UploadRow Upload, int Part) RequireUploadForPart(S3Request r, Bucket bucket, string key)
    {
        var id = r.Param("uploadId")!;
        var text = r.Param("partNumber");
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var part) || part is < 1 or > 10000)
            throw S3Errors.InvalidArgument("Part number must be an integer between 1 and 10000, inclusive", "partNumber", text ?? "");
        var upload = FindUpload(id);
        if (upload is null || upload.Bucket != bucket.Name || upload.Key != key) throw S3Errors.NoSuchUpload(id);
        return (upload, part);
    }

    private void SavePart(string uploadId, int part, Stored blob, Dictionary<string, string> checksums, long now) =>
        Db.Write(s =>
        {
            if (s.Scalar<long>("SELECT count(*) FROM uploads WHERE id=$i", ("$i", uploadId)) == 0) throw S3Errors.NoSuchUpload(uploadId);
            s.Run("INSERT INTO parts VALUES($u,$p,$b,$s,$e,$c,$m,$d) ON CONFLICT(upload,part) DO UPDATE SET blob=excluded.blob,size=excluded.size,etag=excluded.etag,checksums=excluded.checksums,modified=excluded.modified,dek=excluded.dek",
                ("$u", uploadId), ("$p", part), ("$b", blob.Id), ("$s", blob.Length), ("$e", blob.Md5), ("$c", System.Text.Json.JsonSerializer.Serialize(checksums)), ("$m", now), ("$d", blob.Dek));
        });

    private async Task CreateUploadAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var tags = ParseTagHeader(H(c, "x-amz-tagging"));
        Gate(c, bucket, "s3:PutObject", ObjectArn(bucket.Name, key), PutConditions(c, tags));
        var headers = ReadObjectHeaders(c.Http.Request);
        var storage = ReadStorageClass(c);
        var acl = await ReadAclAsync(c, bucket, false, true);
        var (encryption, kms) = ResolveEncryption(c, bucket, key);
        var algorithm = RequestedAlgorithm(c);
        var type = H(c, "x-amz-checksum-type")?.ToUpperInvariant();
        if (type is not null && type is not ("COMPOSITE" or "FULL_OBJECT")) throw S3Errors.InvalidArgument("Checksum type provided is unsupported.", "x-amz-checksum-type", type);
        if (algorithm is not null)
        {
            type ??= Checksum.FullObjectByDefault(algorithm) ? "FULL_OBJECT" : "COMPOSITE";
            if (algorithm == "crc64nvme" && type != "FULL_OBJECT" || algorithm is "sha1" or "sha256" && type != "COMPOSITE")
                throw S3Errors.Invalid($"The {algorithm.ToUpperInvariant()} checksum algorithm does not support the {type} checksum type.");
        }
        else if (type is not null) throw S3Errors.Invalid("The x-amz-checksum-type header can only be used with the x-amz-checksum-algorithm header.");
        var id = NewUploadId();
        Db.Write(s => s.Run("INSERT INTO uploads(" + UploadRow.Columns + ") VALUES($id,$b,$k,$t,$h,$g,$sc,$a,$ct,$e,$kms,$acl,$o)",
            ("$id", id), ("$b", bucket.Name), ("$k", key), ("$t", c.Now.ToUnixTimeMilliseconds()), ("$h", System.Text.Json.JsonSerializer.Serialize(headers)), ("$g", System.Text.Json.JsonSerializer.Serialize(tags)),
            ("$sc", storage), ("$a", algorithm), ("$ct", type), ("$e", encryption), ("$kms", kms), ("$acl", acl is null ? null : System.Text.Json.JsonSerializer.Serialize(acl)), ("$o", bucket.Account)));
        var h = c.Http.Response.Headers;
        if (algorithm is not null) { h["x-amz-checksum-algorithm"] = algorithm.ToUpperInvariant(); h["x-amz-checksum-type"] = type!; }
        if (encryption is not null) h["x-amz-server-side-encryption"] = encryption;
        if (kms is not null) h["x-amz-server-side-encryption-aws-kms-key-id"] = kms;
        await Xml(c, X("InitiateMultipartUploadResult", X("Bucket", bucket.Name), X("Key", key), X("UploadId", id)));
    }

    private async Task UploadPartAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var (upload, part) = RequireUploadForPart(r, bucket, key);
        Gate(c, bucket, "s3:PutObject", ObjectArn(bucket.Name, key), PutConditions(c, []));
        var ingested = await IngestAsync(c, bucket, key, upload.Kms, MaxObjectBytes, upload.Algorithm);
        SavePart(upload.Id, part, ingested.Blob, ingested.Checksums, c.Now.ToUnixTimeMilliseconds());
        var h = c.Http.Response.Headers;
        h.ETag = Quote(ingested.Blob.Md5);
        foreach (var (a, v) in ingested.Checksums) h["x-amz-checksum-" + a] = v;
        if (upload.Encryption is not null) h["x-amz-server-side-encryption"] = upload.Encryption;
    }

    private Task AbortUploadAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var id = r.Param("uploadId")!;
        Gate(c, bucket, "s3:AbortMultipartUpload", ObjectArn(bucket.Name, key));
        var upload = FindUpload(id);
        if (upload is null || upload.Bucket != bucket.Name || upload.Key != key) throw S3Errors.NoSuchUpload(id);
        Db.Write(s =>
        {
            s.Run("DELETE FROM parts WHERE upload=$u", ("$u", id));
            s.Run("DELETE FROM uploads WHERE id=$u", ("$u", id));
        });
        c.Http.Response.StatusCode = 204;
        return Task.CompletedTask;
    }

    private Task ListPartsAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var id = r.Param("uploadId")!;
        Gate(c, bucket, "s3:ListMultipartUploadParts", ObjectArn(bucket.Name, key));
        var upload = FindUpload(id);
        if (upload is null || upload.Bucket != bucket.Name || upload.Key != key) throw S3Errors.NoSuchUpload(id);
        var max = int.TryParse(r.Param("max-parts"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? Math.Clamp(m, 0, 1000) : 1000;
        var marker = int.TryParse(r.Param("part-number-marker"), NumberStyles.None, CultureInfo.InvariantCulture, out var pm) ? pm : 0;
        var rows = Db.Read(s => s.Query("SELECT " + PartRow.Columns + " FROM parts WHERE upload=$u AND part>$m ORDER BY part LIMIT $n", PartRow.Read, ("$u", id), ("$m", marker), ("$n", max + 1)));
        var truncated = rows.Count > max;
        if (truncated) rows.RemoveRange(max, rows.Count - max);
        var encode = WantsEncoding(r);
        var root = X("ListPartsResult", X("Bucket", bucket.Name), encode ? X("EncodingType", "url") : null, X("Key", Shown(key, encode)), X("UploadId", id),
            X("PartNumberMarker", marker), X("NextPartNumberMarker", rows.Count > 0 ? rows[^1].Part : marker), X("MaxParts", max), X("IsTruncated", truncated ? "true" : "false"));
        foreach (var p in rows)
            root.Add(X("Part", X("PartNumber", p.Part), X("LastModified", IsoMs(DateTimeOffset.FromUnixTimeMilliseconds(p.Modified))), X("ETag", Quote(p.Etag)), X("Size", p.Size),
                ChecksumElements(p.Checksums, "Checksum").Elements()));
        root.Add(X("Initiator", X("ID", upload.Owner), X("DisplayName", upload.Owner)), X("Owner", X("ID", upload.Owner), X("DisplayName", upload.Owner)), X("StorageClass", upload.StorageClass));
        if (upload.Algorithm is not null) root.Add(X("ChecksumAlgorithm", upload.Algorithm.ToUpperInvariant()), X("ChecksumType", upload.ChecksumType));
        return Xml(c, root);
    }

    private Task ListUploadsAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:ListBucketMultipartUploads", ObjectArn(bucket.Name), r.Param("prefix") is { } pf ? [("s3:prefix", pf)] : null);
        var prefix = r.Param("prefix") ?? "";
        var delimiter = r.Param("delimiter") is { Length: > 0 } d ? d : null;
        var max = int.TryParse(r.Param("max-uploads"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? Math.Clamp(m, 0, 1000) : 1000;
        var keyMarker = r.Param("key-marker") ?? "";
        var idMarker = r.Param("upload-id-marker");
        var encode = WantsEncoding(r);
        var rows = Db.Read(s =>
        {
            long initiated = 0;
            if (idMarker is not null && keyMarker.Length > 0 && s.Scalar<long?>("SELECT initiated FROM uploads WHERE id=$i AND key=$k", ("$i", idMarker), ("$k", keyMarker)) is { } found) initiated = found;
            var after = idMarker is not null && keyMarker.Length > 0;
            return s.Query("SELECT " + UploadRow.Columns + " FROM uploads WHERE bucket=$b AND substr(key,1,length($p))=$p AND (key>$k OR ($after AND key=$k AND (initiated>$t OR (initiated=$t AND id>$i)))) ORDER BY key,initiated,id LIMIT 20000",
                UploadRow.Read, ("$b", bucket.Name), ("$p", prefix), ("$k", keyMarker), ("$after", after ? 1 : 0), ("$t", initiated), ("$i", idMarker ?? ""));
        });
        var uploads = new List<UploadRow>();
        var prefixes = new List<string>();
        var truncated = false;
        string? lastKey = null, lastId = null;
        foreach (var u in rows)
        {
            string? cp = null;
            if (delimiter is not null)
            {
                var idx = u.Key.IndexOf(delimiter, prefix.Length, StringComparison.Ordinal);
                if (idx >= 0) cp = u.Key[..(idx + delimiter.Length)];
            }
            if (cp is not null && prefixes.Contains(cp)) continue;
            if (uploads.Count + prefixes.Count >= max) { truncated = true; break; }
            if (cp is not null) { prefixes.Add(cp); lastKey = cp; lastId = null; }
            else { uploads.Add(u); lastKey = u.Key; lastId = u.Id; }
        }
        var root = X("ListMultipartUploadsResult", X("Bucket", bucket.Name), X("KeyMarker", Shown(keyMarker, encode)), X("UploadIdMarker", idMarker ?? ""),
            truncated ? X("NextKeyMarker", Shown(lastKey ?? "", encode)) : null, delimiter is null ? null : X("Delimiter", Shown(delimiter, encode)), X("Prefix", Shown(prefix, encode)),
            truncated ? X("NextUploadIdMarker", lastId ?? "") : null, X("MaxUploads", max), X("IsTruncated", truncated ? "true" : "false"), encode ? X("EncodingType", "url") : null);
        foreach (var u in uploads)
            root.Add(X("Upload", X("Key", Shown(u.Key, encode)), X("UploadId", u.Id), X("Initiator", X("ID", u.Owner), X("DisplayName", u.Owner)), X("Owner", X("ID", u.Owner), X("DisplayName", u.Owner)),
                X("StorageClass", u.StorageClass), X("Initiated", IsoMs(DateTimeOffset.FromUnixTimeMilliseconds(u.Initiated))),
                u.Algorithm is null ? null : X("ChecksumAlgorithm", u.Algorithm.ToUpperInvariant()), u.ChecksumType is null ? null : X("ChecksumType", u.ChecksumType)));
        foreach (var p in prefixes) root.Add(X("CommonPrefixes", X("Prefix", Shown(p, encode))));
        return Xml(c, root);
    }

    private async Task CompleteUploadAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var id = r.Param("uploadId")!;
        Gate(c, bucket, "s3:PutObject", ObjectArn(bucket.Name, key), PutConditions(c, []));
        var requested = new List<(int Number, string? Etag, Dictionary<string, string> Checksums)>();
        var root = (await ReadXmlAsync(c)).Root!;
        foreach (var p in Children(root, "Part"))
        {
            if (!int.TryParse(Text(p, "PartNumber"), NumberStyles.None, CultureInfo.InvariantCulture, out var number)) throw S3Errors.MalformedXml();
            var sums = new Dictionary<string, string>();
            foreach (var a in Checksum.Algorithms) if (Text(p, "Checksum" + a.ToUpperInvariant()) is { } v) sums[a] = v;
            requested.Add((number, Text(p, "ETag"), sums));
        }
        if (requested.Count == 0) throw S3Errors.MalformedXml();
        if (requested.Count > 10000) throw S3Errors.InvalidArgument("Too many parts", "Part", requested.Count.ToString(CultureInfo.InvariantCulture));
        var precondition = WriteCondition(c, key);

        var upload = FindUpload(id);
        if (upload is null || upload.Bucket != bucket.Name || upload.Key != key) throw S3Errors.NoSuchUpload(id);
        var stored = Db.Read(s => s.Query("SELECT " + PartRow.Columns + " FROM parts WHERE upload=$u", PartRow.Read, ("$u", id))).ToDictionary(p => p.Part);
        for (var i = 1; i < requested.Count; i++)
            if (requested[i].Number <= requested[i - 1].Number) throw S3Errors.Make("InvalidPartOrder", "The list of parts was not in ascending order. The parts list must be specified in order by part number.", 400, ("UploadId", id));
        var chosen = new List<PartRow>();
        var last = 0;
        for (var i = 0; i < requested.Count; i++)
        {
            var (number, etag, sums) = requested[i];
            if (number <= last) throw S3Errors.Make("InvalidPartOrder", "The list of parts was not in ascending order. The parts list must be specified in order by part number.", 400, ("UploadId", id));
            last = number;
            if (!stored.TryGetValue(number, out var part) || etag is not null && etag.Trim('"') != part.Etag)
                throw S3Errors.Make("InvalidPart", "One or more of the specified parts could not be found. The part may not have been uploaded, or the specified entity tag may not match the part's entity tag.", 400, ("UploadId", id), ("PartNumber", number.ToString(CultureInfo.InvariantCulture)));
            foreach (var (a, v) in sums)
                if (part.Checksums.TryGetValue(a, out var have) && have != v)
                    throw S3Errors.Make("InvalidPart", $"The {a.ToUpperInvariant()} checksum of part {number} does not match.", 400, ("UploadId", id), ("PartNumber", number.ToString(CultureInfo.InvariantCulture)));
            if (i < requested.Count - 1 && part.Size < MinPartSize)
                throw S3Errors.Make("EntityTooSmall", "Your proposed upload is smaller than the minimum allowed size", 400, ("ProposedSize", part.Size.ToString(CultureInfo.InvariantCulture)), ("MinSizeAllowed", MinPartSize.ToString(CultureInfo.InvariantCulture)), ("PartNumber", number.ToString(CultureInfo.InvariantCulture)));
            chosen.Add(part);
        }

        var segments = chosen.Select(p => new Segment(p.Blob, p.Size, p.Dek)).ToList();
        var size = segments.Sum(s => s.Size);
        var etagBytes = chosen.SelectMany(p => Convert.FromHexString(p.Etag)).ToArray();
        var finalEtag = Convert.ToHexStringLower(MD5.HashData(etagBytes)) + "-" + chosen.Count.ToString(CultureInfo.InvariantCulture);
        var checksums = new Dictionary<string, string>();
        if (upload.Algorithm is { } algorithm)
        {
            if (upload.ChecksumType == "FULL_OBJECT")
            {
                checksums = (await HashAsync(OpenObject(c.Principal, bucket, key, segments, 0, size), [algorithm], c.Cancel)).Checksums;
                checksums["type"] = "FULL_OBJECT";
            }
            else
            {
                var all = new List<byte>();
                foreach (var p in chosen)
                {
                    if (!p.Checksums.TryGetValue(algorithm, out var v)) throw S3Errors.Invalid($"The upload was created using a {algorithm} checksum. The complete request must include the checksum for each part. It was missing for part {p.Part} in the request.");
                    all.AddRange(Convert.FromBase64String(v));
                }
                checksums[algorithm] = Checksum.Of(algorithm, all.ToArray()) + "-" + chosen.Count.ToString(CultureInfo.InvariantCulture);
                checksums["type"] = "COMPOSITE";
            }
        }
        var row = new ObjectRow
        {
            Key = key, Size = size, Etag = finalEtag, Modified = c.Now.ToUnixTimeMilliseconds(), StorageClass = upload.StorageClass, Headers = new Dictionary<string, string>(upload.Headers, StringComparer.OrdinalIgnoreCase),
            Tags = upload.Tags, Checksums = checksums, Acl = upload.Acl, Segments = segments, Parts = chosen.Select(p => new PartInfo(p.Part, p.Size, p.Checksums)).ToList(),
            Encryption = upload.Encryption, Kms = upload.Kms, Owner = upload.Owner,
        };
        Db.Write(s =>
        {
            var again = s.Query("SELECT " + PartRow.Columns + " FROM parts WHERE upload=$u", PartRow.Read, ("$u", id)).ToDictionary(p => p.Part);
            if (s.Scalar<long>("SELECT count(*) FROM uploads WHERE id=$i", ("$i", id)) == 0) throw S3Errors.NoSuchUpload(id);
            if (chosen.Any(p => !again.TryGetValue(p.Part, out var now) || now.Blob != p.Blob))
                throw S3Errors.Make("InvalidPart", "A part changed while the upload was being completed.", 400, ("UploadId", id));
            Publish(s, bucket.Name, row, precondition);
            s.Run("DELETE FROM parts WHERE upload=$u", ("$u", id));
            s.Run("DELETE FROM uploads WHERE id=$u", ("$u", id));
        });
        var h = c.Http.Response.Headers;
        if (Versioned(bucket, row)) h["x-amz-version-id"] = row.Version;
        if (row.Encryption is not null) h["x-amz-server-side-encryption"] = row.Encryption;
        if (row.Kms is not null) h["x-amz-server-side-encryption-aws-kms-key-id"] = row.Kms;
        await Xml(c, X("CompleteMultipartUploadResult", X("Location", $"{c.Engine.Options.BaseUrl}/{bucket.Name}/{UrlEncode(key)}"), X("Bucket", bucket.Name), X("Key", key), X("ETag", Quote(finalEtag)),
            ChecksumElements(checksums, "Checksum").Elements(), checksums.Count > 0 ? X("ChecksumType", checksums["type"]) : null));
        Notify(c, bucket, "ObjectCreated:CompleteMultipartUpload", row);
    }
}
