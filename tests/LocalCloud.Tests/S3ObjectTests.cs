using System.Net;
using System.Security.Cryptography;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3ObjectTests : S3TestBase
{
    private async Task<string> PutAsync(AmazonS3Client s3, string bucket, string key, string body, Action<PutObjectRequest>? tweak = null)
    {
        var request = new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = body };
        tweak?.Invoke(request);
        return (await s3.PutObjectAsync(request)).ETag;
    }

    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task An_object_round_trips_with_its_metadata_and_a_default_checksum()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var put = new PutObjectRequest { BucketName = bucket, Key = "docs/hello.txt", ContentBody = "hello world", ContentType = "text/plain", ChecksumAlgorithm = ChecksumAlgorithm.CRC32 };
        put.Metadata["color"] = "blue";
        put.Headers.CacheControl = "max-age=60";
        put.Headers.ContentDisposition = "inline";
        var response = await s3.PutObjectAsync(put);
        Assert.Equal("\"" + Md5("hello world") + "\"", response.ETag);
        Assert.False(string.IsNullOrEmpty(response.ChecksumCRC32));

        var get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "docs/hello.txt", ChecksumMode = ChecksumMode.ENABLED });
        Assert.Equal("hello world", await ReadAsync(get));
        Assert.Equal("text/plain", get.Headers.ContentType);
        Assert.Equal("blue", get.Metadata["color"]);
        Assert.Equal("max-age=60", get.Headers.CacheControl);
        Assert.Equal(11, get.ContentLength);
        Assert.Equal(response.ChecksumCRC32, get.ChecksumCRC32);
        var meta = await s3.GetObjectMetadataAsync(bucket, "docs/hello.txt");
        Assert.Equal(11, meta.ContentLength);
        Assert.Equal("inline", meta.Headers.ContentDisposition);
    }

    [Fact]
    public async Task The_sdk_default_checksum_trailer_is_verified_and_stored()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "trailer body" });
        var attributes = await s3.GetObjectAttributesAsync(new GetObjectAttributesRequest { BucketName = bucket, Key = "k", ObjectAttributes = [ObjectAttributes.Checksum, ObjectAttributes.ObjectSize, ObjectAttributes.ETag, ObjectAttributes.StorageClass] });
        Assert.Equal(12, attributes.ObjectSize);
        Assert.Equal(Md5("trailer body"), attributes.ETag);
        Assert.False(string.IsNullOrEmpty(attributes.Checksum?.ChecksumCRC32));
        Assert.Equal(S3StorageClass.Standard, attributes.StorageClass);
    }

    [Theory]
    [InlineData("crc32")]
    [InlineData("crc32c")]
    [InlineData("crc64nvme")]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public async Task Every_checksum_algorithm_is_verified_from_a_header(string algorithm)
    {
        var bucket = await NewBucketAsync();
        var data = "checksummed"u8.ToArray();
        var good = algorithm switch
        {
            "sha1" => Convert.ToBase64String(SHA1.HashData(data)),
            "sha256" => Convert.ToBase64String(SHA256.HashData(data)),
            _ => ChecksumOf(algorithm, data),
        };
        var ok = await Raw().SendAsync("PUT", $"/{bucket}/k", headers: new() { ["x-amz-checksum-" + algorithm] = good }, body: data);
        Assert.Equal(200, ok.Status);
        Assert.Equal(good, ok.Header("x-amz-checksum-" + algorithm));
        var wrong = algorithm switch { "sha1" => Convert.ToBase64String(SHA1.HashData("x"u8)), "sha256" => Convert.ToBase64String(SHA256.HashData("x"u8)), _ => ChecksumOf(algorithm, "other"u8.ToArray()) };
        var bad = await Raw().SendAsync("PUT", $"/{bucket}/bad", headers: new() { ["x-amz-checksum-" + algorithm] = wrong }, body: data);
        Assert.Equal(400, bad.Status);
        Assert.Contains("BadDigest", bad.Text);
        var missing = await Raw().SendAsync("HEAD", $"/{bucket}/bad");
        Assert.Equal(404, missing.Status);
    }

    private static string ChecksumOf(string algorithm, byte[] data) => TestHashes.Crc(algorithm, data);

    [Fact]
    public async Task A_wrong_content_md5_or_sha256_stores_nothing()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var badMd5 = await Raw().SendAsync("PUT", $"/{bucket}/a", headers: new() { ["Content-MD5"] = Convert.ToBase64String(MD5.HashData("zzz"u8)) }, body: "hello"u8.ToArray());
        Assert.Contains("BadDigest", badMd5.Text);
        var invalid = await Raw().SendAsync("PUT", $"/{bucket}/b", headers: new() { ["Content-MD5"] = "not-base64!" }, body: "hello"u8.ToArray());
        Assert.Contains("InvalidDigest", invalid.Text);
        var badSha = await Raw().SendAsync("PUT", $"/{bucket}/c", body: "hello"u8.ToArray(), payloadHash: new string('0', 64));
        Assert.Contains("XAmzContentSHA256Mismatch", badSha.Text);
        var goodMd5 = await Raw().SendAsync("PUT", $"/{bucket}/d", headers: new() { ["Content-MD5"] = Convert.ToBase64String(MD5.HashData("hello"u8)) }, body: "hello"u8.ToArray());
        Assert.Equal(200, goodMd5.Status);
        var keys = (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects.Select(o => o.Key).ToList();
        Assert.Equal(["d"], keys);
    }

    [Fact]
    public async Task A_wrong_trailing_checksum_or_decoded_length_stores_nothing()
    {
        var bucket = await NewBucketAsync();
        var data = "hello"u8.ToArray();
        byte[] Body(string trailer) => Encoding.ASCII.GetBytes("5\r\nhello\r\n0\r\nx-amz-checksum-crc32:" + trailer + "\r\n\r\n");
        var good = TestHashes.Crc("crc32", data);
        Dictionary<string, string> Headers(int decoded) => new() { ["Content-Encoding"] = "aws-chunked", ["x-amz-trailer"] = "x-amz-checksum-crc32", ["x-amz-decoded-content-length"] = decoded.ToString() };
        var ok = await Raw().SendAsync("PUT", $"/{bucket}/ok", headers: Headers(5), body: Body(good), payloadHash: "STREAMING-UNSIGNED-PAYLOAD-TRAILER");
        Assert.Equal(200, ok.Status);
        var bad = await Raw().SendAsync("PUT", $"/{bucket}/bad", headers: Headers(5), body: Body("AAAAAA=="), payloadHash: "STREAMING-UNSIGNED-PAYLOAD-TRAILER");
        Assert.Contains("BadDigest", bad.Text);
        var wrongLength = await Raw().SendAsync("PUT", $"/{bucket}/short", headers: Headers(9), body: Body(good), payloadHash: "STREAMING-UNSIGNED-PAYLOAD-TRAILER");
        Assert.Contains("IncompleteBody", wrongLength.Text);
        var missingTrailer = await Raw().SendAsync("PUT", $"/{bucket}/none", headers: Headers(5), body: "5\r\nhello\r\n0\r\n\r\n"u8.ToArray(), payloadHash: "STREAMING-UNSIGNED-PAYLOAD-TRAILER");
        Assert.Equal(400, missingTrailer.Status);
        var listing = await Raw().SendAsync("GET", $"/{bucket}?list-type=2");
        Assert.Contains("<Key>ok</Key>", listing.Text);
        Assert.DoesNotContain("<Key>bad</Key>", listing.Text);
        Assert.DoesNotContain("<Key>short</Key>", listing.Text);
        Assert.DoesNotContain("<Key>none</Key>", listing.Text);
    }

    [Fact]
    public async Task Unusual_keys_survive_a_round_trip()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        string[] keys = ["with space.txt", "plus+sign", "ünïcödé/日本語.txt", "a//b", "trailing/", "percent%20literal", "emoji-😀", "semi;colon&amp=eq", "tilde~and*star"];
        foreach (var key in keys) await PutAsync(s3, bucket, key, "v:" + key);
        foreach (var key in keys) Assert.Equal("v:" + key, await ReadAsync(await s3.GetObjectAsync(bucket, key)));
        var listed = (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects.Select(o => o.Key).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(keys.Order(StringComparer.Ordinal), listed);
    }

    [Fact]
    public async Task A_key_is_decoded_exactly_once_from_the_raw_target()
    {
        var bucket = await NewBucketAsync();
        var raw = Raw();
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/a%2520b", body: "1"u8.ToArray())).Status);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/c+d", body: "2"u8.ToArray())).Status);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/e%20f", body: "3"u8.ToArray())).Status);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/g%2Fh", body: "4"u8.ToArray())).Status);
        var listing = (await raw.SendAsync("GET", $"/{bucket}?list-type=2")).Text;
        Assert.Contains("<Key>a%20b</Key>", listing);
        Assert.Contains("<Key>c+d</Key>", listing);
        Assert.Contains("<Key>e f</Key>", listing);
        Assert.Contains("<Key>g/h</Key>", listing);
        Assert.Equal("1", (await raw.SendAsync("GET", $"/{bucket}/a%2520b")).Text);
        Assert.Equal(404, (await raw.SendAsync("GET", $"/{bucket}/a%20b")).Status);
    }

    [Fact]
    public async Task Dot_segments_and_trailing_slashes_are_plain_key_text()
    {
        var bucket = await NewBucketAsync();
        var raw = Raw();
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/a/../b", body: "dots"u8.ToArray())).Status);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/dir/", body: ""u8.ToArray())).Status);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/./x", body: "dot"u8.ToArray())).Status);
        Assert.Equal("dots", (await raw.SendAsync("GET", $"/{bucket}/a/../b")).Text);
        Assert.Equal(404, (await raw.SendAsync("GET", $"/{bucket}/b")).Status);
        var listing = (await raw.SendAsync("GET", $"/{bucket}?list-type=2")).Text;
        Assert.Contains("<Key>a/../b</Key>", listing);
        Assert.Contains("<Key>dir/</Key>", listing);
        Assert.Contains("<Key>./x</Key>", listing);
        Assert.Equal(200, (await raw.SendAsync("HEAD", $"/{bucket}/dir/")).Status);
    }

    [Fact]
    public async Task A_key_never_becomes_a_file_path()
    {
        var bucket = await NewBucketAsync();
        var raw = Raw();
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/..%2F..%2Fescape.txt", body: "no"u8.ToArray())).Status);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/C%3A%5Cwindows%5Cx.txt", body: "no"u8.ToArray())).Status);
        Assert.False(File.Exists(Path.Combine(Engine.Folder, "..", "escape.txt")));
        Assert.False(File.Exists(Path.Combine(Engine.Folder, "escape.txt")));
        Assert.Equal("no", (await raw.SendAsync("GET", $"/{bucket}/..%2F..%2Fescape.txt")).Text);
    }

    [Fact]
    public async Task A_key_longer_than_1024_bytes_is_refused()
    {
        var bucket = await NewBucketAsync();
        var response = await Raw().SendAsync("PUT", $"/{bucket}/{new string('k', 1025)}", body: "x"u8.ToArray());
        Assert.Equal(400, response.Status);
        Assert.Contains("KeyTooLongError", response.Text);
        Assert.Equal(200, (await Raw().SendAsync("PUT", $"/{bucket}/{new string('k', 1024)}", body: "x"u8.ToArray())).Status);
    }

    [Fact]
    public async Task Virtual_host_requests_address_the_same_objects()
    {
        var bucket = await NewBucketAsync();
        var raw = Raw();
        var port = Engine.Engine.Port;
        Assert.Equal(200, (await raw.SendAsync("PUT", "/path%20style", body: "one"u8.ToArray(), host: $"{bucket}.s3.localhost:{port}")).Status);
        Assert.Equal("one", (await raw.SendAsync("GET", $"/{bucket}/path%20style")).Text);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/via-path", body: "two"u8.ToArray())).Status);
        Assert.Equal("two", (await raw.SendAsync("GET", "/via-path", host: $"{bucket}.s3.localhost:{port}")).Text);
        Assert.Equal("two", (await raw.SendAsync("GET", "/via-path", host: $"{bucket}.localhost:{port}")).Text);
        var listing = await raw.SendAsync("GET", "/?list-type=2", host: $"{bucket}.s3.localhost:{port}");
        Assert.Contains("<Key>via-path</Key>", listing.Text);
        Assert.Contains("<Key>path style</Key>", listing.Text);
    }

    [Fact]
    public async Task A_foreign_host_name_is_refused_for_object_requests()
    {
        var bucket = await NewBucketAsync();
        var response = await Raw().SendAsync("GET", $"/{bucket}/k", host: "evil.example.com", sign: false);
        Assert.Equal(403, response.Status);
    }

    [Fact]
    public async Task Ranges_return_slices_and_unsatisfiable_ranges_are_416()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "r", "0123456789");
        async Task<GetObjectResponse> Get(ByteRange range) => await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "r", ByteRange = range });
        Assert.Equal("234", await ReadAsync(await Get(new ByteRange(2, 4))));
        Assert.Equal("56789", await ReadAsync(await Get(new ByteRange("bytes=5-"))));
        Assert.Equal("789", await ReadAsync(await Get(new ByteRange("bytes=-3"))));
        Assert.Equal("0123456789", await ReadAsync(await Get(new ByteRange("bytes=0-99"))));
        var one = await Get(new ByteRange(2, 4));
        Assert.Equal("bytes 2-4/10", one.ContentRange);
        Assert.Equal(HttpStatusCode.PartialContent, one.HttpStatusCode);
        var unsatisfiable = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => Get(new ByteRange("bytes=20-30")));
        Assert.Equal("InvalidRange", unsatisfiable.ErrorCode);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiable.StatusCode);
        Assert.Equal(416, (await Raw().SendAsync("GET", $"/{bucket}/r", headers: new() { ["Range"] = "bytes=-0" })).Status);
        var multiple = await Raw().SendAsync("GET", $"/{bucket}/r", headers: new() { ["Range"] = "bytes=0-1,4-5" });
        Assert.Equal(200, multiple.Status);
        Assert.Equal("0123456789", multiple.Text);
        var garbage = await Raw().SendAsync("GET", $"/{bucket}/r", headers: new() { ["Range"] = "bytes=abc" });
        Assert.Equal(200, garbage.Status);
        var empty = await PutAsync(s3, bucket, "empty", "");
        Assert.Equal(416, (await Raw().SendAsync("GET", $"/{bucket}/empty", headers: new() { ["Range"] = "bytes=0-0" })).Status);
        Assert.NotNull(empty);
    }

    [Fact]
    public async Task Conditional_reads_follow_the_http_rules()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var etag = await PutAsync(s3, bucket, "c", "conditional");
        var raw = Raw();
        string Tag(string t) => t;
        Assert.Equal(200, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-Match"] = etag })).Status);
        Assert.Equal(412, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-Match"] = "\"nope\"" })).Status);
        Assert.Equal(304, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-None-Match"] = Tag(etag) })).Status);
        Assert.Equal(200, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-None-Match"] = "\"other\"" })).Status);
        var future = DateTimeOffset.UtcNow.AddHours(1).ToString("R");
        var past = DateTimeOffset.UtcNow.AddHours(-1).ToString("R");
        Assert.Equal(304, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-Modified-Since"] = future })).Status);
        Assert.Equal(200, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-Modified-Since"] = past })).Status);
        Assert.Equal(412, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-Unmodified-Since"] = past })).Status);
        Assert.Equal(200, (await raw.SendAsync("GET", $"/{bucket}/c", headers: new() { ["If-Unmodified-Since"] = future })).Status);
        Assert.Equal(304, (await raw.SendAsync("HEAD", $"/{bucket}/c", headers: new() { ["If-None-Match"] = etag })).Status);
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "c", EtagToNotMatch = etag }));
        Assert.Equal(HttpStatusCode.NotModified, error.StatusCode);
    }

    [Fact]
    public async Task Conditional_writes_protect_existing_objects()
    {
        var bucket = await NewBucketAsync();
        var raw = Raw();
        var first = await raw.SendAsync("PUT", $"/{bucket}/w", headers: new() { ["If-None-Match"] = "*" }, body: "one"u8.ToArray());
        Assert.Equal(200, first.Status);
        var again = await raw.SendAsync("PUT", $"/{bucket}/w", headers: new() { ["If-None-Match"] = "*" }, body: "two"u8.ToArray());
        Assert.Equal(412, again.Status);
        Assert.Contains("PreconditionFailed", again.Text);
        Assert.Equal("one", (await raw.SendAsync("GET", $"/{bucket}/w")).Text);
        var etag = first.Header("ETag")!;
        Assert.Equal(412, (await raw.SendAsync("PUT", $"/{bucket}/w", headers: new() { ["If-Match"] = "\"deadbeef\"" }, body: "three"u8.ToArray())).Status);
        Assert.Equal(200, (await raw.SendAsync("PUT", $"/{bucket}/w", headers: new() { ["If-Match"] = etag }, body: "four"u8.ToArray())).Status);
        Assert.Equal("four", (await raw.SendAsync("GET", $"/{bucket}/w")).Text);
        Assert.Equal(404, (await raw.SendAsync("PUT", $"/{bucket}/absent", headers: new() { ["If-Match"] = etag }, body: "x"u8.ToArray())).Status);
        Assert.Equal(501, (await raw.SendAsync("PUT", $"/{bucket}/w", headers: new() { ["If-None-Match"] = "\"x\"" }, body: "x"u8.ToArray())).Status);
    }

    [Fact]
    public async Task Parallel_conditional_creates_let_exactly_one_win()
    {
        var bucket = await NewBucketAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Raw().SendAsync("PUT", $"/{bucket}/race", headers: new() { ["If-None-Match"] = "*" }, body: Encoding.UTF8.GetBytes("writer" + i))));
        Assert.Single(results, r => r.Status == 200);
        Assert.Equal(11, results.Count(r => r.Status == 412));
        var winner = results.Select((r, i) => (r, i)).Single(p => p.r.Status == 200).i;
        Assert.Equal("writer" + winner, (await Raw().SendAsync("GET", $"/{bucket}/race")).Text);
    }

    [Fact]
    public async Task Parallel_puts_to_one_key_leave_one_complete_value()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var bodies = Enumerable.Range(0, 16).Select(i => new string((char)('a' + i), 5000)).ToList();
        await Task.WhenAll(bodies.Select(b => PutAsync(s3, bucket, "same", b)));
        var value = await ReadAsync(await s3.GetObjectAsync(bucket, "same"));
        Assert.Contains(value, bodies);
        Assert.Single((await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects);
    }

    [Fact]
    public async Task Delete_removes_objects_and_is_quiet_about_missing_keys()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "one", "1");
        await PutAsync(s3, bucket, "two", "2");
        await PutAsync(s3, bucket, "three", "3");
        Assert.Equal(HttpStatusCode.NoContent, (await s3.DeleteObjectAsync(bucket, "one")).HttpStatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await s3.DeleteObjectAsync(bucket, "never-existed")).HttpStatusCode);
        var multi = await s3.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = bucket, Objects = [new KeyVersion { Key = "two" }, new KeyVersion { Key = "ghost" }] });
        Assert.Equal(2, multi.DeletedObjects.Count);
        Assert.Equal(["three"], (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects.Select(o => o.Key));
        var quiet = await s3.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = bucket, Quiet = true, Objects = [new KeyVersion { Key = "three" }] });
        Assert.True(quiet.DeletedObjects is null or { Count: 0 });
        var tooMany = await Raw().SendAsync("POST", $"/{bucket}?delete", body: Encoding.UTF8.GetBytes("<Delete>" + string.Concat(Enumerable.Range(0, 1001).Select(i => $"<Object><Key>k{i}</Key></Object>")) + "</Delete>"));
        Assert.Contains("MalformedXML", tooMany.Text);
    }

    [Fact]
    public async Task Copy_can_keep_or_replace_metadata_and_tags()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "src", "copy me", r => { r.ContentType = "text/plain"; r.Metadata["a"] = "1"; r.TagSet = [new Tag { Key = "t", Value = "v" }]; });
        var kept = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "kept" });
        Assert.Equal("\"" + Md5("copy me") + "\"", kept.ETag);
        var keptGet = await s3.GetObjectAsync(bucket, "kept");
        Assert.Equal("1", keptGet.Metadata["a"]);
        Assert.Equal("text/plain", keptGet.Headers.ContentType);
        Assert.Equal("v", (await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "kept" })).Tagging.Single().Value);

        var replace = new CopyObjectRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "replaced", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "text/html", TaggingDirective = TaggingDirective.REPLACE, TagSet = [new Tag { Key = "n", Value = "w" }] };
        replace.Metadata["b"] = "2";
        await s3.CopyObjectAsync(replace);
        var replaced = await s3.GetObjectAsync(bucket, "replaced");
        Assert.Equal("text/html", replaced.Headers.ContentType);
        Assert.Equal("2", replaced.Metadata["b"]);
        Assert.Null(replaced.Metadata["a"]);
        Assert.Equal("n", (await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "replaced" })).Tagging.Single().Key);
    }

    [Fact]
    public async Task Copy_to_itself_needs_a_change_and_honours_preconditions()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var etag = await PutAsync(s3, bucket, "self", "same");
        var illegal = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "self", DestinationBucket = bucket, DestinationKey = "self" }));
        Assert.Equal("InvalidRequest", illegal.ErrorCode);
        await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "self", DestinationBucket = bucket, DestinationKey = "self", MetadataDirective = S3MetadataDirective.REPLACE, ContentType = "x/y" });
        Assert.Equal("x/y", (await s3.GetObjectMetadataAsync(bucket, "self")).Headers.ContentType);
        var precondition = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "self", DestinationBucket = bucket, DestinationKey = "copy", ETagToMatch = "\"nope\"" }));
        Assert.Equal(HttpStatusCode.PreconditionFailed, precondition.StatusCode);
        var none = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "self", DestinationBucket = bucket, DestinationKey = "copy", ETagToNotMatch = etag }));
        Assert.Equal(HttpStatusCode.PreconditionFailed, none.StatusCode);
        var missing = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "ghost", DestinationBucket = bucket, DestinationKey = "copy" }));
        Assert.Equal("NoSuchKey", missing.ErrorCode);
    }

    [Fact]
    public async Task Copy_checks_the_source_and_the_destination()
    {
        var s3 = S3();
        var source = await NewBucketAsync(s3);
        var target = await NewBucketAsync(s3);
        await PutAsync(s3, source, "obj", "secret");
        var onlyTarget = await UserAsync("writer", Allow("s3:PutObject", $"arn:aws:s3:::{target}/*"));
        var denied = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => S3(onlyTarget).CopyObjectAsync(new CopyObjectRequest { SourceBucket = source, SourceKey = "obj", DestinationBucket = target, DestinationKey = "x" }));
        Assert.Equal("AccessDenied", denied.ErrorCode);
        var both = await UserAsync("mover", Allow("s3:PutObject,s3:GetObject", "arn:aws:s3:::*/*"));
        await S3(both).CopyObjectAsync(new CopyObjectRequest { SourceBucket = source, SourceKey = "obj", DestinationBucket = target, DestinationKey = "x" });
        Assert.Equal("secret", await ReadAsync(await s3.GetObjectAsync(target, "x")));
    }

    [Fact]
    public async Task A_missing_object_is_403_without_list_permission_and_404_with_it()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var reader = await UserAsync("reader", Allow("s3:GetObject", $"arn:aws:s3:::{bucket}/*"));
        var blind = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => S3(reader).GetObjectAsync(bucket, "ghost"));
        Assert.Equal(HttpStatusCode.Forbidden, blind.StatusCode);
        Assert.Equal("AccessDenied", blind.ErrorCode);
        var lister = await UserAsync("lister", AllowMany("s3:GetObject,s3:ListBucket", $"arn:aws:s3:::{bucket}", $"arn:aws:s3:::{bucket}/*"));
        var seen = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => S3(lister).GetObjectAsync(bucket, "ghost"));
        Assert.Equal(HttpStatusCode.NotFound, seen.StatusCode);
        Assert.Equal("NoSuchKey", seen.ErrorCode);
        var head = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => S3(reader).GetObjectMetadataAsync(bucket, "ghost"));
        Assert.Equal(HttpStatusCode.Forbidden, head.StatusCode);
    }

    [Fact]
    public async Task A_user_without_a_policy_cannot_use_buckets_at_all()
    {
        var bucket = await NewBucketAsync();
        var nobody = await UserAsync("nobody");
        var s3 = S3(nobody);
        foreach (var call in new Func<Task>[]
        {
            () => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x" }),
            () => s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }),
            () => s3.ListBucketsAsync(),
            () => s3.PutBucketAsync(NewName()),
        })
        {
            var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(call);
            Assert.Equal("AccessDenied", error.ErrorCode);
        }
    }

    [Fact]
    public async Task Storage_class_and_website_redirect_are_recorded_and_archive_classes_are_not_readable()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "ia", "x", r => { r.StorageClass = S3StorageClass.StandardInfrequentAccess; r.WebsiteRedirectLocation = "/elsewhere"; });
        var meta = await s3.GetObjectMetadataAsync(bucket, "ia");
        Assert.Equal(S3StorageClass.StandardInfrequentAccess, meta.StorageClass);
        Assert.Equal("/elsewhere", meta.WebsiteRedirectLocation);
        Assert.Equal(S3StorageClass.StandardInfrequentAccess, (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects.Single().StorageClass);
        await PutAsync(s3, bucket, "cold", "x", r => r.StorageClass = S3StorageClass.DeepArchive);
        var cold = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(bucket, "cold"));
        Assert.Equal("InvalidObjectState", cold.ErrorCode);
        var bad = await Raw().SendAsync("PUT", $"/{bucket}/bad", headers: new() { ["x-amz-storage-class"] = "NOT_A_CLASS" }, body: "x"u8.ToArray());
        Assert.Contains("InvalidArgument", bad.Text);
    }

    [Fact]
    public async Task Metadata_over_the_limit_is_refused_and_tags_are_validated()
    {
        var bucket = await NewBucketAsync();
        var big = await Raw().SendAsync("PUT", $"/{bucket}/m", headers: new() { ["x-amz-meta-big"] = new string('v', 2100) }, body: "x"u8.ToArray());
        Assert.Contains("MetadataTooLarge", big.Text);
        var tags = string.Join("&", Enumerable.Range(0, 11).Select(i => $"k{i}=v"));
        var many = await Raw().SendAsync("PUT", $"/{bucket}/t", headers: new() { ["x-amz-tagging"] = tags }, body: "x"u8.ToArray());
        Assert.Equal(400, many.Status);
        var fine = await Raw().SendAsync("PUT", $"/{bucket}/t", headers: new() { ["x-amz-tagging"] = "a=1&b=two%20words" }, body: "x"u8.ToArray());
        Assert.Equal(200, fine.Status);
    }

    [Fact]
    public async Task Response_overrides_work_when_signed_and_a_head_matches_a_get()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "o", "override");
        var get = await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "o", ResponseHeaderOverrides = new ResponseHeaderOverrides { ContentType = "text/csv", ContentDisposition = "attachment; filename=a.csv" } });
        Assert.Equal("text/csv", get.Headers.ContentType);
        Assert.Equal("attachment; filename=a.csv", get.Headers.ContentDisposition);
        var head = await Raw().SendAsync("HEAD", $"/{bucket}/o");
        Assert.Equal("8", head.Header("Content-Length"));
        Assert.Equal("bytes", head.Header("Accept-Ranges"));
        Assert.Empty(head.Body);
    }

    [Fact]
    public async Task Object_attributes_report_requested_fields_only()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "k", "12345");
        var response = await Raw().SendAsync("GET", $"/{bucket}/k?attributes", headers: new() { ["x-amz-object-attributes"] = "ObjectSize,StorageClass" });
        Assert.Contains("<ObjectSize>5</ObjectSize>", response.Text);
        Assert.DoesNotContain("<ETag>", response.Text);
        var bad = await Raw().SendAsync("GET", $"/{bucket}/k?attributes", headers: new() { ["x-amz-object-attributes"] = "Bogus" });
        Assert.Equal(400, bad.Status);
        var missingHeader = await Raw().SendAsync("GET", $"/{bucket}/k?attributes");
        Assert.Equal(400, missingHeader.Status);
    }

    [Fact]
    public async Task An_upload_cut_off_in_the_middle_leaves_no_object_and_no_stray_file()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Raw().SendTruncatedAsync("PUT", $"/{bucket}/killed", 100_000, new byte[10_000]);
        await Task.Delay(200);
        Assert.True((await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects is null or { Count: 0 });
        var incoming = Path.Combine(Engine.Folder, "s3", "blobs", "incoming");
        Assert.Empty(Directory.EnumerateFiles(incoming));
        await PutAsync(s3, bucket, "after", "still works");
        Assert.Equal("still works", await ReadAsync(await s3.GetObjectAsync(bucket, "after")));
    }

    [Fact]
    public async Task A_large_upload_streams_to_the_store_and_reads_back_intact()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var data = RandomNumberGenerator.GetBytes(12 * 1024 * 1024);
        using var stream = new MemoryStream(data);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "big", InputStream = stream });
        using var get = await s3.GetObjectAsync(bucket, "big");
        var copy = new MemoryStream();
        await get.ResponseStream.CopyToAsync(copy);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(copy.ToArray()));
    }

    [Fact]
    public async Task Objects_survive_a_restart()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "durable", "still here", r => r.Metadata["m"] = "kept");
        await Engine.RestartAsync();
        var after = S3();
        var get = await after.GetObjectAsync(bucket, "durable");
        Assert.Equal("still here", await ReadAsync(get));
        Assert.Equal("kept", get.Metadata["m"]);
        Assert.Contains((await after.ListBucketsAsync()).Buckets, b => b.BucketName == bucket);
    }

    [Fact]
    public async Task Other_services_can_read_objects_through_the_shared_interface()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "code.zip", "payload");
        var shared = Engine.Engine.Services.Shared<LocalCloud.Core.IS3Objects>()!;
        Assert.Equal("payload", Encoding.UTF8.GetString((await shared.ReadAsync("000000000000", bucket, "code.zip", null))!));
        Assert.Null(await shared.ReadAsync("000000000000", bucket, "ghost", null));
        Assert.Null(await shared.ReadAsync("111111111111", bucket, "code.zip", null));
        var tooLarge = await Assert.ThrowsAnyAsync<LocalCloud.Core.AwsException>(() => shared.ReadAsync("000000000000", bucket, "code.zip", null, default, 3));
        Assert.Equal("EntityTooLarge", tooLarge.Code);
    }
}
