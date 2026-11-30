using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3WebTests : S3TestBase
{
    private async Task<(AmazonS3Client S3, string Bucket)> OpenBucketAsync()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.DeletePublicAccessBlockAsync(new DeletePublicAccessBlockRequest { BucketName = bucket });
        return (s3, bucket);
    }

    private static Task CorsAsync(AmazonS3Client s3, string bucket, params CORSRule[] rules) =>
        s3.PutCORSConfigurationAsync(new PutCORSConfigurationRequest { BucketName = bucket, Configuration = new CORSConfiguration { Rules = [.. rules] } });

    // ---------- CORS ----------

    [Fact]
    public async Task A_preflight_is_answered_from_the_first_matching_rule()
    {
        var (s3, bucket) = await OpenBucketAsync();
        await CorsAsync(s3, bucket,
            new CORSRule { AllowedOrigins = ["https://app.example.com"], AllowedMethods = ["GET", "PUT"], AllowedHeaders = ["x-custom-*", "content-type"], ExposeHeaders = ["ETag"], MaxAgeSeconds = 600 },
            new CORSRule { AllowedOrigins = ["*"], AllowedMethods = ["GET"] });
        var ok = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://app.example.com", ["Access-Control-Request-Method"] = "PUT", ["Access-Control-Request-Headers"] = "x-custom-one, Content-Type" });
        Assert.Equal(200, ok.Status);
        Assert.Equal("https://app.example.com", ok.Header("Access-Control-Allow-Origin"));
        Assert.Contains("PUT", ok.Header("Access-Control-Allow-Methods")!);
        Assert.Equal("600", ok.Header("Access-Control-Max-Age"));
        Assert.Equal("ETag", ok.Header("Access-Control-Expose-Headers"));
        Assert.Contains("Origin", ok.Header("Vary")!);
        // The second rule allows any origin but only GET.
        var wildcard = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://elsewhere.example", ["Access-Control-Request-Method"] = "GET" });
        Assert.Equal("*", wildcard.Header("Access-Control-Allow-Origin"));
        var wrongMethod = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://elsewhere.example", ["Access-Control-Request-Method"] = "DELETE" });
        Assert.Equal(403, wrongMethod.Status);
        Assert.Contains("AccessForbidden", wrongMethod.Text);
        var wrongHeader = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://app.example.com", ["Access-Control-Request-Method"] = "PUT", ["Access-Control-Request-Headers"] = "x-forbidden" });
        Assert.Equal(403, wrongHeader.Status);
        Assert.Null(wrongHeader.Header("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task A_preflight_needs_origin_and_method_and_a_configuration()
    {
        var (s3, bucket) = await OpenBucketAsync();
        var none = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://a.example", ["Access-Control-Request-Method"] = "GET" });
        Assert.Equal(403, none.Status);
        await CorsAsync(s3, bucket, new CORSRule { AllowedOrigins = ["https://*.example.com"], AllowedMethods = ["GET"] });
        var noMethod = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://a.example.com" });
        Assert.Equal(400, noMethod.Status);
        var wildcardOrigin = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://a.example.com", ["Access-Control-Request-Method"] = "GET" });
        Assert.Equal(200, wildcardOrigin.Status);
        var notMatching = await Raw().SendAsync("OPTIONS", $"/{bucket}/k", sign: false, headers: new() { ["Origin"] = "https://evil.org", ["Access-Control-Request-Method"] = "GET" });
        Assert.Equal(403, notMatching.Status);
        var absent = await Raw().SendAsync("OPTIONS", "/no-such-bucket-here/k", sign: false, headers: new() { ["Origin"] = "https://a.example.com", ["Access-Control-Request-Method"] = "GET" });
        Assert.Equal(404, absent.Status);
    }

    [Fact]
    public async Task Normal_responses_carry_cors_headers_only_for_matching_origins_and_errors_do_too()
    {
        var (s3, bucket) = await OpenBucketAsync();
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" });
        await CorsAsync(s3, bucket, new CORSRule { AllowedOrigins = ["https://app.example.com"], AllowedMethods = ["GET", "HEAD"], ExposeHeaders = ["x-amz-request-id"] });
        var good = await Raw().SendAsync("GET", $"/{bucket}/k", headers: new() { ["Origin"] = "https://app.example.com" });
        Assert.Equal("https://app.example.com", good.Header("Access-Control-Allow-Origin"));
        Assert.Equal("x-amz-request-id", good.Header("Access-Control-Expose-Headers"));
        var other = await Raw().SendAsync("GET", $"/{bucket}/k", headers: new() { ["Origin"] = "https://evil.org" });
        Assert.Null(other.Header("Access-Control-Allow-Origin"));
        var missing = await Raw().SendAsync("GET", $"/{bucket}/nope", headers: new() { ["Origin"] = "https://app.example.com" });
        Assert.Equal(404, missing.Status);
        Assert.Equal("https://app.example.com", missing.Header("Access-Control-Allow-Origin"));
        var noOrigin = await Raw().SendAsync("GET", $"/{bucket}/k");
        Assert.Null(noOrigin.Header("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Cors_configurations_are_validated_and_round_trip()
    {
        var (s3, bucket) = await OpenBucketAsync();
        var bad = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => CorsAsync(s3, bucket, new CORSRule { AllowedOrigins = ["*"], AllowedMethods = ["PATCH"] }));
        Assert.Equal("InvalidRequest", bad.ErrorCode);
        var empty = await Raw().SendAsync("PUT", $"/{bucket}?cors", body: "<CORSConfiguration></CORSConfiguration>"u8.ToArray());
        Assert.Contains("MalformedXML", empty.Text);
        await CorsAsync(s3, bucket, new CORSRule { Id = "r1", AllowedOrigins = ["https://a"], AllowedMethods = ["GET"], AllowedHeaders = ["*"] });
        var got = (await s3.GetCORSConfigurationAsync(bucket)).Configuration;
        Assert.Equal("r1", Assert.Single(got.Rules).Id);
        await s3.DeleteCORSConfigurationAsync(bucket);
        var gone = await Raw().SendAsync("GET", $"/{bucket}?cors");
        Assert.Equal(404, gone.Status);
        Assert.Contains("NoSuchCORSConfiguration", gone.Text);
    }

    // ---------- website ----------

    private async Task<string> WebsiteBucketAsync(string xml, params (string Key, string Body, string? Redirect)[] objects)
    {
        var (s3, bucket) = await OpenBucketAsync();
        foreach (var (key, body, redirect) in objects)
            await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = body, ContentType = "text/html", WebsiteRedirectLocation = redirect, CannedACL = null });
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""" });
        var put = await Raw().SendAsync("PUT", $"/{bucket}?website", body: Encoding.UTF8.GetBytes(xml));
        Assert.Equal(200, put.Status);
        return bucket;
    }

    private Task<RawS3.Response> WebAsync(string bucket, string path, string method = "GET") =>
        Raw().SendAsync(method, path, host: $"{bucket}.s3-website.localhost:{Engine.Engine.Port}", sign: false);

    private const string Basic = "<WebsiteConfiguration><IndexDocument><Suffix>index.html</Suffix></IndexDocument><ErrorDocument><Key>oops.html</Key></ErrorDocument></WebsiteConfiguration>";

    [Fact]
    public async Task The_website_endpoint_serves_index_documents_and_the_error_document()
    {
        var bucket = await WebsiteBucketAsync(Basic, ("index.html", "<h1>home</h1>", null), ("docs/index.html", "<h1>docs</h1>", null), ("oops.html", "<h1>custom 404</h1>", null), ("page.html", "page", null));
        var root = await WebAsync(bucket, "/");
        Assert.Equal(200, root.Status);
        Assert.Equal("<h1>home</h1>", root.Text);
        Assert.StartsWith("text/html", root.Header("Content-Type"));
        Assert.Equal("<h1>docs</h1>", (await WebAsync(bucket, "/docs/")).Text);
        var redirect = await WebAsync(bucket, "/docs");
        Assert.Equal(302, redirect.Status);
        Assert.Equal("/docs/", redirect.Header("Location"));
        Assert.Equal("page", (await WebAsync(bucket, "/page.html")).Text);
        var missing = await WebAsync(bucket, "/missing.html");
        Assert.Equal(404, missing.Status);
        Assert.Equal("<h1>custom 404</h1>", missing.Text);
        var head = await WebAsync(bucket, "/page.html", "HEAD");
        Assert.Equal(200, head.Status);
        Assert.Empty(head.Body);
        Assert.Equal(405, (await WebAsync(bucket, "/page.html", "POST")).Status);
    }

    [Fact]
    public async Task Without_the_public_grant_the_website_endpoint_says_403_and_the_data_api_stays_private()
    {
        var (s3, bucket) = await OpenBucketAsync();
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "index.html", ContentBody = "secret" });
        await Raw().SendAsync("PUT", $"/{bucket}?website", body: Encoding.UTF8.GetBytes(Basic));
        var response = await WebAsync(bucket, "/");
        Assert.Equal(403, response.Status);
        Assert.Contains("AccessDenied", response.Text);
        Assert.DoesNotContain("secret", response.Text);
        var noConfig = await WebAsync(await NewBucketAsync(), "/");
        Assert.Equal(404, noConfig.Status);
        Assert.Contains("NoSuchWebsiteConfiguration", noConfig.Text);
    }

    [Fact]
    public async Task Object_redirect_locations_and_routing_rules_redirect()
    {
        var bucket = await WebsiteBucketAsync(
            "<WebsiteConfiguration><IndexDocument><Suffix>index.html</Suffix></IndexDocument><RoutingRules>"
            + "<RoutingRule><Condition><KeyPrefixEquals>old/</KeyPrefixEquals></Condition><Redirect><ReplaceKeyPrefixWith>new/</ReplaceKeyPrefixWith><HttpRedirectCode>301</HttpRedirectCode></Redirect></RoutingRule>"
            + "<RoutingRule><Condition><HttpErrorCodeReturnedEquals>404</HttpErrorCodeReturnedEquals></Condition><Redirect><HostName>fallback.example.org</HostName><HttpRedirectCode>302</HttpRedirectCode></Redirect></RoutingRule>"
            + "</RoutingRules></WebsiteConfiguration>",
            ("index.html", "home", null), ("moved.html", "x", "/elsewhere.html"));
        var viaObject = await WebAsync(bucket, "/moved.html");
        Assert.Equal(301, viaObject.Status);
        Assert.Equal("/elsewhere.html", viaObject.Header("Location"));
        var prefix = await WebAsync(bucket, "/old/thing.html");
        Assert.Equal(301, prefix.Status);
        Assert.EndsWith("/new/thing.html", prefix.Header("Location"));
        var fallback = await WebAsync(bucket, "/nothing-here");
        Assert.Equal(302, fallback.Status);
        Assert.StartsWith("http://fallback.example.org/", fallback.Header("Location"));
    }

    [Fact]
    public async Task Redirect_all_requests_sends_every_path_elsewhere()
    {
        var bucket = await WebsiteBucketAsync("<WebsiteConfiguration><RedirectAllRequestsTo><HostName>example.org</HostName><Protocol>https</Protocol></RedirectAllRequestsTo></WebsiteConfiguration>");
        var response = await WebAsync(bucket, "/some/path");
        Assert.Equal(301, response.Status);
        Assert.Equal("https://example.org/some/path", response.Header("Location"));
    }

    [Fact]
    public async Task Website_configurations_are_validated_and_round_trip()
    {
        var (s3, bucket) = await OpenBucketAsync();
        var noSuffix = await Raw().SendAsync("PUT", $"/{bucket}?website", body: "<WebsiteConfiguration><IndexDocument><Suffix></Suffix></IndexDocument></WebsiteConfiguration>"u8.ToArray());
        Assert.Equal(400, noSuffix.Status);
        var slash = await Raw().SendAsync("PUT", $"/{bucket}?website", body: "<WebsiteConfiguration><IndexDocument><Suffix>a/b.html</Suffix></IndexDocument></WebsiteConfiguration>"u8.ToArray());
        Assert.Equal(400, slash.Status);
        var mixed = await Raw().SendAsync("PUT", $"/{bucket}?website", body: "<WebsiteConfiguration><RedirectAllRequestsTo><HostName>h</HostName></RedirectAllRequestsTo><IndexDocument><Suffix>i.html</Suffix></IndexDocument></WebsiteConfiguration>"u8.ToArray());
        Assert.Equal(400, mixed.Status);
        await Raw().SendAsync("PUT", $"/{bucket}?website", body: Encoding.UTF8.GetBytes(Basic));
        var got = await s3.GetBucketWebsiteAsync(bucket);
        Assert.Equal("index.html", got.WebsiteConfiguration.IndexDocumentSuffix);
        Assert.Equal("oops.html", got.WebsiteConfiguration.ErrorDocument);
        await s3.DeleteBucketWebsiteAsync(bucket);
        var gone = await Raw().SendAsync("GET", $"/{bucket}?website");
        Assert.Equal(404, gone.Status);
    }

    [Fact]
    public async Task A_redirect_value_with_a_line_break_cannot_split_the_response()
    {
        var (s3, bucket) = await OpenBucketAsync();
        var hostile = "<WebsiteConfiguration><RedirectAllRequestsTo><HostName>evil.example&#13;&#10;X-Injected: yes</HostName></RedirectAllRequestsTo></WebsiteConfiguration>";
        var put = await Raw().SendAsync("PUT", $"/{bucket}?website", body: Encoding.UTF8.GetBytes(hostile));
        Assert.Equal(400, put.Status);
        Assert.Contains("InvalidArgument", put.Text);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" });
        var override1 = await Raw().SendAsync("GET", $"/{bucket}/k?response-content-type=text%2Fplain%0d%0aX-Injected%3A%20yes");
        Assert.Equal(400, override1.Status);
        Assert.Null(override1.Header("X-Injected"));
    }
}
