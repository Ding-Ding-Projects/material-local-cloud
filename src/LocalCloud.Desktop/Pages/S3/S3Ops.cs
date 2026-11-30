using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.S3;

public sealed record BucketInfo(string Name, DateTimeOffset Created);
public sealed record S3Item(string Key, bool Folder, long Size, DateTimeOffset? Modified, string ETag, string StorageClass)
{
    public string Name => Key.TrimEnd('/')[(Key.TrimEnd('/').LastIndexOf('/') + 1)..];
    public override string ToString() => $"{Key}|{Size}|{Modified}|{ETag}";
}
public sealed record ObjectPage(IReadOnlyList<S3Item> Items, string? Next);
public sealed record VersionItem(string Key, string VersionId, bool Latest, bool DeleteMarker, long Size, DateTimeOffset? Modified);
public sealed record ObjectData(byte[] Bytes, string ContentType, string ETag, DateTimeOffset? Modified, IReadOnlyDictionary<string, string> Metadata);
public sealed record PublicAccess(bool BlockAcls, bool IgnoreAcls, bool BlockPolicy, bool RestrictBuckets);
public sealed record LifecycleRule(string Id, string Prefix, bool Enabled, int? ExpireDays, int? NoncurrentDays, int? AbortUploadDays);
public sealed record CorsRule(IReadOnlyList<string> Origins, IReadOnlyList<string> Methods, IReadOnlyList<string> Headers, IReadOnlyList<string> Expose, int? MaxAge);
public sealed record NotificationRule(string Id, string Kind, string Arn, IReadOnlyList<string> Events, string Prefix, string Suffix);
public sealed record WebsiteConfig(string Index, string Error);

/// <summary>Bucket and object calls against the engine's REST interface. No drawing in here, so the checks run them without a window.</summary>
public sealed class S3Ops(EngineClient client)
{
    private static readonly XNamespace Ns = "http://s3.amazonaws.com/doc/2006-03-01/";
    public const int MultipartThreshold = 16 * 1024 * 1024;
    public const int PartSize = 8 * 1024 * 1024;
    private static readonly Dictionary<string, string> NoHeaders = [];

    public static string BucketPath(string bucket) => "/" + bucket;
    public static string ObjectPath(string bucket, string key) => "/" + bucket + "/" + string.Join('/', key.Split('/').Select(EngineClient.Encode));

    private async Task<XElement> Xml(HttpMethod method, string path, string query = "", XElement? body = null)
    {
        var bytes = body is null ? [] : Encoding.UTF8.GetBytes(body.ToString(SaveOptions.DisableFormatting));
        using var response = await client.RestAsync("s3", method, path, query, bytes, body is null ? null : new() { ["content-type"] = "application/xml" });
        var text = await response.Content.ReadAsStringAsync();
        return text.Length == 0 ? new XElement("Empty") : Plain(XElement.Parse(text));
    }

    private async Task Send(HttpMethod method, string path, string query = "", XElement? body = null)
    {
        var bytes = body is null ? [] : Encoding.UTF8.GetBytes(body.ToString(SaveOptions.DisableFormatting));
        using var response = await client.RestAsync("s3", method, path, query, bytes, body is null ? null : new() { ["content-type"] = "application/xml" });
    }

