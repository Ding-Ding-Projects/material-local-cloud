using System.Text.Json;
using LocalCloud.Core;
using Microsoft.Data.Sqlite;

namespace LocalCloud.Services.S3;

internal sealed record Bucket(string Name, string Account, string Region, long Created, string Versioning, string Ownership);

internal sealed record Segment(string Id, long Size, string? Dek = null);

internal sealed record PartInfo(int N, long Size, Dictionary<string, string> Checksums);

internal sealed record Grant(string Grantee, string Permission);

/// <summary>One stored object version or delete marker.</summary>
internal sealed class ObjectRow
{
    public string Bucket { get; set; } = "";
    public string Key { get; set; } = "";
    public string Version { get; set; } = "null";
    public long Seq { get; set; }
    public bool Latest { get; set; }
    public bool Marker { get; set; }
    public long Size { get; set; }
    public string Etag { get; set; } = "";
    public long Modified { get; set; }
    public string StorageClass { get; set; } = "STANDARD";
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Tags { get; set; } = new();
    public Dictionary<string, string> Checksums { get; set; } = new();
    public List<Grant>? Acl { get; set; }
    public List<Segment> Segments { get; set; } = [];
    public List<PartInfo>? Parts { get; set; }
    public string? Encryption { get; set; }
    public string? Kms { get; set; }
    public string Owner { get; set; } = "";

    public const string Columns = "bucket,key,version,seq,latest,marker,size,etag,modified,storage_class,headers,tags,checksums,acl,segments,parts,encryption,kms,owner";

    public DateTimeOffset ModifiedTime => DateTimeOffset.FromUnixTimeMilliseconds(Modified);

    public static ObjectRow Read(SqliteDataReader r) => new()
    {
        Bucket = r.GetString(0), Key = r.GetString(1), Version = r.GetString(2), Seq = r.GetInt64(3), Latest = r.GetInt64(4) != 0, Marker = r.GetInt64(5) != 0,
        Size = r.GetInt64(6), Etag = r.GetString(7), Modified = r.GetInt64(8), StorageClass = r.GetString(9),
        Headers = new Dictionary<string, string>(JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(10))!, StringComparer.OrdinalIgnoreCase),
        Tags = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(11))!,
        Checksums = JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(12))!,
        Acl = r.IsDBNull(13) ? null : JsonSerializer.Deserialize<List<Grant>>(r.GetString(13)),
        Segments = JsonSerializer.Deserialize<List<Segment>>(r.GetString(14))!,
        Parts = r.IsDBNull(15) ? null : JsonSerializer.Deserialize<List<PartInfo>>(r.GetString(15)),
        Encryption = r.IsDBNull(16) ? null : r.GetString(16), Kms = r.IsDBNull(17) ? null : r.GetString(17), Owner = r.GetString(18),
    };

    public void Insert(ServiceStore.Session db) => db.Run(
        "INSERT INTO objects(" + Columns + ") VALUES($bucket,$key,$version,$seq,$latest,$marker,$size,$etag,$modified,$sc,$headers,$tags,$checksums,$acl,$segments,$parts,$enc,$kms,$owner)",
        ("$bucket", Bucket), ("$key", Key), ("$version", Version), ("$seq", Seq), ("$latest", Latest ? 1 : 0), ("$marker", Marker ? 1 : 0), ("$size", Size), ("$etag", Etag),
        ("$modified", Modified), ("$sc", StorageClass), ("$headers", JsonSerializer.Serialize(Headers)), ("$tags", JsonSerializer.Serialize(Tags)),
        ("$checksums", JsonSerializer.Serialize(Checksums)), ("$acl", Acl is null ? null : JsonSerializer.Serialize(Acl)), ("$segments", JsonSerializer.Serialize(Segments)),
        ("$parts", Parts is null ? null : JsonSerializer.Serialize(Parts)), ("$enc", Encryption), ("$kms", Kms), ("$owner", Owner));

    public ObjectRow Clone()
    {
        var copy = (ObjectRow)MemberwiseClone();
        copy.Headers = new Dictionary<string, string>(Headers, StringComparer.OrdinalIgnoreCase);
        copy.Tags = new Dictionary<string, string>(Tags);
        copy.Checksums = new Dictionary<string, string>(Checksums);
        copy.Segments = [.. Segments];
        return copy;
    }
}

internal sealed record UploadRow(string Id, string Bucket, string Key, long Initiated, Dictionary<string, string> Headers, Dictionary<string, string> Tags,
    string StorageClass, string? Algorithm, string? ChecksumType, string? Encryption, string? Kms, List<Grant>? Acl, string Owner)
{
    public const string Columns = "id,bucket,key,initiated,headers,tags,storage_class,algorithm,ctype,encryption,kms,acl,owner";

    public static UploadRow Read(SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3),
        JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(4))!, JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(5))!,
        r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetString(9),
        r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : JsonSerializer.Deserialize<List<Grant>>(r.GetString(11)), r.GetString(12));
}

