using LocalCloud.Core;

namespace LocalCloud.Services.S3;

/// <summary>
/// The object store. Requests are routed by bucket, key and sub-resource; state lives in one SQLite store and
/// object bodies in a private content-addressed blob folder, so a key is never a file path.
/// </summary>
public sealed partial class S3Service : IAwsService, IBackgroundWork, IS3Objects, IDisposable
{
    private const string XmlNs = "http://s3.amazonaws.com/doc/2006-03-01/";
    private readonly EngineServices _engine;
    private readonly BlobStore _blobs;
    private readonly CancellationTokenSource _disposed = new();

    public S3Service(EngineServices engine)
    {
        _engine = engine;
        _blobs = new BlobStore(Path.Combine(engine.Options.DataFolder, "s3"));
        engine.Share<IS3Objects>(this);
        engine.Clock.Moved += OnClockMoved;
    }

    public string Name => "s3";
    public IReadOnlyList<WireProtocol> Protocols { get; } = [WireProtocol.RestXml];
    public IReadOnlyList<string> Targets { get; } = [];
    public string XmlNamespace => XmlNs;

    /// <summary>Only operations covered by a passing test are listed.</summary>
    public IReadOnlyCollection<string> Operations { get; } =
    [
        "ListBuckets", "CreateBucket", "HeadBucket", "DeleteBucket", "GetBucketLocation",
        "PutObject", "GetObject", "HeadObject", "DeleteObject", "DeleteObjects", "CopyObject", "ListObjects", "ListObjectsV2", "GetObjectAttributes",
        "PutBucketVersioning", "GetBucketVersioning", "ListObjectVersions",
        "CreateMultipartUpload", "UploadPart", "UploadPartCopy", "ListParts", "ListMultipartUploads", "AbortMultipartUpload", "CompleteMultipartUpload",
        "PutBucketPolicy", "GetBucketPolicy", "DeleteBucketPolicy", "GetBucketPolicyStatus",
        "PutBucketAcl", "GetBucketAcl", "PutObjectAcl", "GetObjectAcl",
        "PutBucketOwnershipControls", "GetBucketOwnershipControls", "DeleteBucketOwnershipControls",
        "PutPublicAccessBlock", "GetPublicAccessBlock", "DeletePublicAccessBlock",
        "PutBucketCors", "GetBucketCors", "DeleteBucketCors", "OptionsObject",
        "PutBucketTagging", "GetBucketTagging", "DeleteBucketTagging", "PutObjectTagging", "GetObjectTagging", "DeleteObjectTagging",
        "PutBucketLifecycleConfiguration", "GetBucketLifecycleConfiguration", "DeleteBucketLifecycle",
        "PutBucketEncryption", "GetBucketEncryption", "DeleteBucketEncryption",
        "PutBucketWebsite", "GetBucketWebsite", "DeleteBucketWebsite", "WebsiteGet",
        "PutBucketNotificationConfiguration", "GetBucketNotificationConfiguration", "PostObject",
    ];

    private static readonly string[] BucketSubs =
        ["versioning", "policy", "policyStatus", "acl", "publicAccessBlock", "cors", "tagging", "lifecycle", "encryption", "website", "notification", "ownershipControls", "location", "versions", "uploads", "delete"];

    private static readonly string[] Unbuilt =
        ["object-lock", "retention", "legal-hold", "replication", "logging", "accelerate", "requestPayment", "analytics", "inventory", "metrics", "intelligent-tiering", "restore", "select", "torrent"];

    public async Task HandleAsync(AwsContext c)
    {
        var r = S3Request.Parse(c.Http.Request);
        if (r.Website) { c.Operation = "WebsiteGet"; await WebsiteAsync(c, r); return; }
        if (r.Method == "OPTIONS") { c.Operation = "OptionsObject"; await PreflightAsync(c, r); return; }
        foreach (var name in Unbuilt) if (r.Has(name)) throw AwsException.NotBuilt("s3", name);
        var (operation, run) = Route(c, r);
        c.Operation = operation;
        ApplyCors(c, r);
        try { await run(); }
        catch (AwsException e)
        {
            foreach (var name in new[] { "Access-Control-Allow-Origin", "Access-Control-Expose-Headers", "Vary" })
                if (c.Http.Response.Headers.TryGetValue(name, out var value)) e.Headers.TryAdd(name, value.ToString());
            throw;
        }
    }

