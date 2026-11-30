using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using LocalCloud.Core;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3PresignTests : S3TestBase
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false });

    private async Task<(AmazonS3Client S3, string Bucket)> BucketAsync(AWSCredentials? credentials = null)
    {
        var s3 = S3(credentials);
        var bucket = await NewBucketAsync(S3());
        await S3().PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "doc.txt", ContentBody = "hello presigned" });
        return (s3, bucket);
    }

    private static string Url(AmazonS3Client s3, string bucket, string key, HttpVerb verb = HttpVerb.GET, TimeSpan? valid = null, Action<GetPreSignedUrlRequest>? tweak = null)
    {
        var request = new GetPreSignedUrlRequest { BucketName = bucket, Key = key, Verb = verb, Expires = DateTime.UtcNow.Add(valid ?? TimeSpan.FromMinutes(5)), Protocol = Protocol.HTTP };
        tweak?.Invoke(request);
        return s3.GetPreSignedURL(request);
    }

    private void Moved(TimeSpan by) => Engine.Engine.Services.Clock.Set(by);

    [Fact]
    public async Task A_presigned_get_reads_the_object_without_credentials()
    {
        var (s3, bucket) = await BucketAsync();
        var response = await Http.GetAsync(Url(s3, bucket, "doc.txt"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("hello presigned", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Signed_response_overrides_apply_and_unsigned_ones_break_the_signature()
    {
        var (s3, bucket) = await BucketAsync();
        var signed = Url(s3, bucket, "doc.txt", tweak: r => r.ResponseHeaderOverrides.ContentType = "text/x-signed");
        var ok = await Http.GetAsync(signed);
        Assert.Equal("text/x-signed", ok.Content.Headers.ContentType!.MediaType);
        var added = await Http.GetAsync(Url(s3, bucket, "doc.txt") + "&response-content-type=text%2Fevil");
        Assert.Equal(HttpStatusCode.Forbidden, added.StatusCode);
        Assert.Contains("SignatureDoesNotMatch", await added.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task An_expired_url_is_refused_by_the_engine_clock()
    {
        var (s3, bucket) = await BucketAsync();
        var url = Url(s3, bucket, "doc.txt", valid: TimeSpan.FromMinutes(1));
        Moved(TimeSpan.FromMinutes(30));
        try
        {
            var response = await Http.GetAsync(url);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Contains("AccessDenied", text);
            Assert.Contains("expired", text);
        }
        finally { Moved(TimeSpan.Zero); }
        Assert.Equal(HttpStatusCode.OK, (await Http.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task A_url_cannot_be_stretched_or_pointed_elsewhere()
    {
        var (s3, bucket) = await BucketAsync();
        await S3().PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "other.txt", ContentBody = "other" });
        var url = Url(s3, bucket, "doc.txt");
        var flipped = url[..^1] + (url[^1] == '0' ? '1' : '0');
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync(flipped)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync(url.Replace("doc.txt", "other.txt"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync(url + "&x-extra=1")).StatusCode);
        var expires = System.Text.RegularExpressions.Regex.Replace(url, "X-Amz-Expires=\\d+", "X-Amz-Expires=600000");
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync(expires)).StatusCode);
        var put = await Http.PutAsync(url, new StringContent("overwrite"));
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal("hello presigned", await ReadAsync(await S3().GetObjectAsync(bucket, "doc.txt")));
    }

    [Fact]
    public async Task A_lifetime_over_seven_days_is_refused()
    {
        var (s3, bucket) = await BucketAsync();
        var url = Url(s3, bucket, "doc.txt", valid: TimeSpan.FromDays(6));
        var response = await Http.GetAsync(System.Text.RegularExpressions.Regex.Replace(url, "X-Amz-Expires=\\d+", "X-Amz-Expires=700000"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("AuthorizationQueryParametersError", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_presigned_put_stores_the_body_and_a_different_content_type_is_refused()
    {
        var (s3, bucket) = await BucketAsync();
        var url = Url(s3, bucket, "uploaded.txt", HttpVerb.PUT, tweak: r => r.ContentType = "text/plain");
        var body = new StringContent("from a url", Encoding.UTF8);
        body.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        Assert.Equal(HttpStatusCode.OK, (await Http.PutAsync(url, body)).StatusCode);
        var got = await S3().GetObjectAsync(bucket, "uploaded.txt");
        Assert.Equal("from a url", await ReadAsync(got));
        Assert.StartsWith("text/plain", got.Headers.ContentType);
        var wrong = new StringContent("sneaky");
        wrong.Headers.ContentType = new MediaTypeHeaderValue("application/x-evil");
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.PutAsync(url, wrong)).StatusCode);
        Assert.Equal("from a url", await ReadAsync(await S3().GetObjectAsync(bucket, "uploaded.txt")));
    }

    [Fact]
    public async Task A_url_has_only_the_power_of_the_user_who_signed_it()
    {
        var root = S3();
        var bucket = await NewBucketAsync(root);
        await root.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" });
        var weak = S3(await UserAsync("weak", Allow("s3:ListBucket")));
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync(Url(weak, bucket, "k"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.PutAsync(Url(weak, bucket, "n", HttpVerb.PUT), new StringContent("x"))).StatusCode);
        var strong = S3(await UserAsync("strong", Allow("s3:GetObject")));
        Assert.Equal(HttpStatusCode.OK, (await Http.GetAsync(Url(strong, bucket, "k"))).StatusCode);
    }

    [Fact]
    public async Task A_url_signed_with_a_deleted_key_stops_working()
    {
        var root = S3();
        var bucket = await NewBucketAsync(root);
        await root.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" });
        var creds = await UserAsync("short-lived", Allow("s3:GetObject"));
        var url = Url(S3(creds), bucket, "k");
        Assert.Equal(HttpStatusCode.OK, (await Http.GetAsync(url)).StatusCode);
        var id = ((BasicAWSCredentials)creds).GetCredentials().AccessKey;
        await Iam().DeleteAccessKeyAsync(new Amazon.IdentityManagement.Model.DeleteAccessKeyRequest { UserName = "short-lived", AccessKeyId = id });
        Assert.Equal(HttpStatusCode.Forbidden, (await Http.GetAsync(url)).StatusCode);
    }

    // ---------- POST form uploads ----------

    private static string PolicyDocument(string bucket, TimeSpan valid, params string[] conditions) =>
        "{\"expiration\":\"" + DateTime.UtcNow.Add(valid).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") + "\",\"conditions\":[{\"bucket\":\"" + bucket + "\"}," + string.Join(",", conditions.Append("@SIG@")) + "]}";

    private Dictionary<string, string> Signed(string bucket, string policyJson, string key, AWSCredentials? credentials = null, Dictionary<string, string>? extra = null)
    {
        var creds = (credentials ?? Engine.Root).GetCredentials();
        var now = DateTime.UtcNow;
        var date = now.ToString("yyyyMMdd");
        var credential = $"{creds.AccessKey}/{date}/us-east-1/s3/aws4_request";
        var amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'");
        // Every form field must be named by a condition, the signing fields included.
        policyJson = policyJson.Replace("@SIG@", "{\"x-amz-algorithm\":\"AWS4-HMAC-SHA256\"},{\"x-amz-credential\":\"" + credential + "\"},{\"x-amz-date\":\"" + amzDate + "\"}");
        var policy = Convert.ToBase64String(Encoding.UTF8.GetBytes(policyJson));
        var signature = SigV4.Hex(HMACSHA256.HashData(SigV4.Key(creds.SecretKey, date, "us-east-1", "s3"), Encoding.UTF8.GetBytes(policy)));
        var fields = new Dictionary<string, string>
        {
            ["key"] = key, ["x-amz-algorithm"] = "AWS4-HMAC-SHA256", ["x-amz-credential"] = credential,
            ["x-amz-date"] = amzDate, ["policy"] = policy, ["x-amz-signature"] = signature,
        };
        foreach (var (k, v) in extra ?? []) fields[k] = v;
        return fields;
    }

    private async Task<HttpResponseMessage> PostAsync(string bucket, Dictionary<string, string> fields, byte[] file, string fileName = "upload.bin")
    {
        var form = new MultipartFormDataContent();
        foreach (var (k, v) in fields) form.Add(new StringContent(v), k);
        var content = new ByteArrayContent(file);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", fileName);
        return await Http.PostAsync($"{Engine.Url}/{bucket}", form);
    }

    private static string Starts(string key) => $"[\"starts-with\",\"$key\",\"{key}\"]";

    [Fact]
    public async Task A_signed_form_stores_the_file_under_the_key_and_filename()
    {
        var bucket = await NewBucketAsync();
        var fields = Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"), "[\"content-length-range\",1,1000]"), "up/${filename}");
        var response = await PostAsync(bucket, fields, "posted body"u8.ToArray(), "name.txt");
        Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync() + string.Join(" | ", Engine.Engine.Services.Log.Recent(5).Select(x => x.Operation + ":" + x.ErrorCode)));
        Assert.Equal("posted body", await ReadAsync(await S3().GetObjectAsync(bucket, "up/name.txt")));
        Assert.Contains("\"", response.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task A_form_can_ask_for_201_xml_or_a_redirect()
    {
        var bucket = await NewBucketAsync();
        var created = await PostAsync(bucket, Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"), "{\"success_action_status\":\"201\"}"), "up/a", extra: new() { ["success_action_status"] = "201" }), [1, 2, 3]);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains("<PostResponse", await created.Content.ReadAsStringAsync());
        var redirect = await PostAsync(bucket, Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"), "{\"success_action_redirect\":\"https://app.example/done\"}"), "up/b", extra: new() { ["success_action_redirect"] = "https://app.example/done" }), [1]);
        Assert.Equal(HttpStatusCode.SeeOther, redirect.StatusCode);
        Assert.StartsWith("https://app.example/done?bucket=", redirect.Headers.Location!.ToString());
        Assert.Contains("key=up%2Fb", redirect.Headers.Location.OriginalString);
        // A redirect that is not an http(s) URL is ignored rather than followed.
        var script = await PostAsync(bucket, Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"), "{\"success_action_redirect\":\"javascript:alert(1)\"}"), "up/c", extra: new() { ["success_action_redirect"] = "javascript:alert(1)" }), [1]);
        Assert.Equal(HttpStatusCode.NoContent, script.StatusCode);
        Assert.Null(script.Headers.Location?.ToString().StartsWith("javascript") == true ? script.Headers.Location : null);
    }

    [Fact]
    public async Task A_form_that_breaks_its_own_policy_stores_nothing()
    {
        var bucket = await NewBucketAsync();
        var s3 = S3();
        var policy = PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"), "[\"content-length-range\",1,10]");
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(bucket, Signed(bucket, policy, "elsewhere/a"), [1])).StatusCode);
        var tooBig = await PostAsync(bucket, Signed(bucket, policy, "up/big"), new byte[100]);
        Assert.True((int)tooBig.StatusCode is 400 or 403);
        var extra = await PostAsync(bucket, Signed(bucket, policy, "up/extra", extra: new() { ["x-amz-meta-sneaky"] = "1" }), [1]);
        Assert.Equal(HttpStatusCode.Forbidden, extra.StatusCode);
        Assert.Contains("Extra input fields", await extra.Content.ReadAsStringAsync());
        var wrongBucket = await PostAsync(bucket, Signed(bucket, PolicyDocument("some-other-bucket", TimeSpan.FromMinutes(5), Starts("up/")), "up/x"), [1]);
        Assert.Equal(HttpStatusCode.Forbidden, wrongBucket.StatusCode);
        Assert.Empty((await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects ?? []);
    }

    [Fact]
    public async Task A_form_policy_expires_by_the_engine_clock()
    {
        var bucket = await NewBucketAsync();
        var fields = Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/")), "up/a");
        Moved(TimeSpan.FromHours(1));
        HttpResponseMessage response;
        try { response = await PostAsync(bucket, fields, [1]); }
        finally { Moved(TimeSpan.Zero); }
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("expired", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_tampered_policy_or_signature_is_refused()
    {
        var bucket = await NewBucketAsync();
        var policy = PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"));
        var fields = Signed(bucket, policy, "up/a");
        fields["policy"] = Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("")), "up/a")["policy"];
        var swapped = await PostAsync(bucket, fields, [1]);
        Assert.Equal(HttpStatusCode.Forbidden, swapped.StatusCode);
        Assert.Contains("SignatureDoesNotMatch", await swapped.Content.ReadAsStringAsync());
        var noSignature = Signed(bucket, policy, "up/a");
        noSignature["x-amz-signature"] = new string('0', 64);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(bucket, noSignature, [1])).StatusCode);
        var unknown = Signed(bucket, policy, "up/a");
        unknown["x-amz-credential"] = "AKIANOTAREALKEY00000/20300101/us-east-1/s3/aws4_request";
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(bucket, unknown, [1])).StatusCode);
        var wrongAlgorithm = Signed(bucket, policy, "up/a");
        wrongAlgorithm["x-amz-algorithm"] = "AWS4-HMAC-SHA1";
        Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(bucket, wrongAlgorithm, [1])).StatusCode);
    }

    [Fact]
    public async Task A_form_without_a_policy_is_an_anonymous_write()
    {
        var root = S3();
        var bucket = await NewBucketAsync(root);
        var plain = await PostAsync(bucket, new() { ["key"] = "anon" }, [1]);
        Assert.Equal(HttpStatusCode.Forbidden, plain.StatusCode);
        await root.DeletePublicAccessBlockAsync(new DeletePublicAccessBlockRequest { BucketName = bucket });
        await root.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = bucket, OwnershipControls = new OwnershipControls { Rules = [new OwnershipControlsRule { ObjectOwnership = ObjectOwnership.ObjectWriter }] } });
        await root.PutBucketAclAsync(new PutBucketAclRequest { BucketName = bucket, ACL = S3CannedACL.PublicReadWrite });
        var open = await PostAsync(bucket, new() { ["key"] = "anon" }, [1, 2]);
        Assert.Equal(HttpStatusCode.NoContent, open.StatusCode);
        Assert.Equal(2, (await root.GetObjectMetadataAsync(bucket, "anon")).ContentLength);
    }

    [Fact]
    public async Task A_form_is_limited_to_what_the_signing_user_may_do()
    {
        var root = S3();
        var bucket = await NewBucketAsync(root);
        var weak = await UserAsync("form-weak", Allow("s3:GetObject"));
        var fields = Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/")), "up/a", weak);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(bucket, fields, [1])).StatusCode);
        var writer = await UserAsync("form-writer", Allow("s3:PutObject"));
        var good = Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/")), "up/a", writer);
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(bucket, good, [1])).StatusCode);
    }

    [Fact]
    public async Task A_form_checksum_field_is_verified_and_the_object_stores_it()
    {
        var bucket = await NewBucketAsync();
        var data = "checksummed"u8.ToArray();
        var wrong = Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"), "{\"x-amz-checksum-sha256\":\"" + Convert.ToBase64String(new byte[32]) + "\"}"), "up/a", extra: new() { ["x-amz-checksum-sha256"] = Convert.ToBase64String(new byte[32]) });
        var bad = await PostAsync(bucket, wrong, data);
        Assert.Contains("BadDigest", await bad.Content.ReadAsStringAsync());
        var sum = Convert.ToBase64String(SHA256.HashData(data));
        var good = Signed(bucket, PolicyDocument(bucket, TimeSpan.FromMinutes(5), Starts("up/"), "{\"x-amz-checksum-sha256\":\"" + sum + "\"}"), "up/b", extra: new() { ["x-amz-checksum-sha256"] = sum });
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(bucket, good, data)).StatusCode);
        var head = await S3().GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "up/b", ChecksumMode = ChecksumMode.ENABLED });
        Assert.Equal(sum, head.ChecksumSHA256);
        Assert.Equal("NoSuchKey", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => S3().GetObjectAsync(bucket, "up/a"))).ErrorCode);
    }

    [Fact]
    public async Task A_form_needs_multipart_and_a_file()
    {
        var bucket = await NewBucketAsync();
        var notMultipart = await Raw().SendAsync("POST", $"/{bucket}", body: "key=a"u8.ToArray(), headers: new() { ["Content-Type"] = "application/x-www-form-urlencoded" });
        Assert.Equal(412, notMultipart.Status);
        var form = new MultipartFormDataContent { { new StringContent("a"), "key" } };
        var noFile = await Http.PostAsync($"{Engine.Url}/{bucket}", form);
        Assert.Equal(HttpStatusCode.BadRequest, noFile.StatusCode);
    }
}