internal sealed record PartRow(string Upload, int Part, string Blob, long Size, string Etag, Dictionary<string, string> Checksums, long Modified, string? Dek)
{
    public const string Columns = "upload,part,blob,size,etag,checksums,modified,dek";

    public static PartRow Read(SqliteDataReader r) => new(r.GetString(0), r.GetInt32(1), r.GetString(2), r.GetInt64(3), r.GetString(4),
        JsonSerializer.Deserialize<Dictionary<string, string>>(r.GetString(5))!, r.GetInt64(6), r.IsDBNull(7) ? null : r.GetString(7));
}

internal static class S3Schema
{
    public const string Sql = """
        CREATE TABLE IF NOT EXISTS buckets(name TEXT PRIMARY KEY, account TEXT NOT NULL, region TEXT NOT NULL, created INTEGER NOT NULL, versioning TEXT NOT NULL DEFAULT '', ownership TEXT NOT NULL DEFAULT 'BucketOwnerEnforced');
        CREATE TABLE IF NOT EXISTS bucket_config(bucket TEXT NOT NULL, kind TEXT NOT NULL, body TEXT NOT NULL, PRIMARY KEY(bucket,kind)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS objects(bucket TEXT NOT NULL, key TEXT NOT NULL, version TEXT NOT NULL, seq INTEGER NOT NULL, latest INTEGER NOT NULL, marker INTEGER NOT NULL,
            size INTEGER NOT NULL, etag TEXT NOT NULL, modified INTEGER NOT NULL, storage_class TEXT NOT NULL, headers TEXT NOT NULL, tags TEXT NOT NULL, checksums TEXT NOT NULL,
            acl TEXT, segments TEXT NOT NULL, parts TEXT, encryption TEXT, kms TEXT, owner TEXT NOT NULL, PRIMARY KEY(bucket,key,version)) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS objects_latest ON objects(bucket,key) WHERE latest=1;
        CREATE INDEX IF NOT EXISTS objects_seq ON objects(bucket,key,seq DESC);
        CREATE TABLE IF NOT EXISTS uploads(id TEXT PRIMARY KEY, bucket TEXT NOT NULL, key TEXT NOT NULL, initiated INTEGER NOT NULL, headers TEXT NOT NULL, tags TEXT NOT NULL,
            storage_class TEXT NOT NULL, algorithm TEXT, ctype TEXT, encryption TEXT, kms TEXT, acl TEXT, owner TEXT NOT NULL);
        CREATE INDEX IF NOT EXISTS uploads_key ON uploads(bucket,key,initiated,id);
        CREATE TABLE IF NOT EXISTS parts(upload TEXT NOT NULL, part INTEGER NOT NULL, blob TEXT NOT NULL, size INTEGER NOT NULL, etag TEXT NOT NULL, checksums TEXT NOT NULL,
            modified INTEGER NOT NULL, dek TEXT, PRIMARY KEY(upload,part)) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS counters(name TEXT PRIMARY KEY, v INTEGER NOT NULL) WITHOUT ROWID;
        INSERT OR IGNORE INTO counters VALUES('seq',0);
        """;
}

internal static class S3Errors
{
    public static AwsException Make(string code, string message, int status = 400, params (string Name, string Value)[] details)
    {
        var e = new AwsException(code, message, status);
        foreach (var (n, v) in details) e.Details[n] = v;
        return e;
    }

    public static AwsException NoSuchBucket(string bucket) => Make("NoSuchBucket", "The specified bucket does not exist", 404, ("BucketName", bucket));
    public static AwsException NoSuchKey(string key) => Make("NoSuchKey", "The specified key does not exist.", 404, ("Key", key));
    public static AwsException NoSuchVersion(string key, string version) => Make("NoSuchVersion", "The specified version does not exist.", 404, ("Key", key), ("VersionId", version));
    public static AwsException NoSuchUpload(string id) => Make("NoSuchUpload", "The specified upload does not exist. The upload ID may be invalid, or the upload may have been aborted or completed.", 404, ("UploadId", id));
    public static AwsException Invalid(string message) => Make("InvalidRequest", message);
    public static AwsException InvalidArgument(string message, string? name = null, string? value = null) =>
        name is null ? Make("InvalidArgument", message) : Make("InvalidArgument", message, 400, ("ArgumentName", name), ("ArgumentValue", value ?? ""));
    public static AwsException MalformedXml() => Make("MalformedXML", "The XML you provided was not well-formed or did not validate against our published schema.");
    public static AwsException Denied(string message = "Access Denied") => Make("AccessDenied", message, 403);
}
