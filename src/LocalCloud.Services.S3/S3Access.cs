using System.Text;
using System.Xml.Linq;
using LocalCloud.Core;
using Microsoft.AspNetCore.Http;

namespace LocalCloud.Services.S3;

internal sealed record PublicAccess(bool BlockPublicAcls, bool IgnorePublicAcls, bool BlockPublicPolicy, bool RestrictPublicBuckets)
{
    public static readonly PublicAccess AllOn = new(true, true, true, true);
    public static readonly PublicAccess AllOff = new(false, false, false, false);
}

public sealed partial class S3Service
{
    private const string AllUsers = "AllUsers";
    private const string AuthenticatedUsers = "AuthenticatedUsers";

    private PublicAccess LoadPublicAccess(Bucket bucket)
    {
        if (Config(bucket.Name, "pab") is not { } xml) return PublicAccess.AllOff;
        var root = ParseXml(Encoding.UTF8.GetBytes(xml)).Root;
        bool Flag(string name) => string.Equals(Text(root, name), "true", StringComparison.OrdinalIgnoreCase);
        return new PublicAccess(Flag("BlockPublicAcls"), Flag("IgnorePublicAcls"), Flag("BlockPublicPolicy"), Flag("RestrictPublicBuckets"));
    }

    /// <summary>A policy is public when an allow statement names every principal and has no condition to narrow it.</summary>
    private static bool IsPublicPolicy(Policy policy) => policy.Statements.Any(s =>
        s.Allow && !s.NotPrincipal && s.Principals is not null && s.Conditions.Count == 0 &&
        s.Principals.Any(p => p.Key is "*" or "AWS" && p.Value.Contains("*")));

    private List<Grant> BucketAcl(Bucket bucket) =>
        Config(bucket.Name, "acl") is { } json ? System.Text.Json.JsonSerializer.Deserialize<List<Grant>>(json)! : [];

    /// <summary>
    /// Checks one permission against the identity policies, the bucket policy and, when ACLs are enabled, the ACL grants.
    /// Public Access Block settings are applied to anonymous and cross-account callers.
    /// </summary>
    private void Gate(AwsContext c, Bucket bucket, string action, string resource, IEnumerable<(string, string)>? conditions = null, List<Grant>? objectAcl = null)
    {
        Policy? policy = Config(bucket.Name, "policy") is { } json ? Policy.Parse("bucket policy", json) : null;
        var access = LoadPublicAccess(bucket);
        var outside = c.Principal.IsAnonymous || c.Principal.AccountId != bucket.Account;
        if (policy is not null && outside && access.RestrictPublicBuckets && IsPublicPolicy(policy)) policy = null;
        var list = conditions?.ToList();
        try { c.Authorize(action, resource, policy, bucket.Account, list); }
        catch (AwsException e) when (e.Code == "AccessDenied" && outside && AclAllows(c, bucket, access, action, objectAcl)) { }
    }

    private static string? AclPermission(string action) => action switch
    {
        "s3:GetObject" or "s3:GetObjectVersion" or "s3:GetObjectAttributes" or "s3:ListBucket" or "s3:ListBucketVersions" or "s3:ListBucketMultipartUploads" => "READ",
        "s3:PutObject" or "s3:DeleteObject" or "s3:DeleteObjectVersion" => "WRITE",
        "s3:GetObjectAcl" or "s3:GetBucketAcl" => "READ_ACP",
        "s3:PutObjectAcl" or "s3:PutBucketAcl" => "WRITE_ACP",
        _ => null,
    };

    private bool AclAllows(AwsContext c, Bucket bucket, PublicAccess access, string action, List<Grant>? objectAcl)
    {
        if (bucket.Ownership == "BucketOwnerEnforced" || AclPermission(action) is not { } needed) return false;
        var objectScope = action is "s3:GetObject" or "s3:GetObjectVersion" or "s3:GetObjectAttributes" or "s3:GetObjectAcl" or "s3:PutObjectAcl";
        var grants = objectScope ? objectAcl ?? [] : BucketAcl(bucket);
        foreach (var g in grants)
        {
            if (g.Permission != needed && g.Permission != "FULL_CONTROL") continue;
            if (g.Grantee == AllUsers && !access.IgnorePublicAcls) return true;
            if (g.Grantee == AuthenticatedUsers && !c.Principal.IsAnonymous && !access.IgnorePublicAcls) return true;
            if (g.Grantee == c.Principal.AccountId && !c.Principal.IsAnonymous) return true;
        }
        return false;
    }

