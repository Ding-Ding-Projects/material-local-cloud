using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    [GeneratedRegex(@"^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]$")]
    private static partial Regex BucketNamePattern();

    [GeneratedRegex(@"^\d{1,3}(\.\d{1,3}){3}$")]
    private static partial Regex IpShape();

    [GeneratedRegex(@"^[a-z]{2}(-[a-z]+)+-\d$")]
    private static partial Regex RegionPattern();

    private static void ValidateBucketName(string name)
    {
        var bad = !BucketNamePattern().IsMatch(name) || name.Contains("..", StringComparison.Ordinal) || name.Contains(".-", StringComparison.Ordinal) || name.Contains("-.", StringComparison.Ordinal)
            || IpShape().IsMatch(name) || name.StartsWith("xn--", StringComparison.Ordinal) || name.StartsWith("sthree-", StringComparison.Ordinal)
            || name.EndsWith("-s3alias", StringComparison.Ordinal) || name.EndsWith("--ol-s3", StringComparison.Ordinal) || name.EndsWith(".mrap", StringComparison.Ordinal) || name.EndsWith("--x-s3", StringComparison.Ordinal);
        if (bad) throw S3Errors.Make("InvalidBucketName", "The specified bucket is not valid.", 400, ("BucketName", name));
    }

    private Task ListBucketsAsync(AwsContext c, S3Request r)
    {
        c.Authorize("s3:ListAllMyBuckets", "*");
        var prefix = r.Param("prefix") ?? "";
        var region = r.Param("bucket-region");
        var max = int.TryParse(r.Param("max-buckets"), NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? Math.Clamp(m, 1, 10000) : 10000;
        var after = r.Param("continuation-token") ?? "";
        var rows = Db.Read(s => s.Query(
            "SELECT " + BucketColumns + " FROM buckets WHERE account=$a AND name>$after AND substr(name,1,length($p))=$p AND ($r IS NULL OR region=$r) ORDER BY name LIMIT $n",
            ReadBucket, ("$a", c.AccountId), ("$after", after), ("$p", prefix), ("$r", region), ("$n", max + 1)));
        var truncated = rows.Count > max;
        if (truncated) rows.RemoveAt(rows.Count - 1);
        var root = X("ListAllMyBucketsResult",
            X("Owner", X("ID", c.AccountId), X("DisplayName", c.AccountId)),
            X("Buckets", rows.Select(b => X("Bucket", X("Name", b.Name), X("CreationDate", IsoMs(DateTimeOffset.FromUnixTimeMilliseconds(b.Created))), X("BucketRegion", b.Region)))));
        if (truncated) root.Add(X("ContinuationToken", rows[^1].Name));
        if (prefix.Length > 0) root.Add(X("Prefix", prefix));
        return Xml(c, root);
    }

    private async Task CreateBucketAsync(AwsContext c, S3Request r)
    {
        var name = r.Bucket!;
        ValidateBucketName(name);
        if (c.Principal.IsAnonymous) throw S3Errors.Denied();
        c.Authorize("s3:CreateBucket", ObjectArn(name));
        var body = await ReadBodyAsync(c);
        string? constraint = null;
        if (body.Length > 0)
        {
            var root = ParseXml(body).Root!;
            if (root.Name.LocalName != "CreateBucketConfiguration") throw S3Errors.MalformedXml();
            constraint = Text(root, "LocationConstraint");
            if (Child(root, "Location") is not null || Child(root, "Bucket") is not null) throw AwsException.NotBuilt("s3", "directory buckets");
        }
        var region = c.Region;
        if (constraint is not null)
        {
            if (!RegionPattern().IsMatch(constraint)) throw S3Errors.Make("InvalidLocationConstraint", "The specified location-constraint is not valid", 400, ("LocationConstraint", constraint));
            if (constraint == "us-east-1") throw S3Errors.Make("InvalidLocationConstraint", "The specified location-constraint is not valid", 400, ("LocationConstraint", constraint));
            if (constraint != c.Region) throw S3Errors.Make("IllegalLocationConstraintException", $"The {constraint} location constraint is incompatible for the region specific endpoint this request was sent to.");
        }
        else if (c.Region != "us-east-1")
            throw S3Errors.Make("IllegalLocationConstraintException", "The unspecified location constraint is incompatible for the region specific endpoint this request was sent to.");

        var ownership = H(c, "x-amz-object-ownership") ?? "BucketOwnerEnforced";
        if (ownership is not ("BucketOwnerEnforced" or "BucketOwnerPreferred" or "ObjectWriter"))
            throw S3Errors.InvalidArgument("Invalid x-amz-object-ownership", "x-amz-object-ownership", ownership);
        var probe = new Bucket(name, c.AccountId, region, 0, "", ownership);
        var acl = await ReadAclAsync(c, probe, false, false);
        if (H(c, "x-amz-bucket-object-lock-enabled") is { } lockHeader && lockHeader.Equals("true", StringComparison.OrdinalIgnoreCase)) throw AwsException.NotBuilt("s3", "Object Lock");

        Db.Write(s =>
        {
            if (s.Query("SELECT account FROM buckets WHERE name=$n", rd => rd.GetString(0), ("$n", name)).FirstOrDefault() is { } owner)
                throw owner == c.AccountId
                    ? S3Errors.Make("BucketAlreadyOwnedByYou", "Your previous request to create the named bucket succeeded and you already own it.", 409, ("BucketName", name))
                    : S3Errors.Make("BucketAlreadyExists", "The requested bucket name is not available. The bucket namespace is shared by all users of the system. Please select a different name and try again.", 409, ("BucketName", name));
            s.Run("INSERT INTO buckets(name,account,region,created,versioning,ownership) VALUES($n,$a,$r,$c,'',$o)", ("$n", name), ("$a", c.AccountId), ("$r", region), ("$c", c.Now.ToUnixTimeMilliseconds()), ("$o", ownership));
            s.Run("INSERT INTO bucket_config VALUES($b,'pab',$x)", ("$b", name), ("$x", X("PublicAccessBlockConfiguration", X("BlockPublicAcls", "true"), X("IgnorePublicAcls", "true"), X("BlockPublicPolicy", "true"), X("RestrictPublicBuckets", "true")).ToString(SaveOptions.DisableFormatting)));
            if (acl is { Count: > 0 }) s.Run("INSERT INTO bucket_config VALUES($b,'acl',$x)", ("$b", name), ("$x", System.Text.Json.JsonSerializer.Serialize(acl)));
        });
        c.Http.Response.Headers.Location = "/" + name;
    }

    private Task HeadBucketAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:ListBucket", ObjectArn(bucket.Name));
        c.Http.Response.Headers["x-amz-bucket-region"] = bucket.Region;
        c.Http.Response.Headers["x-amz-access-point-alias"] = "false";
        return Task.CompletedTask;
    }

    private Task DeleteBucketAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:DeleteBucket", ObjectArn(bucket.Name));
        Db.Write(s =>
        {
            if (s.Scalar<long>("SELECT count(*) FROM (SELECT 1 FROM objects WHERE bucket=$b LIMIT 1)", ("$b", bucket.Name)) > 0)
                throw S3Errors.Make("BucketNotEmpty", "The bucket you tried to delete is not empty", 409, ("BucketName", bucket.Name));
            s.Run("DELETE FROM parts WHERE upload IN (SELECT id FROM uploads WHERE bucket=$b)", ("$b", bucket.Name));
            s.Run("DELETE FROM uploads WHERE bucket=$b", ("$b", bucket.Name));
            s.Run("DELETE FROM bucket_config WHERE bucket=$b", ("$b", bucket.Name));
            s.Run("DELETE FROM buckets WHERE name=$b", ("$b", bucket.Name));
        });
        c.Http.Response.StatusCode = 204;
        return Task.CompletedTask;
    }

    private Task GetLocationAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketLocation", ObjectArn(bucket.Name));
        return Xml(c, X("LocationConstraint", bucket.Region == "us-east-1" ? "" : bucket.Region));
    }

    // ---------- versioning ----------

    private async Task PutVersioningAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:PutBucketVersioning", ObjectArn(bucket.Name));
        var root = (await ReadXmlAsync(c)).Root!;
        var status = Text(root, "Status");
        if (status is not ("Enabled" or "Suspended")) throw S3Errors.MalformedXml();
        if (string.Equals(Text(root, "MfaDelete") ?? Text(root, "MFADelete"), "Enabled", StringComparison.OrdinalIgnoreCase)) throw AwsException.NotBuilt("s3", "MFA delete");
        Db.Write(s => s.Run("UPDATE buckets SET versioning=$v WHERE name=$n", ("$v", status), ("$n", bucket.Name)));
    }

    private Task GetVersioningAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketVersioning", ObjectArn(bucket.Name));
        return Xml(c, X("VersioningConfiguration", bucket.Versioning.Length > 0 ? X("Status", bucket.Versioning) : null));
    }

    // ---------- simple stored documents ----------

    private async Task<string> ReadConfigDocumentAsync(AwsContext c, Bucket bucket, string action, Action<XElement>? validate = null)
    {
        Gate(c, bucket, action, ObjectArn(bucket.Name));
        var document = await ReadXmlAsync(c);
        validate?.Invoke(document.Root!);
        return document.Root!.ToString(SaveOptions.DisableFormatting);
    }

    private async Task PutCorsAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var xml = await ReadConfigDocumentAsync(c, bucket, "s3:PutBucketCORS", root =>
        {
            var rules = Children(root, "CORSRule").ToList();
            if (root.Name.LocalName != "CORSConfiguration" || rules.Count is 0 or > 100) throw S3Errors.MalformedXml();
            foreach (var rule in rules)
            {
                if (!Children(rule, "AllowedOrigin").Any()) throw S3Errors.MalformedXml();
                var methods = Children(rule, "AllowedMethod").Select(m => m.Value).ToList();
                if (methods.Count == 0 || methods.Any(m => m is not ("GET" or "PUT" or "POST" or "DELETE" or "HEAD")))
                    throw S3Errors.Make("InvalidRequest", "Found unsupported HTTP method in CORS config. Unsupported method is " + methods.FirstOrDefault(m => m is not ("GET" or "PUT" or "POST" or "DELETE" or "HEAD")));
            }
        });
        SetConfig(bucket.Name, "cors", xml);
    }

    private Task GetCorsAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketCORS", ObjectArn(bucket.Name));
        var xml = Config(bucket.Name, "cors") ?? throw S3Errors.Make("NoSuchCORSConfiguration", "The CORS configuration does not exist", 404, ("BucketName", bucket.Name));
        return Xml(c, Stored(xml));
    }

    private async Task PutBucketTaggingAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:PutBucketTagging", ObjectArn(bucket.Name));
        var tags = ValidateTags(ParseTagSet(await ReadXmlAsync(c)), 50);
        SetConfig(bucket.Name, "tagging", System.Text.Json.JsonSerializer.Serialize(tags));
    }

    private Task GetBucketTaggingAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketTagging", ObjectArn(bucket.Name));
        var json = Config(bucket.Name, "tagging") ?? throw S3Errors.Make("NoSuchTagSet", "The TagSet does not exist", 404, ("BucketName", bucket.Name));
        return Xml(c, X("Tagging", TagSetXml(System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json)!)));
    }

    private async Task PutEncryptionAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var xml = await ReadConfigDocumentAsync(c, bucket, "s3:PutEncryptionConfiguration", root =>
        {
            var rules = Children(root, "Rule").ToList();
            if (rules.Count != 1) throw S3Errors.MalformedXml();
            var algorithm = Text(Child(rules[0], "ApplyServerSideEncryptionByDefault"), "SSEAlgorithm");
            if (algorithm is not ("AES256" or "aws:kms" or "aws:kms:dsse")) throw S3Errors.MalformedXml();
            if (algorithm == "aws:kms:dsse") throw AwsException.NotBuilt("s3", "aws:kms:dsse");
            if (algorithm == "aws:kms" && _engine.KeyService is null)
                throw S3Errors.Make("NotImplemented", "Server-side encryption with aws:kms needs the key management service, which is not available in this engine.", 501);
        });
        SetConfig(bucket.Name, "encryption", xml);
    }

    private Task GetEncryptionAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetEncryptionConfiguration", ObjectArn(bucket.Name));
        if (Config(bucket.Name, "encryption") is { } xml) return Xml(c, Stored(xml));
        return Xml(c, X("ServerSideEncryptionConfiguration", X("Rule", X("ApplyServerSideEncryptionByDefault", X("SSEAlgorithm", "AES256")), X("BucketKeyEnabled", "true"))));
    }

    private async Task PutNotificationAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var xml = await ReadConfigDocumentAsync(c, bucket, "s3:PutBucketNotification", root =>
        {
            if (root.Name.LocalName != "NotificationConfiguration") throw S3Errors.MalformedXml();
            foreach (var target in NotificationTargets(root))
            {
                var parts = target.Arn.Split(':', 6);
                if (parts.Length < 6 || parts[0] != "arn" || parts[2] != target.Service)
                    throw S3Errors.InvalidArgument("The ARN is not well formed", "Arn", target.Arn);
                if (target.Events.Count == 0) throw S3Errors.MalformedXml();
                foreach (var e in target.Events)
                    if (!KnownEvent(e)) throw S3Errors.InvalidArgument("The event is not supported for notifications", "Event", e);
                foreach (var rule in target.Rules)
                    if (rule.Name.ToLowerInvariant() is not ("prefix" or "suffix")) throw S3Errors.InvalidArgument("filter rule name must be either prefix or suffix", "FilterRule.Name", rule.Name);
            }
        });
        SetConfig(bucket.Name, "notification", xml);
    }

    private Task GetNotificationAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketNotification", ObjectArn(bucket.Name));
        return Xml(c, Config(bucket.Name, "notification") is { } xml ? Stored(xml) : X("NotificationConfiguration"));
    }

    private static XElement Stored(string xml) => AwsContext.Namespaced(XElement.Parse(xml), Ns);
}
