using System.Globalization;
using System.Security.Cryptography;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    private static (string Bucket, string Key, string? Version) ParseCopySource(string value)
    {
        var text = value.StartsWith('/') ? value[1..] : value;
        string? version = null;
        var mark = text.IndexOf('?');
        if (mark >= 0)
        {
            var query = text[(mark + 1)..];
            text = text[..mark];
            if (!query.StartsWith("versionId=", StringComparison.Ordinal)) throw S3Errors.InvalidArgument("Copy Source must mention the source bucket and key: sourcebucket/sourcekey", "x-amz-copy-source", value);
            version = Uri.UnescapeDataString(query[10..]);
        }
        text = Uri.UnescapeDataString(text);
        var slash = text.IndexOf('/');
        if (slash <= 0 || slash == text.Length - 1) throw S3Errors.InvalidArgument("Copy Source must mention the source bucket and key: sourcebucket/sourcekey", "x-amz-copy-source", value);
        return (text[..slash], text[(slash + 1)..], version);
    }

    /// <summary>Finds and authorizes the source of a copy, checking its copy preconditions.</summary>
    private (Bucket Bucket, ObjectRow Row) ReadCopySource(AwsContext c)
    {
        var (name, key, version) = ParseCopySource(H(c, "x-amz-copy-source")!);
        var bucket = FindBucket(name) ?? throw S3Errors.NoSuchBucket(name);
        if (H(c, "x-amz-source-expected-bucket-owner") is { } owner && owner != bucket.Account) throw S3Errors.Denied();
        var row = FindObject(name, key, version);
        Gate(c, bucket, version is null ? "s3:GetObject" : "s3:GetObjectVersion", ObjectArn(name, key), version is null ? null : [("s3:VersionId", version)], row?.Acl);
        if (row is null)
        {
            if (!CanList(c, bucket)) throw S3Errors.Denied();
            throw version is null ? S3Errors.NoSuchKey(key) : S3Errors.NoSuchVersion(key, version);
        }
        if (row.Marker)
        {
            if (version is null) throw S3Errors.NoSuchKey(key);
            throw S3Errors.Invalid("The source of a copy request may not specifically refer to a delete marker by version id.");
        }
        if (row.StorageClass is "GLACIER" or "DEEP_ARCHIVE")
            throw S3Errors.Make("InvalidObjectState", "The operation is not valid for the object's storage class", 403, ("StorageClass", row.StorageClass));
        CheckReadConditions(row, H(c, "x-amz-copy-source-if-match"), H(c, "x-amz-copy-source-if-none-match"), H(c, "x-amz-copy-source-if-modified-since"), H(c, "x-amz-copy-source-if-unmodified-since"), true);
        return (bucket, row);
    }

    /// <summary>Reads a byte range of stored data once, returning its MD5 and the requested checksums.</summary>
    private static async Task<(string Md5, Dictionary<string, string> Checksums)> HashAsync(Stream stream, IEnumerable<string> algorithms, CancellationToken cancel)
    {
        var calculators = algorithms.ToDictionary(a => a, Checksum.Create);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        await using var _ = stream;
        var buffer = new byte[128 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            md5.AppendData(buffer, 0, count);
            foreach (var k in calculators.Values) k.Append(buffer.AsSpan(0, count));
        }
        return (Convert.ToHexStringLower(md5.GetHashAndReset()), calculators.ToDictionary(p => p.Key, p => Convert.ToBase64String(p.Value.Finish())));
    }

    private static string? RequestedAlgorithm(AwsContext c)
    {
        var a = H(c, "x-amz-checksum-algorithm")?.ToLowerInvariant();
        if (a is null) return null;
        return Checksum.Algorithms.Contains(a) ? a : throw S3Errors.InvalidArgument("Checksum algorithm provided is unsupported. Please try again with any of the valid types: [CRC32, CRC32C, CRC64NVME, SHA1, SHA256]", "x-amz-checksum-algorithm", a);
    }

    private async Task CopyObjectAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var replaceTags = string.Equals(H(c, "x-amz-tagging-directive"), "REPLACE", StringComparison.OrdinalIgnoreCase);
        var requestTags = replaceTags ? ParseTagHeader(H(c, "x-amz-tagging")) : [];
        Gate(c, bucket, "s3:PutObject", ObjectArn(bucket.Name, key), PutConditions(c, requestTags));
        if (replaceTags) Gate(c, bucket, "s3:PutObjectTagging", ObjectArn(bucket.Name, key));
        var (sourceBucket, source) = ReadCopySource(c);

        var directive = (H(c, "x-amz-metadata-directive") ?? "COPY").ToUpperInvariant();
        if (directive is not ("COPY" or "REPLACE")) throw S3Errors.InvalidArgument("Unknown metadata directive.", "x-amz-metadata-directive", directive);
        if (!string.Equals(H(c, "x-amz-tagging-directive") ?? "COPY", "COPY", StringComparison.OrdinalIgnoreCase) && !replaceTags) throw S3Errors.InvalidArgument("Unknown tagging directive.", "x-amz-tagging-directive", H(c, "x-amz-tagging-directive") ?? "");
        var storage = ReadStorageClass(c);
        var (encryption, kms) = ResolveEncryption(c, bucket, key);
        var acl = await ReadAclAsync(c, bucket, false, true);
        var algorithm = RequestedAlgorithm(c);

        var sameKey = sourceBucket.Name == bucket.Name && source.Key == key;
        if (sameKey && directive == "COPY" && !replaceTags && H(c, "x-amz-storage-class") is null && H(c, "x-amz-server-side-encryption") is null && H(c, "x-amz-website-redirect-location") is null && algorithm is null)
            throw S3Errors.Invalid("This copy request is illegal because it is trying to copy an object to itself without changing the object's metadata, storage class, website redirect location or encryption attributes.");

        Dictionary<string, string> headers;
        if (directive == "REPLACE") headers = ReadObjectHeaders(c.Http.Request);
        else
        {
            headers = new Dictionary<string, string>(source.Headers, StringComparer.OrdinalIgnoreCase);
            if (H(c, "x-amz-website-redirect-location") is { } redirect) headers["x-amz-website-redirect-location"] = redirect;
        }
        // The data is read and written again under the destination's own data key, so the copy never shares ciphertext with its source.
        var calculators = algorithm is null ? [] : new Dictionary<string, Checksum> { [algorithm] = Checksum.Create(algorithm) };
        Stored stored;
        await using (var sourceStream = OpenObject(c.Principal, sourceBucket, source.Key, source.Segments, 0, source.Size))
            stored = await StoreAsync(c, bucket, key, kms, sourceStream, MaxObjectBytes, chunk => { foreach (var k in calculators.Values) k.Append(chunk.Span); });
        var etag = stored.Md5;
        var checksums = new Dictionary<string, string>();
        if (algorithm is not null) foreach (var (a, k) in calculators) checksums[a] = Convert.ToBase64String(k.Finish());
        else foreach (var a in Checksum.Algorithms) if (source.Checksums.TryGetValue(a, out var v) && !v.Contains('-')) checksums[a] = v;

        var row = new ObjectRow
        {
            Key = key, Size = source.Size, Etag = etag, Modified = c.Now.ToUnixTimeMilliseconds(), StorageClass = storage, Headers = headers,
            Tags = replaceTags ? requestTags : new Dictionary<string, string>(source.Tags), Checksums = checksums, Acl = acl,
            Segments = [new Segment(stored.Id, stored.Length, stored.Dek)], Encryption = encryption, Kms = kms, Owner = bucket.Account,
        };
        Db.Write(s => Publish(s, bucket.Name, row));
        var h = c.Http.Response.Headers;
        if (Versioned(sourceBucket, source)) h["x-amz-copy-source-version-id"] = source.Version;
        if (Versioned(bucket, row)) h["x-amz-version-id"] = row.Version;
        if (encryption is not null) h["x-amz-server-side-encryption"] = encryption;
        if (kms is not null) h["x-amz-server-side-encryption-aws-kms-key-id"] = kms;
        await Xml(c, X("CopyObjectResult", X("ETag", Quote(etag)), X("LastModified", IsoMs(row.ModifiedTime)),
            ChecksumElements(checksums, "Checksum").Elements(), checksums.Count > 0 ? X("ChecksumType", "FULL_OBJECT") : null));
        Notify(c, bucket, "ObjectCreated:Copy", row);
    }

    private async Task UploadPartCopyAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var key = r.Key!;
        var (upload, part) = RequireUploadForPart(r, bucket, key);
        Gate(c, bucket, "s3:PutObject", ObjectArn(bucket.Name, key), PutConditions(c, []));
        var (sourceBucket, source) = ReadCopySource(c);
        long start = 0, length = source.Size;
        if (H(c, "x-amz-copy-source-range") is { } range)
        {
            var spec = range.StartsWith("bytes=", StringComparison.Ordinal) ? range[6..].Split('-') : [];
            if (spec.Length != 2 || !long.TryParse(spec[0], NumberStyles.None, CultureInfo.InvariantCulture, out var a) || !long.TryParse(spec[1], NumberStyles.None, CultureInfo.InvariantCulture, out var b) || b < a)
                throw S3Errors.InvalidArgument("The x-amz-copy-source-range value must be of the form bytes=first-last where first and last are the zero-based offsets of the first and last bytes to copy", "x-amz-copy-source-range", range);
            if (a >= source.Size) throw S3Errors.Make("InvalidRequest", $"The specified copy range is invalid for the source object size {source.Size}");
            start = a;
            length = Math.Min(b, source.Size - 1) - a + 1;
        }
        // The copied range becomes its own blob so the part stays valid whatever happens to the source object.
        await using var stream = OpenObject(c.Principal, sourceBucket, source.Key, source.Segments, start, length);
        var calculators = upload.Algorithm is null ? [] : new Dictionary<string, Checksum> { [upload.Algorithm] = Checksum.Create(upload.Algorithm) };
        var blob = await StoreAsync(c, bucket, key, upload.Kms, stream, MaxObjectBytes, chunk => { foreach (var k in calculators.Values) k.Append(chunk.Span); });
        var checksums = calculators.ToDictionary(p => p.Key, p => Convert.ToBase64String(p.Value.Finish()));
        var now = c.Now.ToUnixTimeMilliseconds();
        SavePart(upload.Id, part, blob, checksums, now);
        if (Versioned(sourceBucket, source)) c.Http.Response.Headers["x-amz-copy-source-version-id"] = source.Version;
        await Xml(c, X("CopyPartResult", X("ETag", Quote(blob.Md5)), X("LastModified", IsoMs(DateTimeOffset.FromUnixTimeMilliseconds(now))),
            ChecksumElements(checksums, "Checksum").Elements()));
    }
}