    private (string Name, Func<Task> Run) Route(AwsContext c, S3Request r)
    {
        (string, Func<Task>) R(string name, Func<Task> run) => (name, run);
        var method = r.Method;
        if (r.Bucket is null)
        {
            if (method == "GET") return R("ListBuckets", () => ListBucketsAsync(c, r));
            throw S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405);
        }
        if (r.Key is null)
        {
            var sub = BucketSubs.FirstOrDefault(r.Has);
            switch (method, sub)
            {
                case ("PUT", null): return R("CreateBucket", () => CreateBucketAsync(c, r));
                case ("HEAD", null): return R("HeadBucket", () => HeadBucketAsync(c, r));
                case ("DELETE", null): return R("DeleteBucket", () => DeleteBucketAsync(c, r));
                case ("GET", null): return r.Param("list-type") == "2" ? R("ListObjectsV2", () => ListObjectsAsync(c, r, true)) : R("ListObjects", () => ListObjectsAsync(c, r, false));
                case ("GET", "location"): return R("GetBucketLocation", () => GetLocationAsync(c, r));
                case ("GET", "versions"): return R("ListObjectVersions", () => ListVersionsAsync(c, r));
                case ("GET", "uploads"): return R("ListMultipartUploads", () => ListUploadsAsync(c, r));
                case ("POST", "delete"): return R("DeleteObjects", () => DeleteObjectsAsync(c, r));
                case ("POST", null): return R("PostObject", () => PostObjectAsync(c, r));
                case ("PUT", "versioning"): return R("PutBucketVersioning", () => PutVersioningAsync(c, r));
                case ("GET", "versioning"): return R("GetBucketVersioning", () => GetVersioningAsync(c, r));
                case ("PUT", "policy"): return R("PutBucketPolicy", () => PutPolicyAsync(c, r));
                case ("GET", "policy"): return R("GetBucketPolicy", () => GetPolicyAsync(c, r));
                case ("DELETE", "policy"): return R("DeleteBucketPolicy", () => DeleteConfigAsync(c, r, "policy", "s3:DeleteBucketPolicy"));
                case ("GET", "policyStatus"): return R("GetBucketPolicyStatus", () => GetPolicyStatusAsync(c, r));
                case ("PUT", "acl"): return R("PutBucketAcl", () => PutAclAsync(c, r, null));
                case ("GET", "acl"): return R("GetBucketAcl", () => GetAclAsync(c, r, null));
                case ("PUT", "ownershipControls"): return R("PutBucketOwnershipControls", () => PutOwnershipAsync(c, r));
                case ("GET", "ownershipControls"): return R("GetBucketOwnershipControls", () => GetOwnershipAsync(c, r));
                case ("DELETE", "ownershipControls"): return R("DeleteBucketOwnershipControls", () => DeleteOwnershipAsync(c, r));
                case ("PUT", "publicAccessBlock"): return R("PutPublicAccessBlock", () => PutPublicAccessBlockAsync(c, r));
                case ("GET", "publicAccessBlock"): return R("GetPublicAccessBlock", () => GetPublicAccessBlockAsync(c, r));
                case ("DELETE", "publicAccessBlock"): return R("DeletePublicAccessBlock", () => DeleteConfigAsync(c, r, "pab", "s3:PutBucketPublicAccessBlock"));
                case ("PUT", "cors"): return R("PutBucketCors", () => PutCorsAsync(c, r));
                case ("GET", "cors"): return R("GetBucketCors", () => GetCorsAsync(c, r));
                case ("DELETE", "cors"): return R("DeleteBucketCors", () => DeleteConfigAsync(c, r, "cors", "s3:PutBucketCORS"));
                case ("PUT", "tagging"): return R("PutBucketTagging", () => PutBucketTaggingAsync(c, r));
                case ("GET", "tagging"): return R("GetBucketTagging", () => GetBucketTaggingAsync(c, r));
                case ("DELETE", "tagging"): return R("DeleteBucketTagging", () => DeleteConfigAsync(c, r, "tagging", "s3:PutBucketTagging"));
                case ("PUT", "lifecycle"): return R("PutBucketLifecycleConfiguration", () => PutLifecycleAsync(c, r));
                case ("GET", "lifecycle"): return R("GetBucketLifecycleConfiguration", () => GetLifecycleAsync(c, r));
                case ("DELETE", "lifecycle"): return R("DeleteBucketLifecycle", () => DeleteConfigAsync(c, r, "lifecycle", "s3:PutLifecycleConfiguration"));
                case ("PUT", "encryption"): return R("PutBucketEncryption", () => PutEncryptionAsync(c, r));
                case ("GET", "encryption"): return R("GetBucketEncryption", () => GetEncryptionAsync(c, r));
                case ("DELETE", "encryption"): return R("DeleteBucketEncryption", () => DeleteConfigAsync(c, r, "encryption", "s3:PutEncryptionConfiguration"));
                case ("PUT", "website"): return R("PutBucketWebsite", () => PutWebsiteConfigAsync(c, r));
                case ("GET", "website"): return R("GetBucketWebsite", () => GetWebsiteConfigAsync(c, r));
                case ("DELETE", "website"): return R("DeleteBucketWebsite", () => DeleteConfigAsync(c, r, "website", "s3:DeleteBucketWebsite"));
                case ("PUT", "notification"): return R("PutBucketNotificationConfiguration", () => PutNotificationAsync(c, r));
                case ("GET", "notification"): return R("GetBucketNotificationConfiguration", () => GetNotificationAsync(c, r));
                default: throw S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405);
            }
        }
        var tagging = r.Has("tagging");
        var upload = r.Param("uploadId");
        switch (method)
        {
            case "PUT" when tagging: return R("PutObjectTagging", () => PutObjectTaggingAsync(c, r));
            case "PUT" when r.Has("acl"): return R("PutObjectAcl", () => PutAclAsync(c, r, r.Key));
            case "PUT" when upload is not null && r.Has("partNumber"):
                return c.Http.Request.Headers.ContainsKey("x-amz-copy-source") ? R("UploadPartCopy", () => UploadPartCopyAsync(c, r)) : R("UploadPart", () => UploadPartAsync(c, r));
            case "PUT": return c.Http.Request.Headers.ContainsKey("x-amz-copy-source") ? R("CopyObject", () => CopyObjectAsync(c, r)) : R("PutObject", () => PutObjectAsync(c, r));
            case "GET" when tagging: return R("GetObjectTagging", () => GetObjectTaggingAsync(c, r));
            case "GET" when r.Has("acl"): return R("GetObjectAcl", () => GetAclAsync(c, r, r.Key));
            case "GET" when r.Has("attributes"): return R("GetObjectAttributes", () => GetObjectAttributesAsync(c, r));
            case "GET" when upload is not null: return R("ListParts", () => ListPartsAsync(c, r));
            case "GET": return R("GetObject", () => GetObjectAsync(c, r, false));
            case "HEAD": return R("HeadObject", () => GetObjectAsync(c, r, true));
            case "DELETE" when tagging: return R("DeleteObjectTagging", () => DeleteObjectTaggingAsync(c, r));
            case "DELETE" when upload is not null: return R("AbortMultipartUpload", () => AbortUploadAsync(c, r));
            case "DELETE": return R("DeleteObject", () => DeleteObjectAsync(c, r));
            case "POST" when r.Has("uploads"): return R("CreateMultipartUpload", () => CreateUploadAsync(c, r));
            case "POST" when upload is not null: return R("CompleteMultipartUpload", () => CompleteUploadAsync(c, r));
            default: throw S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405);
        }
    }

    public void Dispose()
    {
        _engine.Clock.Moved -= OnClockMoved;
        _disposed.Cancel();
        _disposed.Dispose();
    }
}
