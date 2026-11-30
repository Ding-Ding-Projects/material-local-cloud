using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalCloud.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    private const long MaxPostBody = 128L * 1024 * 1024;

    /// <summary>The same request, acting as another caller. Used when a form carries its own signature.</summary>
    private static AwsContext As(AwsContext c, Principal principal) => new()
    {
        Http = c.Http, Engine = c.Engine, Service = c.Service, Region = c.Region, AccountId = principal.AccountId, Principal = principal, Protocol = c.Protocol,
        RequestId = c.RequestId, Signature = c.Signature, PayloadHash = c.PayloadHash, Operation = c.Operation, BodyStream = c.BodyStream,
    };

    private static bool PolicyCondition(JsonElement condition, Dictionary<string, string> fields, string bucket, long fileLength, HashSet<string> covered)
    {
        string Field(string name) => name.StartsWith('$') ? name[1..] : name;
        string? Value(string name)
        {
            var f = Field(name).ToLowerInvariant();
            return f == "bucket" ? bucket : fields.GetValueOrDefault(f);
        }
        if (condition.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in condition.EnumerateObject())
            {
                covered.Add(p.Name.ToLowerInvariant());
                if (Value(p.Name) != p.Value.GetString()) return false;
            }
            return true;
        }
        if (condition.ValueKind != JsonValueKind.Array) return false;
        var items = condition.EnumerateArray().ToList();
        if (items.Count != 3) return false;
        var op = items[0].GetString()?.ToLowerInvariant();
        if (op == "content-length-range")
            return items[1].TryGetInt64(out var min) && items[2].TryGetInt64(out var max) && fileLength >= min && fileLength <= max;
        var name = items[1].GetString() ?? "";
        covered.Add(Field(name).ToLowerInvariant());
        var actual = Value(name);
        var expected = items[2].GetString() ?? "";
        return op switch
        {
            "eq" => actual == expected,
            "starts-with" => actual is not null && actual.StartsWith(expected, StringComparison.Ordinal),
            _ => false,
        };
    }

    private async Task PostObjectAsync(AwsContext c, S3Request r)
    {
        var request = c.Http.Request;
        if (!request.HasFormContentType || !(request.ContentType ?? "").StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            throw S3Errors.Make("PreconditionFailed", "At least one of the pre-conditions you specified did not hold", 412, ("Condition", "Bucket POST must be of the enclosure-type multipart/form-data"));
        var bucket = RequireBucket(c, r.Bucket);
        if (request.ContentLength > MaxPostBody) throw S3Errors.Make("EntityTooLarge", "Your proposed upload exceeds the maximum allowed size", 400);
        c.Http.Features.Set<IFormFeature>(new FormFeature(request, new FormOptions { MultipartBodyLengthLimit = MaxPostBody }));
        var form = await request.ReadFormAsync(c.Cancel);
        var file = form.Files.FirstOrDefault(f => f.Name.Equals("file", StringComparison.OrdinalIgnoreCase)) ?? throw S3Errors.Make("InvalidArgument", "POST requires exactly one file upload per request.", 400, ("ArgumentName", "file"), ("ArgumentValue", "null"));
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in form) fields[name.ToLowerInvariant()] = value.ToString();
        var rawKey = fields.GetValueOrDefault("key") ?? throw S3Errors.InvalidArgument("Bucket POST must contain a field named 'key'.  If it is specified, please check the order of the fields.", "key", "");
        var key = rawKey.Replace("${filename}", file.FileName, StringComparison.Ordinal);
        if (Encoding.UTF8.GetByteCount(key) > 1024) throw S3Errors.Make("KeyTooLongError", "Your key is too long");

        var principal = c.Principal;
        if (fields.TryGetValue("policy", out var policyText))
        {
            if (fields.GetValueOrDefault("x-amz-algorithm") != "AWS4-HMAC-SHA256") throw S3Errors.InvalidArgument("Unsupported signature algorithm. Only AWS4-HMAC-SHA256 is supported.", "x-amz-algorithm", fields.GetValueOrDefault("x-amz-algorithm") ?? "");
            var scope = (fields.GetValueOrDefault("x-amz-credential") ?? "").Split('/');
            if (scope.Length != 5 || scope[4] != "aws4_request") throw S3Errors.Make("AuthorizationQueryParametersError", "Error parsing the X-Amz-Credential parameter; the Credential is mal-formed.");
            var resolved = c.Engine.Credentials?.Resolve(scope[0]) ?? throw S3Errors.Make("InvalidAccessKeyId", "The AWS Access Key Id you provided does not exist in our records.", 403);
            if (resolved.SessionToken is not null && fields.GetValueOrDefault("x-amz-security-token") != resolved.SessionToken)
                throw S3Errors.Make("InvalidToken", "The provided token is malformed or otherwise invalid.");
            var expectedSignature = SigV4.Hex(HMACSHA256.HashData(SigV4.Key(resolved.SecretKey, scope[1], scope[2], scope[3]), Encoding.UTF8.GetBytes(policyText)));
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expectedSignature), Encoding.ASCII.GetBytes((fields.GetValueOrDefault("x-amz-signature") ?? "").ToLowerInvariant())))
                throw S3Errors.Make("SignatureDoesNotMatch", "The request signature we calculated does not match the signature you provided. Check your key and signing method.", 403);
            JsonDocument document;
            try { document = JsonDocument.Parse(Convert.FromBase64String(policyText)); }
            catch (Exception e) when (e is FormatException or JsonException) { throw S3Errors.Make("InvalidPolicyDocument", "Invalid Policy: Invalid JSON."); }
            using (document)
            {
                var root = document.RootElement;
                if (!root.TryGetProperty("expiration", out var exp) || !DateTimeOffset.TryParse(exp.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expires))
                    throw S3Errors.Make("InvalidPolicyDocument", "Invalid Policy: Policy missing expiration.");
                if (c.Now > expires) throw S3Errors.Denied("Invalid according to Policy: Policy expired.");
                var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "file", "policy", "x-amz-signature" };
                var forCheck = new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase);
                if (!root.TryGetProperty("conditions", out var conditions) || conditions.ValueKind != JsonValueKind.Array) throw S3Errors.Make("InvalidPolicyDocument", "Invalid Policy: Policy missing conditions.");
                var bucketConditioned = false;
                foreach (var condition in conditions.EnumerateArray())
                {
                    if (!PolicyCondition(condition, forCheck, bucket.Name, file.Length, covered))
                        throw S3Errors.Denied("Invalid according to Policy: Policy Condition failed: " + condition.GetRawText());
                    if (condition.ValueKind == JsonValueKind.Object && condition.TryGetProperty("bucket", out _) || condition.ValueKind == JsonValueKind.Array && condition.GetArrayLength() == 3 && condition[1].GetString() == "$bucket") bucketConditioned = true;
                }
                if (!bucketConditioned) throw S3Errors.Denied("Invalid according to Policy: Policy Condition failed: [\"eq\", \"$bucket\", \"" + bucket.Name + "\"]");
                foreach (var name in forCheck.Keys)
                    if (!covered.Contains(name) && !name.StartsWith("x-ignore-", StringComparison.Ordinal)) throw S3Errors.Denied("Invalid according to Policy: Extra input fields: " + name);
            }
            principal = resolved.Principal;
        }
        var actor = principal == c.Principal ? c : As(c, principal);
        var tags = new Dictionary<string, string>();
        Gate(actor, bucket, "s3:PutObject", ObjectArn(bucket.Name, key), fields.TryGetValue("acl", out var aclField) ? [("s3:x-amz-acl", aclField)] : null);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Content-Type"] = fields.GetValueOrDefault("content-type") ?? "binary/octet-stream" };
        foreach (var name in new[] { "cache-control", "content-disposition", "content-encoding", "content-language", "expires" })
            if (fields.TryGetValue(name, out var v)) headers[name] = v;
        foreach (var (name, v) in fields) if (name.StartsWith("x-amz-meta-", StringComparison.Ordinal)) headers[name] = v;
        List<Grant>? acl = null;
        if (aclField is not null)
        {
            if (bucket.Ownership == "BucketOwnerEnforced" && aclField != "bucket-owner-full-control") throw S3Errors.Make("AccessControlListNotSupported", "The bucket does not allow ACLs");
            if (bucket.Ownership != "BucketOwnerEnforced")
            {
                acl = Canned(aclField);
                if (acl.Any(g => g.Grantee is AllUsers or AuthenticatedUsers) && LoadPublicAccess(bucket).BlockPublicAcls) throw S3Errors.Denied("Access Denied: public ACLs are blocked by the BlockPublicAcls block public access setting.");
            }
        }
        var storage = fields.GetValueOrDefault("x-amz-storage-class") ?? "STANDARD";
        if (!StorageClasses.Contains(storage)) throw S3Errors.InvalidArgument("Unsupported storage class", "x-amz-storage-class", storage);
        var algorithms = Checksum.Algorithms.Where(a => fields.ContainsKey("x-amz-checksum-" + a)).ToList();
        var calculators = algorithms.ToDictionary(a => a, Checksum.Create);
        BlobStore.Blob blob;
        await using (var stream = file.OpenReadStream())
            blob = await _blobs.AddAsync(stream, MaxPostBody, chunk => { foreach (var k in calculators.Values) k.Append(chunk.Span); }, c.Cancel);
        var checksums = new Dictionary<string, string>();
        foreach (var (a, calc) in calculators)
        {
            checksums[a] = Convert.ToBase64String(calc.Finish());
            if (fields[("x-amz-checksum-" + a)] != checksums[a]) throw S3Errors.Make("BadDigest", $"The {a.ToUpperInvariant()} you specified did not match the calculated checksum.");
        }
        var (encryption, kms) = ResolveEncryptionFromFields(actor, bucket, key, fields);
        var row = new ObjectRow
        {
            Key = key, Size = blob.Length, Etag = blob.Md5, Modified = c.Now.ToUnixTimeMilliseconds(), StorageClass = storage, Headers = headers, Tags = tags, Checksums = checksums,
            Acl = acl, Segments = [new Segment(blob.Id, blob.Length)], Encryption = encryption, Kms = kms, Owner = bucket.Account,
        };
        Db.Write(s => Publish(s, bucket.Name, row));

        var response = c.Http.Response;
        response.Headers.ETag = Quote(row.Etag);
        if (Versioned(bucket, row)) response.Headers["x-amz-version-id"] = row.Version;
        var location = $"{c.Engine.Options.BaseUrl}/{bucket.Name}/{UrlEncode(key)}";
        if (fields.TryGetValue("success_action_redirect", out var redirect) && Uri.TryCreate(redirect, UriKind.Absolute, out var target) && target.Scheme is "http" or "https")
        {
            var separator = target.Query.Length > 0 ? "&" : "?";
            response.StatusCode = 303;
            response.Headers.Location = $"{redirect}{separator}bucket={Uri.EscapeDataString(bucket.Name)}&key={Uri.EscapeDataString(key)}&etag={Uri.EscapeDataString(Quote(row.Etag))}";
        }
        else
        {
            var status = fields.GetValueOrDefault("success_action_status") is "200" or "201" ? int.Parse(fields["success_action_status"], CultureInfo.InvariantCulture) : 204;
            response.Headers.Location = location;
            if (status == 201) await Xml(c, X("PostResponse", X("Location", location), X("Bucket", bucket.Name), X("Key", key), X("ETag", Quote(row.Etag))), 201);
            else response.StatusCode = status;
        }
        Notify(c, bucket, "ObjectCreated:Post", row);
    }

    private (string? Algorithm, string? Kms) ResolveEncryptionFromFields(AwsContext c, Bucket bucket, string key, Dictionary<string, string> fields)
    {
        if (fields.ContainsKey("x-amz-server-side-encryption-customer-algorithm")) throw AwsException.NotBuilt("s3", "customer-provided encryption keys (SSE-C)");
        var algorithm = fields.GetValueOrDefault("x-amz-server-side-encryption");
        if (algorithm is null || algorithm == "AES256") return (algorithm ?? "AES256", null);
        if (algorithm != "aws:kms") throw S3Errors.InvalidArgument("The encryption method specified is not supported", "x-amz-server-side-encryption", algorithm);
        if (_engine.KeyService is not { } keys) throw S3Errors.Make("NotImplemented", "Server-side encryption with aws:kms needs the key management service, which is not available in this engine.", 501);
        keys.Encrypt(c.Principal, bucket.Account, bucket.Region, fields.GetValueOrDefault("x-amz-server-side-encryption-aws-kms-key-id"), RandomNumberGenerator.GetBytes(32), new Dictionary<string, string> { ["aws:s3:arn"] = ObjectArn(bucket.Name, key) }, out var arn);
        return (algorithm, arn);
    }
}