    // ---------- ACL ----------

    private static List<Grant> Canned(string name) => name switch
    {
        "private" or "bucket-owner-read" or "bucket-owner-full-control" or "aws-exec-read" or "log-delivery-write" => [],
        "public-read" => [new Grant(AllUsers, "READ")],
        "public-read-write" => [new Grant(AllUsers, "READ"), new Grant(AllUsers, "WRITE")],
        "authenticated-read" => [new Grant(AuthenticatedUsers, "READ")],
        _ => throw S3Errors.InvalidArgument("Unsupported canned ACL", "x-amz-acl", name),
    };

    private static string GranteeOf(XElement grantee)
    {
        var uri = Text(grantee, "URI");
        if (uri is not null)
            return uri.EndsWith("/global/AllUsers", StringComparison.Ordinal) ? AllUsers : uri.EndsWith("/global/AuthenticatedUsers", StringComparison.Ordinal) ? AuthenticatedUsers
                : throw S3Errors.InvalidArgument("Unsupported group grantee", "uri", uri);
        return Text(grantee, "ID") ?? throw S3Errors.MalformedXml();
    }

    /// <summary>
    /// Reads the ACL a request asks for, from a canned header, grant headers or a document. Returns null when the request
    /// names none. Enforces ownership controls and the Public Access Block.
    /// </summary>
    private async Task<List<Grant>?> ReadAclAsync(AwsContext c, Bucket bucket, bool allowBody, bool objectWrite)
    {
        var canned = H(c, "x-amz-acl");
        var grantHeaders = new[] { "read", "write", "read-acp", "write-acp", "full-control" }.Where(g => H(c, "x-amz-grant-" + g) is not null).ToList();
        XDocument? body = null;
        if (allowBody)
        {
            var bytes = await ReadBodyAsync(c);
            if (bytes.Length > 0) body = ParseXml(bytes);
        }
        if (canned is null && grantHeaders.Count == 0 && body is null) return null;
        if (bucket.Ownership == "BucketOwnerEnforced")
        {
            if (objectWrite && canned == "bucket-owner-full-control" && grantHeaders.Count == 0) return null;
            throw S3Errors.Make("AccessControlListNotSupported", "The bucket does not allow ACLs");
        }
        var grants = new List<Grant>();
        if (canned is not null) grants.AddRange(Canned(canned));
        foreach (var g in grantHeaders)
        {
            var permission = g.ToUpperInvariant().Replace('-', '_');
            foreach (var item in H(c, "x-amz-grant-" + g)!.Split(',', StringSplitOptions.TrimEntries))
            {
                var parts = item.Split('=', 2);
                var value = parts.Length == 2 ? parts[1].Trim('"') : throw S3Errors.InvalidArgument("Invalid grant header", "x-amz-grant-" + g, item);
                var grantee = parts[0].Trim() switch
                {
                    "uri" => value.EndsWith("/global/AllUsers", StringComparison.Ordinal) ? AllUsers : value.EndsWith("/global/AuthenticatedUsers", StringComparison.Ordinal) ? AuthenticatedUsers : throw S3Errors.InvalidArgument("Unsupported group grantee", "uri", value),
                    "id" => value,
                    _ => throw S3Errors.InvalidArgument("Invalid grant header", "x-amz-grant-" + g, item),
                };
                grants.Add(new Grant(grantee, permission));
            }
        }
        if (body is not null)
            foreach (var grant in Children(Child(body.Root, "AccessControlList"), "Grant"))
            {
                var permission = Text(grant, "Permission") ?? throw S3Errors.MalformedXml();
                if (permission is not ("READ" or "WRITE" or "READ_ACP" or "WRITE_ACP" or "FULL_CONTROL")) throw S3Errors.MalformedXml();
                grants.Add(new Grant(GranteeOf(Child(grant, "Grantee") ?? throw S3Errors.MalformedXml()), permission));
            }
        if (grants.Any(g => g.Grantee is AllUsers or AuthenticatedUsers) && LoadPublicAccess(bucket).BlockPublicAcls)
            throw S3Errors.Denied("Access Denied: public ACLs are blocked by the BlockPublicAcls block public access setting.");
        return grants;
    }