    private static XElement Plain(XElement e) { foreach (var x in e.DescendantsAndSelf()) x.Name = x.Name.LocalName; return e; }
    private static string Text(XElement? e, string name) => e?.Element(name)?.Value ?? "";
    private static DateTimeOffset? Date(string s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
    private static long Long(string s) => long.TryParse(s, CultureInfo.InvariantCulture, out var n) ? n : 0;
    private static XElement El(string name, params object[] content) => new(Ns + name, content);

    // ---- buckets --------------------------------------------------------------------------------------------

    public async Task<List<BucketInfo>> BucketsAsync() =>
        (await Xml(HttpMethod.Get, "/")).Descendants("Bucket").Select(b => new BucketInfo(Text(b, "Name"), Date(Text(b, "CreationDate")) ?? default)).OrderBy(b => b.Name, StringComparer.Ordinal).ToList();

    public static bool ValidBucketName(string name) =>
        name.Length is >= 3 and <= 63 && System.Text.RegularExpressions.Regex.IsMatch(name, "^[a-z0-9][a-z0-9.-]*[a-z0-9]$") && !name.Contains("..", StringComparison.Ordinal) && !System.Text.RegularExpressions.Regex.IsMatch(name, @"^\d+\.\d+\.\d+\.\d+$");

    public Task CreateBucketAsync(string name, string region)
    {
        var body = region == "us-east-1" ? null : El("CreateBucketConfiguration", El("LocationConstraint", region));
        return Send(HttpMethod.Put, BucketPath(name), "", body);
    }

    public Task DeleteBucketAsync(string name) => Send(HttpMethod.Delete, BucketPath(name));

    /// <summary>Deletes every object, version and delete marker. Returns how many were removed.</summary>
    public async Task<int> EmptyBucketAsync(string bucket)
    {
        var removed = 0;
        // Each round removes what it listed. A round that removes nothing stops the loop, so an engine that keeps an entry cannot hold it forever.
        for (var round = 0; round < 50; round++)
        {
            var versions = await VersionsAsync(bucket, null, 1000);
            if (versions.Count == 0) break;
            var done = 0;
            foreach (var chunk in versions.Chunk(500)) done += await DeleteObjectsAsync(bucket, chunk.Select(v => (v.Key, v.VersionId.Length == 0 ? null : v.VersionId)).ToList());
            removed += done;
            if (done == 0) throw new InvalidOperationException("The engine kept " + versions.Count + " entries while the bucket was being emptied.");
        }
        return removed;
    }

    public async Task<string> VersioningAsync(string bucket) => Text(await Xml(HttpMethod.Get, BucketPath(bucket), "versioning"), "Status") is { Length: > 0 } s ? s : "Off";
    public Task SetVersioningAsync(string bucket, bool enabled) => Send(HttpMethod.Put, BucketPath(bucket), "versioning", El("VersioningConfiguration", El("Status", enabled ? "Enabled" : "Suspended")));

    // ---- objects --------------------------------------------------------------------------------------------

    public async Task<ObjectPage> ListAsync(string bucket, string prefix, string? token = null, int max = 1000, bool folders = true)
    {
        var query = "list-type=2&max-keys=" + max + (folders ? "&delimiter=" + Uri.EscapeDataString("/") : "") + (prefix.Length > 0 ? "&prefix=" + EngineClient.Encode(prefix) : "") + (token is null ? "" : "&continuation-token=" + EngineClient.Encode(token));
        var root = await Xml(HttpMethod.Get, BucketPath(bucket), query);
        var items = new List<S3Item>();
        items.AddRange(root.Elements("CommonPrefixes").Select(p => new S3Item(Text(p, "Prefix"), true, 0, null, "", "")));
        items.AddRange(root.Elements("Contents").Select(c => new S3Item(Text(c, "Key"), Text(c, "Key").EndsWith('/') && Long(Text(c, "Size")) == 0, Long(Text(c, "Size")), Date(Text(c, "LastModified")), Text(c, "ETag").Trim('"'), Text(c, "StorageClass"))).Where(i => i.Key != prefix));
        return new ObjectPage(items, Text(root, "IsTruncated") == "true" ? Text(root, "NextContinuationToken") : null);
    }

    /// <summary>Every key under a prefix, without folders, across pages.</summary>
    public async Task<List<S3Item>> AllUnderAsync(string bucket, string prefix)
    {
        var all = new List<S3Item>(); string? token = null;
        do { var page = await ListAsync(bucket, prefix, token, 1000, false); all.AddRange(page.Items); token = page.Next; } while (token is not null);
        return all;
    }

    public async Task PutAsync(string bucket, string key, byte[] data, string contentType = "application/octet-stream", IReadOnlyDictionary<string, string>? metadata = null)
    {
        var headers = new Dictionary<string, string> { ["content-type"] = contentType };
        foreach (var (k, v) in metadata ?? new Dictionary<string, string>()) headers["x-amz-meta-" + k.ToLowerInvariant()] = v;
        using var response = await client.RestAsync("s3", HttpMethod.Put, ObjectPath(bucket, key), "", data, headers);
    }

    public Task CreateFolderAsync(string bucket, string prefix) => PutAsync(bucket, prefix.EndsWith('/') ? prefix : prefix + "/", []);

    public async Task<ObjectData> GetAsync(string bucket, string key, string? versionId = null)
    {
        using var response = await client.RestAsync("s3", HttpMethod.Get, ObjectPath(bucket, key), versionId is null ? "" : "versionId=" + EngineClient.Encode(versionId));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        var meta = response.Headers.Where(h => h.Key.StartsWith("x-amz-meta-", StringComparison.OrdinalIgnoreCase)).ToDictionary(h => h.Key[11..], h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        return new ObjectData(bytes, response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream", response.Headers.ETag?.Tag.Trim('"') ?? "", response.Content.Headers.LastModified, meta);
    }

    public async Task<bool> ExistsAsync(string bucket, string key)
    {
        try { using var response = await client.RestAsync("s3", HttpMethod.Head, ObjectPath(bucket, key)); return true; }
        catch (EngineException e) when (e.Status == 404 || e.Code is "NotFound" or "NoSuchKey") { return false; }
    }

    public async Task DeleteAsync(string bucket, string key, string? versionId = null)
    {
        using var response = await client.RestAsync("s3", HttpMethod.Delete, ObjectPath(bucket, key), versionId is null ? "" : "versionId=" + EngineClient.Encode(versionId));
    }

    public async Task<int> DeleteObjectsAsync(string bucket, IReadOnlyList<(string Key, string? VersionId)> keys)
    {
        var objects = keys.Select(k => El("Object", El("Key", k.Key), k.VersionId is null ? null! : El("VersionId", k.VersionId)));
        var body = El("Delete", El("Quiet", "true"), objects.Cast<object>().ToArray());
        var bytes = Encoding.UTF8.GetBytes(body.ToString(SaveOptions.DisableFormatting));
        using var response = await client.RestAsync("s3", HttpMethod.Post, BucketPath(bucket), "delete", bytes, new() { ["content-type"] = "application/xml", ["content-md5"] = Convert.ToBase64String(MD5.HashData(bytes)) });
        var text = await response.Content.ReadAsStringAsync();
        var errors = text.Length == 0 ? 0 : Plain(XElement.Parse(text)).Descendants("Error").Count();
        return keys.Count - errors;
    }

    /// <summary>Deletes every key under a folder prefix.</summary>
    public async Task<int> DeleteFolderAsync(string bucket, string prefix)
    {
        var all = await AllUnderAsync(bucket, prefix);
        var done = 0;
        foreach (var chunk in all.Chunk(500)) done += await DeleteObjectsAsync(bucket, chunk.Select(i => (i.Key, (string?)null)).ToList());
        return done;
    }

    public async Task CopyAsync(string bucket, string sourceKey, string destinationKey, string? sourceVersion = null)
    {
        var source = "/" + bucket + "/" + string.Join('/', sourceKey.Split('/').Select(EngineClient.Encode)) + (sourceVersion is null ? "" : "?versionId=" + EngineClient.Encode(sourceVersion));
        using var response = await client.RestAsync("s3", HttpMethod.Put, ObjectPath(bucket, destinationKey), "", [], new() { ["x-amz-copy-source"] = source });
    }

    /// <summary>Makes an old version the current one again by writing its bytes as a new version. A copy onto itself is refused by the engine.</summary>
    public async Task RestoreVersionAsync(string bucket, string key, string versionId)
    {
        var old = await GetAsync(bucket, key, versionId);
        await PutAsync(bucket, key, old.Bytes, old.ContentType.Split(';')[0], old.Metadata);
    }

    /// <summary>Uploads a file, in parts when it is large. <paramref name="progress"/> gets the bytes sent so far.</summary>
    public async Task UploadAsync(string bucket, string key, string path, string contentType, Action<long>? progress = null, CancellationToken cancel = default)
    {
        var length = new FileInfo(path).Length;
        if (length <= MultipartThreshold) { await PutAsync(bucket, key, await File.ReadAllBytesAsync(path, cancel), contentType); progress?.Invoke(length); return; }
        var started = await Xml(HttpMethod.Post, ObjectPath(bucket, key), "uploads");
        var id = Text(started, "UploadId");
        try
        {
            var parts = new List<(int Number, string ETag)>();
            await using var stream = File.OpenRead(path);
            var buffer = new byte[PartSize]; var number = 1; long sent = 0;
            while (true)
            {
                var read = 0;
                while (read < buffer.Length) { var n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read), cancel); if (n == 0) break; read += n; }
                if (read == 0) break;
                using var response = await client.RestAsync("s3", HttpMethod.Put, ObjectPath(bucket, key), $"partNumber={number}&uploadId={EngineClient.Encode(id)}", buffer[..read], null, cancel);
                parts.Add((number, response.Headers.ETag?.Tag ?? ""));
                sent += read; progress?.Invoke(sent); number++;
            }
            await Send(HttpMethod.Post, ObjectPath(bucket, key), "uploadId=" + EngineClient.Encode(id), El("CompleteMultipartUpload", parts.Select(p => (object)El("Part", El("PartNumber", p.Number), El("ETag", p.ETag))).ToArray()));
        }
        catch (Exception) when (id.Length > 0)
        {
            try { await Send(HttpMethod.Delete, ObjectPath(bucket, key), "uploadId=" + EngineClient.Encode(id)); } catch (EngineException) { }
            throw;
        }
    }

    public async Task<List<VersionItem>> VersionsAsync(string bucket, string? prefix, int max = 1000)
    {
        var root = await Xml(HttpMethod.Get, BucketPath(bucket), "versions&max-keys=" + max + (string.IsNullOrEmpty(prefix) ? "" : "&prefix=" + EngineClient.Encode(prefix)));
        var all = new List<VersionItem>();
        foreach (var e in root.Elements().Where(x => x.Name.LocalName is "Version" or "DeleteMarker"))
            all.Add(new VersionItem(Text(e, "Key"), Text(e, "VersionId"), Text(e, "IsLatest") == "true", e.Name.LocalName == "DeleteMarker", Long(Text(e, "Size")), Date(Text(e, "LastModified"))));
        return all.OrderBy(v => v.Key, StringComparer.Ordinal).ThenByDescending(v => v.Modified).ToList();
    }

    // ---- tags -----------------------------------------------------------------------------------------------

    public async Task<Dictionary<string, string>> TagsAsync(string bucket, string? key = null)
    {
        try
        {
            var root = await Xml(HttpMethod.Get, key is null ? BucketPath(bucket) : ObjectPath(bucket, key), "tagging");
            return root.Descendants("Tag").ToDictionary(t => Text(t, "Key"), t => Text(t, "Value"), StringComparer.Ordinal);
        }
        catch (EngineException e) when (e.Code.StartsWith("NoSuchTagSet", StringComparison.Ordinal)) { return []; }
    }

    public Task SetTagsAsync(string bucket, string? key, IReadOnlyList<(string Key, string Value)> tags)
    {
        var path = key is null ? BucketPath(bucket) : ObjectPath(bucket, key);
        var list = tags.Where(t => t.Key.Trim().Length > 0).ToList();
        return list.Count == 0 ? Send(HttpMethod.Delete, path, "tagging") : Send(HttpMethod.Put, path, "tagging", El("Tagging", El("TagSet", list.Select(t => (object)El("Tag", El("Key", t.Key.Trim()), El("Value", t.Value))).ToArray())));
    }

    // ---- permissions ----------------------------------------------------------------------------------------

    public async Task<string?> PolicyAsync(string bucket)
    {
        try
        {
            using var response = await client.RestAsync("s3", HttpMethod.Get, BucketPath(bucket), "policy");
            return await response.Content.ReadAsStringAsync();
        }
        catch (EngineException e) when (e.Code.StartsWith("NoSuchBucketPolicy", StringComparison.Ordinal)) { return null; }
    }

    public async Task SetPolicyAsync(string bucket, string policy)
    {
        using var response = await client.RestAsync("s3", HttpMethod.Put, BucketPath(bucket), "policy", Encoding.UTF8.GetBytes(policy), new() { ["content-type"] = "application/json" });
    }

    public Task DeletePolicyAsync(string bucket) => Send(HttpMethod.Delete, BucketPath(bucket), "policy");

    public async Task<PublicAccess> PublicAccessAsync(string bucket)
    {
        try
        {
            var r = await Xml(HttpMethod.Get, BucketPath(bucket), "publicAccessBlock");
            bool B(string n) => Text(r, n) == "true";
            return new PublicAccess(B("BlockPublicAcls"), B("IgnorePublicAcls"), B("BlockPublicPolicy"), B("RestrictPublicBuckets"));
        }
        catch (EngineException e) when (e.Code.StartsWith("NoSuchPublicAccessBlock", StringComparison.Ordinal)) { return new PublicAccess(false, false, false, false); }
    }

    public Task SetPublicAccessAsync(string bucket, PublicAccess p) =>
        Send(HttpMethod.Put, BucketPath(bucket), "publicAccessBlock", El("PublicAccessBlockConfiguration", El("BlockPublicAcls", p.BlockAcls ? "true" : "false"), El("IgnorePublicAcls", p.IgnoreAcls ? "true" : "false"), El("BlockPublicPolicy", p.BlockPolicy ? "true" : "false"), El("RestrictPublicBuckets", p.RestrictBuckets ? "true" : "false")));

    public async Task<List<CorsRule>> CorsAsync(string bucket)
    {
        try
        {
            var r = await Xml(HttpMethod.Get, BucketPath(bucket), "cors");
            return r.Elements("CORSRule").Select(x => new CorsRule(x.Elements("AllowedOrigin").Select(v => v.Value).ToList(), x.Elements("AllowedMethod").Select(v => v.Value).ToList(), x.Elements("AllowedHeader").Select(v => v.Value).ToList(), x.Elements("ExposeHeader").Select(v => v.Value).ToList(), int.TryParse(Text(x, "MaxAgeSeconds"), out var m) ? m : null)).ToList();
        }
        catch (EngineException e) when (e.Code.StartsWith("NoSuchCORSConfiguration", StringComparison.Ordinal)) { return []; }
    }

    public Task SetCorsAsync(string bucket, IReadOnlyList<CorsRule> rules)
    {
        if (rules.Count == 0) return Send(HttpMethod.Delete, BucketPath(bucket), "cors");
        var elements = rules.Select(r =>
        {
            var e = El("CORSRule");
            foreach (var o in r.Origins) e.Add(El("AllowedOrigin", o));
            foreach (var m in r.Methods) e.Add(El("AllowedMethod", m));
            foreach (var h in r.Headers) e.Add(El("AllowedHeader", h));
            foreach (var x in r.Expose) e.Add(El("ExposeHeader", x));
            if (r.MaxAge is { } age) e.Add(El("MaxAgeSeconds", age));
            return (object)e;
        }).ToArray();
        return Send(HttpMethod.Put, BucketPath(bucket), "cors", El("CORSConfiguration", elements));
    }

    // ---- management -----------------------------------------------------------------------------------------

    public async Task<List<LifecycleRule>> LifecycleAsync(string bucket)
    {
        try
        {
            var r = await Xml(HttpMethod.Get, BucketPath(bucket), "lifecycle");
            return r.Elements("Rule").Select(x => new LifecycleRule(Text(x, "ID"), x.Element("Filter")?.Element("Prefix")?.Value ?? Text(x, "Prefix"), Text(x, "Status") == "Enabled",
                int.TryParse(x.Element("Expiration")?.Element("Days")?.Value, out var e) ? e : null, int.TryParse(x.Element("NoncurrentVersionExpiration")?.Element("NoncurrentDays")?.Value, out var n) ? n : null,
                int.TryParse(x.Element("AbortIncompleteMultipartUpload")?.Element("DaysAfterInitiation")?.Value, out var a) ? a : null)).ToList();
        }
        catch (EngineException e) when (e.Code.StartsWith("NoSuchLifecycleConfiguration", StringComparison.Ordinal)) { return []; }
    }

    public Task SetLifecycleAsync(string bucket, IReadOnlyList<LifecycleRule> rules)
    {
        if (rules.Count == 0) return Send(HttpMethod.Delete, BucketPath(bucket), "lifecycle");
        var elements = rules.Select(r =>
        {
            var e = El("Rule", El("ID", r.Id), El("Filter", El("Prefix", r.Prefix)), El("Status", r.Enabled ? "Enabled" : "Disabled"));
            if (r.ExpireDays is { } d) e.Add(El("Expiration", El("Days", d)));
            if (r.NoncurrentDays is { } n) e.Add(El("NoncurrentVersionExpiration", El("NoncurrentDays", n)));
            if (r.AbortUploadDays is { } a) e.Add(El("AbortIncompleteMultipartUpload", El("DaysAfterInitiation", a)));
            return (object)e;
        }).ToArray();
        return Send(HttpMethod.Put, BucketPath(bucket), "lifecycle", El("LifecycleConfiguration", elements));
    }

    public async Task<WebsiteConfig?> WebsiteAsync(string bucket)
    {
        try { var r = await Xml(HttpMethod.Get, BucketPath(bucket), "website"); return new WebsiteConfig(r.Element("IndexDocument")?.Element("Suffix")?.Value ?? "", r.Element("ErrorDocument")?.Element("Key")?.Value ?? ""); }
        catch (EngineException e) when (e.Code.StartsWith("NoSuchWebsiteConfiguration", StringComparison.Ordinal)) { return null; }
    }

    public Task SetWebsiteAsync(string bucket, WebsiteConfig? site)
    {
        if (site is null) return Send(HttpMethod.Delete, BucketPath(bucket), "website");
        var e = El("WebsiteConfiguration", El("IndexDocument", El("Suffix", site.Index)));
        if (site.Error.Length > 0) e.Add(El("ErrorDocument", El("Key", site.Error)));
        return Send(HttpMethod.Put, BucketPath(bucket), "website", e);
    }

    public async Task<List<NotificationRule>> NotificationsAsync(string bucket)
    {
        var r = await Xml(HttpMethod.Get, BucketPath(bucket), "notification");
        var list = new List<NotificationRule>();
        foreach (var (element, arnElement, kind) in new[] { ("QueueConfiguration", "Queue", "Queue"), ("TopicConfiguration", "Topic", "Topic"), ("CloudFunctionConfiguration", "CloudFunction", "Function"), ("LambdaFunctionConfiguration", "Function", "Function") })
            foreach (var x in r.Elements(element))
            {
                var rules = x.Descendants("FilterRule").ToDictionary(f => Text(f, "Name").ToLowerInvariant(), f => Text(f, "Value"));
                list.Add(new NotificationRule(Text(x, "Id"), kind, Text(x, arnElement), x.Elements("Event").Select(v => v.Value).ToList(), rules.GetValueOrDefault("prefix", ""), rules.GetValueOrDefault("suffix", "")));
            }
        return list;
    }

    public Task SetNotificationsAsync(string bucket, IReadOnlyList<NotificationRule> rules)
    {
        var elements = rules.Select(r =>
        {
            var (name, arn) = r.Kind switch { "Topic" => ("TopicConfiguration", "Topic"), "Function" => ("CloudFunctionConfiguration", "CloudFunction"), _ => ("QueueConfiguration", "Queue") };
            var e = El(name, El("Id", r.Id), El(arn, r.Arn));
            foreach (var ev in r.Events) e.Add(El("Event", ev));
            var filters = new List<object>();
            if (r.Prefix.Length > 0) filters.Add(El("FilterRule", El("Name", "prefix"), El("Value", r.Prefix)));
            if (r.Suffix.Length > 0) filters.Add(El("FilterRule", El("Name", "suffix"), El("Value", r.Suffix)));
            if (filters.Count > 0) e.Add(El("Filter", El("S3Key", filters.ToArray())));
            return (object)e;
        }).ToArray();
        return Send(HttpMethod.Put, BucketPath(bucket), "notification", El("NotificationConfiguration", elements));
    }

    // ---- helpers shared with the page -----------------------------------------------------------------------

    public static string ContentTypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".txt" or ".log" or ".md" => "text/plain", ".html" or ".htm" => "text/html", ".css" => "text/css", ".js" => "text/javascript", ".json" => "application/json", ".xml" => "application/xml", ".csv" => "text/csv",
        ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".bmp" => "image/bmp", ".svg" => "image/svg+xml", ".pdf" => "application/pdf", ".zip" => "application/zip", _ => "application/octet-stream",
    };

