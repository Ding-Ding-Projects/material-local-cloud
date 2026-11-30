using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using LocalCloud.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    private static readonly XNamespace Ns = XmlNs;
    private const int MaxConfigBody = 1024 * 1024;
    private static readonly string[] StorageClasses = ["STANDARD", "REDUCED_REDUNDANCY", "STANDARD_IA", "ONEZONE_IA", "INTELLIGENT_TIERING", "GLACIER", "DEEP_ARCHIVE", "GLACIER_IR"];

    // ---------- storage ----------

    private ServiceStore Db => _engine.Stores.Get("s3-global", "global", "s3", S3Schema.Sql);

    private static Bucket ReadBucket(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4), r.GetString(5));
    private const string BucketColumns = "name,account,region,created,versioning,ownership";

    private Bucket? FindBucket(string name) =>
        Db.Read(s => s.Query("SELECT " + BucketColumns + " FROM buckets WHERE name=$n", ReadBucket, ("$n", name)).FirstOrDefault());

    private Bucket RequireBucket(AwsContext c, string? name)
    {
        var bucket = FindBucket(name ?? "") ?? throw S3Errors.NoSuchBucket(name ?? "");
        if (c.Http.Request.Headers["x-amz-expected-bucket-owner"].ToString() is { Length: > 0 } expected && expected != bucket.Account)
            throw S3Errors.Denied();
        return bucket;
    }

    private string? Config(string bucket, string kind) =>
        Db.Read(s => s.Scalar<string>("SELECT body FROM bucket_config WHERE bucket=$b AND kind=$k", ("$b", bucket), ("$k", kind)));

    private void SetConfig(string bucket, string kind, string body) =>
        Db.Write(s => s.Run("INSERT INTO bucket_config VALUES($b,$k,$body) ON CONFLICT(bucket,kind) DO UPDATE SET body=excluded.body", ("$b", bucket), ("$k", kind), ("$body", body)));

    private static ObjectRow? LatestRow(ServiceStore.Session s, string bucket, string key) =>
        s.Query("SELECT " + ObjectRow.Columns + " FROM objects WHERE bucket=$b AND key=$k AND latest=1", ObjectRow.Read, ("$b", bucket), ("$k", key)).FirstOrDefault();

    private static ObjectRow? VersionRow(ServiceStore.Session s, string bucket, string key, string version) =>
        s.Query("SELECT " + ObjectRow.Columns + " FROM objects WHERE bucket=$b AND key=$k AND version=$v", ObjectRow.Read, ("$b", bucket), ("$k", key), ("$v", version)).FirstOrDefault();

    /// <summary>The row a request names: a given version, or the latest.</summary>
    private ObjectRow? FindObject(string bucket, string key, string? version) =>
        Db.Read(s => version is null ? LatestRow(s, bucket, key) : VersionRow(s, bucket, key, version));

    private static long NextSeq(ServiceStore.Session s)
    {
        s.Run("UPDATE counters SET v=v+1 WHERE name='seq'");
        return s.Scalar<long>("SELECT v FROM counters WHERE name='seq'");
    }

    private static string NewVersionId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    private static string NewUploadId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));

    private static string ObjectArn(string bucket, string? key = null) => key is null ? $"arn:aws:s3:::{bucket}" : $"arn:aws:s3:::{bucket}/{key}";

    /// <summary>Writes an object version or delete marker as the newest version, following the bucket's versioning state. Returns the stored row.</summary>
    private static ObjectRow Publish(ServiceStore.Session db, string bucket, ObjectRow row, Action<ObjectRow?>? precondition = null)
    {
        var state = db.Scalar<string>("SELECT versioning FROM buckets WHERE name=$n", ("$n", bucket)) ?? throw S3Errors.NoSuchBucket(bucket);
        var current = LatestRow(db, bucket, row.Key);
        precondition?.Invoke(current);
        row.Bucket = bucket;
        row.Latest = true;
        row.Seq = NextSeq(db);
        db.Run("UPDATE objects SET latest=0 WHERE bucket=$b AND key=$k AND latest=1", ("$b", bucket), ("$k", row.Key));
        if (state == "Enabled") row.Version = NewVersionId();
        else
        {
            row.Version = "null";
            db.Run("DELETE FROM objects WHERE bucket=$b AND key=$k AND version='null'", ("$b", bucket), ("$k", row.Key));
        }
        row.Insert(db);
        return row;
    }

    private static string VersionHeaderValue(Bucket bucket, ObjectRow row) => row.Version;
    private static bool Versioned(Bucket bucket, ObjectRow row) => bucket.Versioning != "" || row.Version != "null";

    // ---------- request helpers ----------

    private static string? H(AwsContext c, string name) => c.Http.Request.Headers.TryGetValue(name, out var v) && v.Count > 0 ? v[0] : null;
    private static string Quote(string etag) => "\"" + etag + "\"";
    private static string Rfc1123(DateTimeOffset t) => t.UtcDateTime.ToString("R", CultureInfo.InvariantCulture);
    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.000'Z'", CultureInfo.InvariantCulture);
    private static string IsoMs(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static XElement X(string name, params object?[] content) => new(Ns + name, content);
    private Task Xml(AwsContext c, XElement root, int status = 200)
    {
        // A key may hold characters XML 1.0 cannot carry. They are written as character references, as the published service does,
        // so a listing never fails because of what some caller stored.
        var any = false;
        foreach (var text in root.DescendantNodes().OfType<XText>())
        {
            if (text.Value.All(IsXmlSafe)) continue;
            any = true;
            text.Value = string.Concat(EscapedChars(text.Value));
        }
        c.Http.Response.StatusCode = status;
        c.Http.Response.ContentType = "application/xml";
        var body = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" + root.ToString(SaveOptions.DisableFormatting);
        if (any) body = System.Text.RegularExpressions.Regex.Replace(body, "\uFDD0([0-9A-F]+)\uFDD1", m => "&#x" + m.Groups[1].Value + ";");
        return c.Http.Response.WriteAsync(body, c.Cancel);
    }

    private static bool IsXmlSafe(char ch) => XmlConvert.IsXmlChar(ch) || char.IsSurrogate(ch);

    private static IEnumerable<string> EscapedChars(string value) =>
        value.Select(ch => IsXmlSafe(ch) ? ch.ToString() : "\uFDD0" + ((int)ch).ToString("X", CultureInfo.InvariantCulture) + "\uFDD1");

    private static string UrlEncode(string text) => SigV4.Encode(text).Replace("%2F", "/", StringComparison.Ordinal);

    /// <summary>Applies the encoding-type=url option to a key or prefix in a listing.</summary>
    private static string Shown(string value, bool encode) => encode ? SigV4.Encode(value).Replace("%2F", "/", StringComparison.Ordinal) : value;

    private static bool WantsEncoding(S3Request r)
    {
        var type = r.Param("encoding-type");
        if (type is null) return false;
        return type == "url" ? true : throw S3Errors.InvalidArgument("Invalid Encoding Method specified in Request", "encoding-type", type);
    }

    private static XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
    private static IEnumerable<XElement> Children(XElement? parent, string name) => parent?.Elements().Where(e => e.Name.LocalName == name) ?? [];
    private static string? Text(XElement? parent, string name) => Child(parent, name)?.Value;

    private static XDocument ParseXml(byte[] body)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(body), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxConfigBody * 2 });
            return XDocument.Load(reader);
        }
        catch (XmlException) { throw S3Errors.MalformedXml(); }
    }

    /// <summary>Reads a small request document. Checks the body against its declared SHA-256 and Content-MD5.</summary>
    private async Task<byte[]> ReadBodyAsync(AwsContext c, int max = MaxConfigBody)
    {
        var memory = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int count;
        while ((count = await c.BodyStream.ReadAsync(buffer, c.Cancel)) > 0)
        {
            if (memory.Length + count > max) throw S3Errors.Make("MaxMessageLengthExceeded", "Your request was too big.", 400, ("MaxSizeAllowed", max.ToString(CultureInfo.InvariantCulture)));
            memory.Write(buffer, 0, count);
        }
        var bytes = memory.ToArray();
        VerifyDigests(c, SHA256.HashData(bytes), MD5.HashData(bytes), bytes.Length);
        return bytes;
    }

    private async Task<XDocument> ReadXmlAsync(AwsContext c)
    {
        var bytes = await ReadBodyAsync(c);
        if (bytes.Length == 0) throw S3Errors.MalformedXml();
        return ParseXml(bytes);
    }

    private static void VerifyDigests(AwsContext c, byte[] sha256, byte[] md5, long length)
    {
        var declared = c.PayloadHash ?? H(c, "x-amz-content-sha256") ?? "";
        if (declared.Length == 64 && declared.All(char.IsAsciiHexDigit) && !string.Equals(declared, Convert.ToHexStringLower(sha256), StringComparison.OrdinalIgnoreCase))
            throw S3Errors.Make("XAmzContentSHA256Mismatch", "The provided 'x-amz-content-sha256' header does not match what was computed.", 400,
                ("ClientComputedContentSHA256", declared), ("S3ComputedContentSHA256", Convert.ToHexStringLower(sha256)));
        if (H(c, "Content-MD5") is { } given)
        {
            var raw = new byte[16];
            if (!Convert.TryFromBase64String(given, raw, out var written) || written != 16)
                throw S3Errors.Make("InvalidDigest", "The Content-MD5 you specified was invalid.");
            if (!CryptographicOperations.FixedTimeEquals(raw, md5))
                throw S3Errors.Make("BadDigest", "The Content-MD5 you specified did not match what we received.", 400,
                    ("ExpectedDigest", Convert.ToHexStringLower(raw)), ("CalculatedDigest", Convert.ToHexStringLower(md5)));
        }
        if (H(c, "x-amz-decoded-content-length") is { } decoded && (!long.TryParse(decoded, NumberStyles.None, CultureInfo.InvariantCulture, out var expected) || expected != length))
            throw S3Errors.Make("IncompleteBody", "You did not provide the number of bytes specified by the Content-Length HTTP header.", 400,
                ("NumberBytesExpected", decoded), ("NumberBytesProvided", length.ToString(CultureInfo.InvariantCulture)));
    }

    private sealed record Ingested(Stored Blob, Dictionary<string, string> Checksums);

    /// <summary>
    /// Streams a request body into a blob while computing every requested checksum, then verifies the declared
    /// SHA-256, Content-MD5, decoded length and checksums from headers or trailers. Nothing is stored when a check fails.
    /// </summary>
    private async Task<Ingested> IngestAsync(AwsContext c, Bucket bucket, string key, string? kmsArn, long? limit = null, string? alsoCompute = null)
    {
        var headerValues = new Dictionary<string, string>();
        foreach (var a in Checksum.Algorithms)
            if (H(c, "x-amz-checksum-" + a) is { } value) headerValues[a] = value;
        if (headerValues.Count > 1) throw S3Errors.Invalid("Expecting a single x-amz-checksum- header. Multiple checksum Types are not allowed.");
        var algorithms = new HashSet<string>(headerValues.Keys);
        foreach (var t in (H(c, "x-amz-trailer") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var name = t.ToLowerInvariant();
            if (!name.StartsWith("x-amz-checksum-", StringComparison.Ordinal) || !Checksum.Algorithms.Contains(name[15..]))
                throw S3Errors.Invalid("The value of the x-amz-trailer header is not supported.");
            algorithms.Add(name[15..]);
        }
        var hint = (H(c, "x-amz-sdk-checksum-algorithm") ?? H(c, "x-amz-checksum-algorithm"))?.ToLowerInvariant();
        if (hint is not null)
        {
            if (!Checksum.Algorithms.Contains(hint)) throw S3Errors.InvalidArgument("Checksum algorithm provided is unsupported. Please try again with any of the valid types: [CRC32, CRC32C, CRC64NVME, SHA1, SHA256]", "x-amz-sdk-checksum-algorithm", hint);
            algorithms.Add(hint);
        }
        if (alsoCompute is not null) algorithms.Add(alsoCompute);
        var calculators = algorithms.ToDictionary(a => a, Checksum.Create);
        var blob = await StoreAsync(c, bucket, key, kmsArn, c.BodyStream, limit, chunk => { foreach (var k in calculators.Values) k.Append(chunk.Span); });
        VerifyDigests(c, blob.Sha256, Convert.FromHexString(blob.Md5), blob.Length);
        var trailers = (c.BodyStream as AwsChunkedStream)?.Trailers;
        var computed = new Dictionary<string, string>();
        foreach (var (algorithm, calculator) in calculators)
        {
            var actual = Convert.ToBase64String(calculator.Finish());
            computed[algorithm] = actual;
            var expected = headerValues.GetValueOrDefault(algorithm) ?? (trailers is not null && trailers.TryGetValue("x-amz-checksum-" + algorithm, out var t) ? t : null);
            if (expected is null) continue;
            var raw = new byte[64];
            if (!Convert.TryFromBase64String(expected, raw, out var written) || written != Checksum.Size(algorithm))
                throw S3Errors.Invalid($"Value for x-amz-checksum-{algorithm} header is invalid.");
            if (expected != actual)
                throw S3Errors.Make("BadDigest", $"The {algorithm.ToUpperInvariant()} you specified did not match the calculated checksum.");
        }
        foreach (var t in (H(c, "x-amz-trailer") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (trailers is null || !trailers.ContainsKey(t.ToLowerInvariant()))
                throw S3Errors.Invalid("The request declared a trailing checksum that was not sent.");
        return new Ingested(blob, computed);
    }

    // ---------- headers and metadata ----------

    private static Dictionary<string, string> ReadObjectHeaders(HttpRequest request)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "Content-Type", "Content-Disposition", "Content-Encoding", "Content-Language", "Cache-Control", "Expires", "x-amz-website-redirect-location" })
        {
            if (!request.Headers.TryGetValue(name, out var value) || value.Count == 0) continue;
            var text = value[0]!;
            if (name == "Content-Encoding")
            {
                text = string.Join(", ", text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(p => !p.Equals("aws-chunked", StringComparison.OrdinalIgnoreCase)));
                if (text.Length == 0) continue;
            }
            headers[name] = text;
        }
        var meta = 0;
        foreach (var (key, value) in request.Headers)
        {
            if (!key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase)) continue;
            var text = value.ToString();
            meta += Encoding.UTF8.GetByteCount(key) - 11 + Encoding.UTF8.GetByteCount(text);
            headers[key.ToLowerInvariant()] = text;
        }
        if (meta > 2048) throw S3Errors.Make("MetadataTooLarge", "Your metadata headers exceed the maximum allowed metadata size.", 400, ("MaxSizeAllowed", "2048"), ("Size", meta.ToString(CultureInfo.InvariantCulture)));
        if (!headers.ContainsKey("Content-Type")) headers["Content-Type"] = "binary/octet-stream";
        return headers;
    }

    private static string ReadStorageClass(AwsContext c)
    {
        var value = H(c, "x-amz-storage-class") ?? "STANDARD";
        return StorageClasses.Contains(value) ? value : throw S3Errors.InvalidArgument("Unsupported storage class", "x-amz-storage-class", value);
    }

    private static Dictionary<string, string> ParseTagHeader(string? text)
    {
        var tags = new Dictionary<string, string>();
        if (string.IsNullOrEmpty(text)) return tags;
        foreach (var (k, v) in QueryHelpers.ParseQuery("?" + text)) tags[k] = v.ToString();
        return ValidateTags(tags);
    }

    private static Dictionary<string, string> ValidateTags(Dictionary<string, string> tags, int max = 10)
    {
        if (tags.Count > max) throw S3Errors.Make("BadRequest", $"Object tags cannot be greater than {max}");
        foreach (var (k, v) in tags)
        {
            if (k.Length is < 1 or > 128) throw S3Errors.Make("InvalidTag", "The TagKey you have provided is invalid");
            if (v.Length > 256) throw S3Errors.Make("InvalidTag", "The TagValue you have provided is invalid");
            if (k.StartsWith("aws:", StringComparison.OrdinalIgnoreCase)) throw S3Errors.Make("InvalidTag", "Your TagKey cannot be prefixed with aws:");
        }
        return tags;
    }

    private static Dictionary<string, string> ParseTagSet(XDocument document)
    {
        var set = Child(document.Root, "TagSet") ?? throw S3Errors.MalformedXml();
        var tags = new Dictionary<string, string>();
        foreach (var tag in Children(set, "Tag"))
        {
            var key = Text(tag, "Key") ?? throw S3Errors.MalformedXml();
            if (!tags.TryAdd(key, Text(tag, "Value") ?? "")) throw S3Errors.Make("InvalidTag", "Cannot provide multiple Tags with the same key");
        }
        return ValidateTags(tags);
    }

    private static XElement TagSetXml(Dictionary<string, string> tags) =>
        X("TagSet", tags.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => X("Tag", X("Key", t.Key), X("Value", t.Value))));

    /// <summary>Chooses the encryption recorded for a new object: the request's choice, else the bucket default.</summary>
    private (string Algorithm, string? KmsArn) ResolveEncryption(AwsContext c, Bucket bucket, string key) =>
        ResolveEncryption(c, bucket, key, H(c, "x-amz-server-side-encryption-customer-algorithm") is not null, H(c, "x-amz-server-side-encryption"), H(c, "x-amz-server-side-encryption-aws-kms-key-id"));

    private (string Algorithm, string? KmsArn) ResolveEncryption(AwsContext c, Bucket bucket, string key, bool customerKey, string? algorithm, string? keyId)
    {
        if (customerKey) throw AwsException.NotBuilt("s3", "customer-provided encryption keys (SSE-C)");
        if (algorithm is null && Config(bucket.Name, "encryption") is { } config)
        {
            var rule = Child(ParseXml(Encoding.UTF8.GetBytes(config)).Root, "Rule");
            var by = Child(rule, "ApplyServerSideEncryptionByDefault");
            algorithm = Text(by, "SSEAlgorithm");
            keyId ??= Text(by, "KMSMasterKeyID");
        }
        algorithm ??= "AES256";
        switch (algorithm)
        {
            case "AES256": return (algorithm, null);
            case "aws:kms":
                keyId ??= "alias/aws/s3";
                if (_engine.KeyService is not { } keys)
                    throw S3Errors.Make("NotImplemented", "Server-side encryption with aws:kms needs the key management service, which is not available in this engine.", 501);
                try { keys.Encrypt(c.Principal, bucket.Account, bucket.Region, keyId, RandomNumberGenerator.GetBytes(32), KmsContext(bucket.Name, key), out var arn); return (algorithm, arn); }
                catch (AwsException e) { throw FromKms(e); }
            case "aws:kms:dsse": throw AwsException.NotBuilt("s3", "aws:kms:dsse");
            default: throw S3Errors.InvalidArgument("The encryption method specified is not supported", "x-amz-server-side-encryption", algorithm);
        }
    }

    // ---------- conditional headers ----------

    private static bool EtagMatches(string header, string etag)
    {
        foreach (var part in header.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "*") return true;
            var value = part.StartsWith("W/", StringComparison.Ordinal) ? part[2..] : part;
            if (value.Trim('"') == etag) return true;
        }
        return false;
    }

    private static DateTimeOffset? HttpDate(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;

    private static DateTimeOffset Seconds(DateTimeOffset t) => DateTimeOffset.FromUnixTimeSeconds(t.ToUnixTimeSeconds());

    /// <summary>Evaluates read preconditions. Reads answer 304 where copies answer 412.</summary>
    private static void CheckReadConditions(ObjectRow o, string? ifMatch, string? ifNoneMatch, string? ifModified, string? ifUnmodified, bool copy)
    {
        var modified = Seconds(o.ModifiedTime);
        var matched = ifMatch is not null && EtagMatches(ifMatch, o.Etag);
        if (ifMatch is not null && !matched) throw S3Errors.Make("PreconditionFailed", "At least one of the pre-conditions you specified did not hold", 412, ("Condition", copy ? "x-amz-copy-source-If-Match" : "If-Match"));
        if (ifUnmodified is not null && ifMatch is null && HttpDate(ifUnmodified) is { } u && modified > u)
            throw S3Errors.Make("PreconditionFailed", "At least one of the pre-conditions you specified did not hold", 412, ("Condition", copy ? "x-amz-copy-source-If-Unmodified-Since" : "If-Unmodified-Since"));
        var noneMatched = ifNoneMatch is not null && EtagMatches(ifNoneMatch, o.Etag);
        if (noneMatched)
        {
            if (copy) throw S3Errors.Make("PreconditionFailed", "At least one of the pre-conditions you specified did not hold", 412, ("Condition", "x-amz-copy-source-If-None-Match"));
            throw new AwsException("NotModified", "Not Modified", 304);
        }
        if (ifModified is not null && ifNoneMatch is null && HttpDate(ifModified) is { } m && modified <= m)
        {
            if (copy) throw S3Errors.Make("PreconditionFailed", "At least one of the pre-conditions you specified did not hold", 412, ("Condition", "x-amz-copy-source-If-Modified-Since"));
            throw new AwsException("NotModified", "Not Modified", 304);
        }
    }

    /// <summary>Conditional writes: If-None-Match: * only when absent, If-Match only when the current etag matches.</summary>
    private static Action<ObjectRow?> WriteCondition(AwsContext c, string key)
    {
        var none = H(c, "If-None-Match");
        var match = H(c, "If-Match");
        if (none is not null && none != "*") throw S3Errors.Make("NotImplemented", "A header you provided implies functionality that is not implemented", 501, ("Header", "If-None-Match"));
        return current =>
        {
            var exists = current is { Marker: false };
            if (none == "*" && exists) throw S3Errors.Make("PreconditionFailed", "At least one of the pre-conditions you specified did not hold", 412, ("Condition", "If-None-Match"));
            if (match is null) return;
            if (!exists) throw S3Errors.NoSuchKey(key);
            if (!EtagMatches(match, current!.Etag)) throw S3Errors.Make("PreconditionFailed", "At least one of the pre-conditions you specified did not hold", 412, ("Condition", "If-Match"));
        };
    }

    private static string? Raw(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetString() : null;
}