    private static XElement AclXml(Bucket bucket, List<Grant> grants)
    {
        XNamespace xsi = "http://www.w3.org/2001/XMLSchema-instance";
        XElement Grantee(string who) => who is AllUsers or AuthenticatedUsers
            ? X("Grantee", new XAttribute(XNamespace.Xmlns + "xsi", xsi), new XAttribute(xsi + "type", "Group"), X("URI", "http://acs.amazonaws.com/groups/global/" + who))
            : X("Grantee", new XAttribute(XNamespace.Xmlns + "xsi", xsi), new XAttribute(xsi + "type", "CanonicalUser"), X("ID", who), X("DisplayName", who));
        return X("AccessControlPolicy",
            X("Owner", X("ID", bucket.Account), X("DisplayName", bucket.Account)),
            X("AccessControlList", new[] { new Grant(bucket.Account, "FULL_CONTROL") }.Concat(grants).Select(g => X("Grant", Grantee(g.Grantee), X("Permission", g.Permission)))));
    }

    private async Task PutAclAsync(AwsContext c, S3Request r, string? key)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var version = r.Param("versionId");
        var action = key is null ? "s3:PutBucketAcl" : version is null ? "s3:PutObjectAcl" : "s3:PutObjectVersionAcl";
        ObjectRow? row = key is null ? null : FindObject(bucket.Name, key, version);
        Gate(c, bucket, action, ObjectArn(bucket.Name, key), null, row?.Acl);
        if (key is not null && row is null) throw version is null ? S3Errors.NoSuchKey(key) : S3Errors.NoSuchVersion(key, version);
        var grants = await ReadAclAsync(c, bucket, true, false) ?? throw S3Errors.Make("MissingSecurityHeader", "Your request was missing a required header", 400, ("MissingHeaderName", "x-amz-acl"));
        if (key is null) SetConfig(bucket.Name, "acl", System.Text.Json.JsonSerializer.Serialize(grants));
        else
        {
            Db.Write(s => s.Run("UPDATE objects SET acl=$a WHERE bucket=$b AND key=$k AND version=$v", ("$a", System.Text.Json.JsonSerializer.Serialize(grants)), ("$b", bucket.Name), ("$k", key), ("$v", row!.Version)));
            Notify(c, bucket, "ObjectAcl:Put", row!);
        }
        if (row is not null && Versioned(bucket, row)) c.Http.Response.Headers["x-amz-version-id"] = row.Version;
    }

    private async Task GetAclAsync(AwsContext c, S3Request r, string? key)
    {
        var bucket = RequireBucket(c, r.Bucket);
        var version = r.Param("versionId");
        var action = key is null ? "s3:GetBucketAcl" : version is null ? "s3:GetObjectAcl" : "s3:GetObjectVersionAcl";
        ObjectRow? row = key is null ? null : FindObject(bucket.Name, key, version);
        Gate(c, bucket, action, ObjectArn(bucket.Name, key), null, row?.Acl);
        if (key is not null && (row is null || row.Marker)) throw version is null || row is null ? S3Errors.NoSuchKey(key) : S3Errors.Make("MethodNotAllowed", "The specified method is not allowed against this resource.", 405);
        if (row is not null && Versioned(bucket, row)) c.Http.Response.Headers["x-amz-version-id"] = row.Version;
        await Xml(c, AclXml(bucket, key is null ? BucketAcl(bucket) : row!.Acl ?? []));
    }

    // ---------- policy, public access, ownership ----------

    private async Task PutPolicyAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:PutBucketPolicy", ObjectArn(bucket.Name));
        var bytes = await ReadBodyAsync(c, 20 * 1024);
        var text = Encoding.UTF8.GetString(bytes);
        Policy policy;
        try { policy = Policy.Parse("bucket policy", text); }
        catch (AwsException e) when (e.Code == "MalformedPolicyDocument") { throw S3Errors.Make("MalformedPolicy", e.Message); }
        foreach (var s in policy.Statements)
        {
            if (s.Principals is null) throw S3Errors.Make("MalformedPolicy", "Missing required field Principal");
            var arn = ObjectArn(bucket.Name);
            if (s.Resources.Count == 0 || s.Resources.Any(x => x != arn && !x.StartsWith(arn + "/", StringComparison.Ordinal) && x != "*" && !x.StartsWith(arn, StringComparison.Ordinal)))
                throw S3Errors.Make("MalformedPolicy", "Policy has invalid resource");
        }
        if (IsPublicPolicy(policy) && LoadPublicAccess(bucket).BlockPublicPolicy)
            throw S3Errors.Denied("User: " + c.Principal.Arn + " is not authorized to perform: s3:PutBucketPolicy on resource: " + ObjectArn(bucket.Name) + " because public policies are blocked by the BlockPublicPolicy block public access setting.");
        SetConfig(bucket.Name, "policy", text);
        c.Http.Response.StatusCode = 204;
    }

    private Task GetPolicyAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketPolicy", ObjectArn(bucket.Name));
        var policy = Config(bucket.Name, "policy") ?? throw S3Errors.Make("NoSuchBucketPolicy", "The bucket policy does not exist", 404, ("BucketName", bucket.Name));
        c.Http.Response.ContentType = "application/json";
        return c.Http.Response.WriteAsync(policy, c.Cancel);
    }

    private Task GetPolicyStatusAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketPolicyStatus", ObjectArn(bucket.Name));
        var policy = Config(bucket.Name, "policy") ?? throw S3Errors.Make("NoSuchBucketPolicy", "The bucket policy does not exist", 404, ("BucketName", bucket.Name));
        return Xml(c, X("PolicyStatus", X("IsPublic", IsPublicPolicy(Policy.Parse("bucket policy", policy)) ? "true" : "false")));
    }

    private async Task PutPublicAccessBlockAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:PutBucketPublicAccessBlock", ObjectArn(bucket.Name));
        var root = (await ReadXmlAsync(c)).Root!;
        var flags = new[] { "BlockPublicAcls", "IgnorePublicAcls", "BlockPublicPolicy", "RestrictPublicBuckets" };
        var config = X("PublicAccessBlockConfiguration", flags.Select(f => X(f, (Text(root, f) ?? "false").ToLowerInvariant() is "true" ? "true" : "false")));
        SetConfig(bucket.Name, "pab", config.ToString(SaveOptions.DisableFormatting));
        c.Http.Response.StatusCode = 200;
    }

    private Task GetPublicAccessBlockAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketPublicAccessBlock", ObjectArn(bucket.Name));
        var xml = Config(bucket.Name, "pab") ?? throw S3Errors.Make("NoSuchPublicAccessBlockConfiguration", "The public access block configuration was not found", 404, ("BucketName", bucket.Name));
        return Xml(c, Stored(xml));
    }

    private async Task PutOwnershipAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:PutBucketOwnershipControls", ObjectArn(bucket.Name));
        var root = (await ReadXmlAsync(c)).Root!;
        var value = Text(Child(root, "Rule"), "ObjectOwnership");
        if (value is not ("BucketOwnerEnforced" or "BucketOwnerPreferred" or "ObjectWriter")) throw S3Errors.MalformedXml();
        Db.Write(s => s.Run("UPDATE buckets SET ownership=$o WHERE name=$n", ("$o", value), ("$n", bucket.Name)));
    }

    private Task GetOwnershipAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:GetBucketOwnershipControls", ObjectArn(bucket.Name));
        if (bucket.Ownership.Length == 0) throw S3Errors.Make("OwnershipControlsNotFoundError", "The bucket ownership controls were not found", 404, ("BucketName", bucket.Name));
        return Xml(c, X("OwnershipControls", X("Rule", X("ObjectOwnership", bucket.Ownership))));
    }

    private Task DeleteOwnershipAsync(AwsContext c, S3Request r)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, "s3:PutBucketOwnershipControls", ObjectArn(bucket.Name));
        Db.Write(s => s.Run("UPDATE buckets SET ownership='' WHERE name=$n", ("$n", bucket.Name)));
        c.Http.Response.StatusCode = 204;
        return Task.CompletedTask;
    }

    private Task DeleteConfigAsync(AwsContext c, S3Request r, string kind, string action)
    {
        var bucket = RequireBucket(c, r.Bucket);
        Gate(c, bucket, action, ObjectArn(bucket.Name));
        Db.Write(s => s.Run("DELETE FROM bucket_config WHERE bucket=$b AND kind=$k", ("$b", bucket.Name), ("$k", kind)));
        c.Http.Response.StatusCode = 204;
        return Task.CompletedTask;
    }
}