    public static bool IsText(string contentType, byte[] data) =>
        contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) || contentType.Contains("json", StringComparison.OrdinalIgnoreCase) || contentType.Contains("xml", StringComparison.OrdinalIgnoreCase) || contentType.Contains("javascript", StringComparison.OrdinalIgnoreCase)
        || (data.Length > 0 && data.Length < 65536 && !data.Take(2048).Any(b => b == 0) && IsUtf8(data));

    public static bool IsImage(string contentType) => contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && !contentType.Contains("svg", StringComparison.OrdinalIgnoreCase);

    private static bool IsUtf8(byte[] data)
    {
        try { _ = new UTF8Encoding(false, true).GetString(data); return true; } catch (DecoderFallbackException) { return false; }
    }

    public static string StaticSitePolicy(string bucket) => "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Sid\":\"PublicRead\",\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"s3:GetObject\",\"Resource\":\"arn:aws:s3:::" + bucket + "/*\"}]}";
    public static string ReadOnlyPolicy(string bucket, string account) => "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Sid\":\"AccountRead\",\"Effect\":\"Allow\",\"Principal\":{\"AWS\":\"arn:aws:iam::" + account + ":root\"},\"Action\":[\"s3:GetObject\",\"s3:ListBucket\"],\"Resource\":[\"arn:aws:s3:::" + bucket + "\",\"arn:aws:s3:::" + bucket + "/*\"]}]}";
}
