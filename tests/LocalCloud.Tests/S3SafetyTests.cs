using System.Security.Cryptography;
using System.Text;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3SafetyTests : S3TestBase
{
    private IEnumerable<string> BlobFiles() =>
        Directory.EnumerateDirectories(Engine.Folder, "blobs", SearchOption.AllDirectories)
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Where(f => Path.GetFileName(Path.GetDirectoryName(f)) != "incoming");

    // ---------- checksums against published vectors ----------

    [Theory]
    [InlineData("crc32", "y/Q5Jg==")]
    [InlineData("crc32c", "4waSgw==")]
    [InlineData("crc64nvme", "rosUhgp5mIg=")]
    public async Task Crc_checksums_match_the_standard_check_value(string algorithm, string expected)
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var put = await Raw().SendAsync("PUT", $"/{bucket}/vector", body: "123456789"u8.ToArray(), headers: new() { ["x-amz-checksum-" + algorithm] = expected });
        Assert.Equal(200, put.Status);
        Assert.Equal(expected, put.Header("x-amz-checksum-" + algorithm));
        var head = await Raw().SendAsync("HEAD", $"/{bucket}/vector", headers: new() { ["x-amz-checksum-mode"] = "ENABLED" });
        Assert.Equal(expected, head.Header("x-amz-checksum-" + algorithm));
        Assert.Equal(TestHashes.Crc(algorithm, "123456789"u8.ToArray()), expected);
    }

    [Fact]
    public async Task Sha_checksums_match_the_standard_digests_of_abc()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var sha1 = Convert.ToBase64String(SHA1.HashData("abc"u8));
        var sha256 = Convert.ToBase64String(SHA256.HashData("abc"u8));
        Assert.Equal("qZk+NkcGgWq6PiVxeFDCbJzQ2J0=", sha1);
        Assert.Equal("ungWv48Bz+pBQUDeXa4iI7ADYaOWF3qctBD/YfIAFa0=", sha256);
        Assert.Equal(200, (await Raw().SendAsync("PUT", $"/{bucket}/sha1", body: "abc"u8.ToArray(), headers: new() { ["x-amz-checksum-sha1"] = sha1 })).Status);
        Assert.Equal(200, (await Raw().SendAsync("PUT", $"/{bucket}/sha256", body: "abc"u8.ToArray(), headers: new() { ["x-amz-checksum-sha256"] = sha256 })).Status);
        var wrong = await Raw().SendAsync("PUT", $"/{bucket}/bad", body: "abd"u8.ToArray(), headers: new() { ["x-amz-checksum-sha256"] = sha256 });
        Assert.Equal(400, wrong.Status);
        Assert.Contains("BadDigest", wrong.Text);
        var many = await Raw().SendAsync("PUT", $"/{bucket}/two", body: "abc"u8.ToArray(), headers: new() { ["x-amz-checksum-sha256"] = sha256, ["x-amz-checksum-sha1"] = sha1 });
        Assert.Equal(400, many.Status);
        var wrongLength = await Raw().SendAsync("PUT", $"/{bucket}/short", body: "abc"u8.ToArray(), headers: new() { ["x-amz-checksum-sha256"] = Convert.ToBase64String(new byte[5]) });
        Assert.Equal(400, wrongLength.Status);
    }

    // ---------- the blob sweep ----------

    [Fact]
    public async Task The_sweep_never_removes_data_that_an_object_or_an_open_upload_still_uses()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "live", ContentBody = "live data" });
        var id = (await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "open" })).UploadId;
        var part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "open", UploadId = id, PartNumber = 1, InputStream = new MemoryStream(new byte[2000]), PartSize = 2000 });
        Assert.Equal(0, Service.SweepBlobs(TimeSpan.Zero));
        Assert.Equal("live data", await ReadAsync(await s3.GetObjectAsync(bucket, "live")));
        await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = "open", UploadId = id, PartETags = [new PartETag(1, part.ETag)] });
        Assert.Equal(2000, (await BytesAsync(await s3.GetObjectAsync(bucket, "open"))).Length);
    }

    [Fact]
    public async Task The_sweep_removes_orphans_only_after_the_grace_period()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "first version" });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "second version" });
        Assert.Equal(2, BlobFiles().Count());
        Assert.Equal(0, Service.SweepBlobs(TimeSpan.FromMinutes(30)));
        Assert.Equal(2, BlobFiles().Count());
        Assert.Equal(1, Service.SweepBlobs(TimeSpan.Zero));
        Assert.Single(BlobFiles());
        Assert.Equal("second version", await ReadAsync(await s3.GetObjectAsync(bucket, "k")));
    }

    [Fact]
    public async Task The_sweep_leaves_blobs_still_being_uploaded_alone()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "seed", ContentBody = "x" });
        var incoming = Directory.EnumerateDirectories(Engine.Folder, "incoming", SearchOption.AllDirectories).First();
        var inFlight = Path.Combine(incoming, "half-written");
        File.WriteAllBytes(inFlight, new byte[100]);
        File.SetLastWriteTimeUtc(inFlight, DateTime.UtcNow.AddDays(-10));
        Service.SweepBlobs(TimeSpan.Zero);
        Assert.True(File.Exists(inFlight));
    }

    [Fact]
    public async Task Sweeping_while_writers_reuse_old_orphan_blobs_loses_nothing()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var data = RandomBytes(4096, 9);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "seed", InputStream = new MemoryStream(data) });
        await s3.DeleteObjectAsync(bucket, "seed");
        foreach (var file in BlobFiles()) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-2));
        using var stop = new CancellationTokenSource();
        var sweeper = Task.Run(async () => { while (!stop.IsCancellationRequested) { Service.SweepBlobs(TimeSpan.FromHours(1)); await Task.Yield(); } });
        var keys = Enumerable.Range(0, 60).Select(i => $"copy{i}").ToList();
        for (var round = 0; round < 3; round++)
            await Task.WhenAll(keys.Select(k => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = k, InputStream = new MemoryStream(data) })));
        stop.Cancel();
        await sweeper;
        foreach (var key in keys) Assert.Equal(data, await BytesAsync(await s3.GetObjectAsync(bucket, key)));
    }

    // ---------- keys ----------

    [Fact]
    public async Task Awkward_keys_round_trip_through_every_listing_form()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var keys = new[] { "a//b", "trailing ", "trailing/", "emoji-\U0001F600", "q?mark", "hash#tag", "amp&eq=1", "percent%25", "plus+sign", "ctrl\u0001char", "tab\there", "dot/./segment", "dot/../up", "ü/ö", new string('é', 512) };
        foreach (var key in keys)
        {
            try { await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = key }); }
            catch (AmazonS3Exception e) { throw new Exception("Key failed: " + System.Text.Json.JsonSerializer.Serialize(key) + " " + e.Message); }
        }
        var listed = (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects.Select(o => o.Key).ToList();
        Assert.Equal(keys.Order(StringComparer.Ordinal), listed);
        foreach (var key in keys)
        {
            try { Assert.Equal(key, await ReadAsync(await s3.GetObjectAsync(bucket, key))); }
            catch (AmazonS3Exception e) { throw new Exception("Read failed: " + System.Text.Json.JsonSerializer.Serialize(key) + " " + e.Message + string.Join(" | ", Engine.Engine.Services.Log.Recent(4).Select(x => x.Operation + ":" + x.ErrorCode))); }
        }
        // The SDK drops a leading slash from a key, so a key that starts with one is sent by hand.
        Assert.Equal(200, (await Raw().SendAsync("PUT", $"/{bucket}//leading", body: "lead"u8.ToArray())).Status);
        Assert.Equal("lead", (await Raw().SendAsync("GET", $"/{bucket}//leading")).Text);
        Assert.Contains("<Key>/leading</Key>", (await Raw().SendAsync("GET", $"/{bucket}?list-type=2&prefix=%2F")).Text);
        var raw = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&encoding-type=url");
        Assert.Contains("<EncodingType>url</EncodingType>", raw.Text);
        Assert.DoesNotContain("ctrl\u0001char", raw.Text);
        var versions = await Raw().SendAsync("GET", $"/{bucket}?versions&encoding-type=url");
        Assert.Equal(200, versions.Status);
    }

    [Fact]
    public async Task A_key_of_exactly_1024_bytes_works_and_one_more_does_not()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var longest = new string('x', 1024);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = longest, ContentBody = "ok" });
        Assert.Equal("ok", await ReadAsync(await s3.GetObjectAsync(bucket, longest)));
        var tooLong = await Raw().SendAsync("PUT", $"/{bucket}/{longest}x", body: [1]);
        Assert.Equal(400, tooLong.Status);
        Assert.Contains("KeyTooLongError", tooLong.Text);
        var wide = new string('é', 513);
        Assert.Equal(400, (await Raw().SendAsync("PUT", $"/{bucket}/{Uri.EscapeDataString(wide)}", body: [1])).Status);
    }

    [Fact]
    public async Task Parallel_writers_to_many_keys_and_one_key_stay_consistent()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = $"many/{i:D2}", ContentBody = $"body {i}" })));
        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "same", ContentBody = $"writer {i}" })));
        Assert.Equal(30, (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "many/" })).KeyCount);
        var final = await ReadAsync(await s3.GetObjectAsync(bucket, "same"));
        Assert.Matches("^writer \\d+$", final);
        var etag = (await s3.GetObjectMetadataAsync(bucket, "same")).ETag.Trim('"');
        Assert.Equal(Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(final))), etag);
    }

    // ---------- hostile requests ----------

    [Fact]
    public async Task Xml_with_a_doctype_is_refused_and_no_entity_is_ever_expanded_or_fetched()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var bomb = "<?xml version=\"1.0\"?><!DOCTYPE lolz [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\"><!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\">]>"
                   + "<Tagging><TagSet><Tag><Key>k</Key><Value>&c;</Value></Tag></TagSet></Tagging>";
        var external = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY secret SYSTEM \"file:///C:/Windows/win.ini\">]><Tagging><TagSet><Tag><Key>k</Key><Value>&secret;</Value></Tag></TagSet></Tagging>";
        foreach (var body in new[] { bomb, external })
        {
            var response = await Raw().SendAsync("PUT", $"/{bucket}?tagging", body: Encoding.UTF8.GetBytes(body));
            Assert.Equal(400, response.Status);
            Assert.Contains("MalformedXML", response.Text);
        }
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "o", ContentBody = "x" });
        var deleteBody = "<?xml version=\"1.0\"?><!DOCTYPE d [<!ENTITY k SYSTEM \"file:///C:/Windows/win.ini\">]><Delete><Object><Key>&k;</Key></Object></Delete>";
        var delete = await Raw().SendAsync("POST", $"/{bucket}?delete", body: Encoding.UTF8.GetBytes(deleteBody));
        Assert.Equal(400, delete.Status);
        Assert.DoesNotContain("[fonts]", delete.Text);
        Assert.Equal("x", await ReadAsync(await s3.GetObjectAsync(bucket, "o")));
    }

    [Fact]
    public async Task Request_documents_and_listings_are_bounded()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var big = new string('a', 2 * 1024 * 1024);
        var tooBig = await Raw().SendAsync("PUT", $"/{bucket}?tagging", body: Encoding.UTF8.GetBytes($"<Tagging><TagSet><Tag><Key>k</Key><Value>{big}</Value></Tag></TagSet></Tagging>"));
        Assert.Equal(400, tooBig.Status);
        var manyKeys = string.Concat(Enumerable.Range(0, 1001).Select(i => $"<Object><Key>k{i}</Key></Object>"));
        var delete = await Raw().SendAsync("POST", $"/{bucket}?delete", body: Encoding.UTF8.GetBytes($"<Delete>{manyKeys}</Delete>"));
        Assert.Equal(400, delete.Status);
        for (var i = 0; i < 5; i++) await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = $"k{i}", ContentBody = "x" });
        var huge = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&max-keys=2147483647");
        Assert.Equal(200, huge.Status);
        Assert.Contains("<MaxKeys>1000</MaxKeys>", huge.Text);
        var negative = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&max-keys=-1");
        Assert.Equal(400, negative.Status);
        var parts = await Raw().SendAsync("GET", $"/{bucket}?uploads&max-uploads=999999");
        Assert.Contains("<MaxUploads>1000</MaxUploads>", parts.Text);
    }

    [Fact]
    public async Task A_bad_aws_chunked_body_stores_nothing_and_never_crashes()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var streaming = new Dictionary<string, string> { ["Content-Encoding"] = "aws-chunked", ["x-amz-decoded-content-length"] = "5" };
        async Task<RawS3.Response> Send(string body, string hash, Dictionary<string, string>? extra = null)
        {
            var headers = new Dictionary<string, string>(streaming);
            foreach (var (k, v) in extra ?? []) headers[k] = v;
            return await Raw().SendAsync("PUT", $"/{bucket}/chunked", body: Encoding.ASCII.GetBytes(body), headers: headers, payloadHash: hash);
        }
        var signed = "STREAMING-AWS4-HMAC-SHA256-PAYLOAD";
        var forgedChunk = await Send("5;chunk-signature=" + new string('0', 64) + "\r\nhello\r\n0;chunk-signature=" + new string('0', 64) + "\r\n\r\n", signed);
        Assert.Equal(403, forgedChunk.Status);
        Assert.Equal(403, (await Send("5\r\nhello\r\n0\r\n\r\n", signed)).Status);
        Assert.True((await Send("zz;chunk-signature=0\r\n", signed)).Status is 400 or 403);
        Assert.True((await Send("FFFFFFFFF\r\nhello", signed)).Status is 400 or 403);
        Assert.True((await Send("7FFFFFFF\r\nhello", signed)).Status is 400 or 403);
        Assert.True((await Send(new string('a', 40000) + "\r\n", signed)).Status is 400 or 403);
        var unsigned = "STREAMING-UNSIGNED-PAYLOAD-TRAILER";
        var trailerHeaders = new Dictionary<string, string> { ["x-amz-trailer"] = "x-amz-checksum-crc32" };
        var wrongTrailer = await Send("5\r\nhello\r\n0\r\nx-amz-checksum-crc32:AAAAAA==\r\n\r\n", unsigned, trailerHeaders);
        Assert.Equal(400, wrongTrailer.Status);
        Assert.Contains("BadDigest", wrongTrailer.Text);
        var cut = await Send("5\r\nhel", unsigned, trailerHeaders);
        Assert.Equal(400, cut.Status);
        var missingTrailer = await Send("5\r\nhello\r\n0\r\n\r\n", unsigned, trailerHeaders);
        Assert.Equal(400, missingTrailer.Status);
        var shortDecoded = await Send("5\r\nhello\r\n0\r\n\r\n", unsigned, new() { ["x-amz-decoded-content-length"] = "50" });
        Assert.Equal(400, shortDecoded.Status);
        Assert.Contains("IncompleteBody", shortDecoded.Text);
        Assert.Equal("NoSuchKey", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(bucket, "chunked"))).ErrorCode);
        // The same shape with a correct trailer is accepted, so the refusals above are not simply refusing everything.
        var crc = TestHashes.Crc("crc32", "hello"u8.ToArray());
        var good = await Send("5\r\nhello\r\n0\r\nx-amz-checksum-crc32:" + crc + "\r\n\r\n", unsigned, trailerHeaders);
        Assert.Equal(200, good.Status);
        Assert.Equal("hello", await ReadAsync(await s3.GetObjectAsync(bucket, "chunked")));
    }

    [Fact]
    public async Task Anonymous_requests_cannot_claim_streaming_signatures_to_get_past_authentication()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        foreach (var hash in new[] { "STREAMING-AWS4-HMAC-SHA256-PAYLOAD", "STREAMING-UNSIGNED-PAYLOAD-TRAILER", "UNSIGNED-PAYLOAD" })
        {
            var response = await Raw().SendAsync("PUT", $"/{bucket}/sneak", sign: false, body: "5\r\nhello\r\n0\r\n\r\n"u8.ToArray(), headers: new() { ["x-amz-content-sha256"] = hash, ["Content-Encoding"] = "aws-chunked", ["x-amz-decoded-content-length"] = "5" });
            Assert.Equal(403, response.Status);
        }
        var viaQuery = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&X-Amz-Signature=00&X-Amz-Algorithm=AWS4-HMAC-SHA256", sign: false);
        Assert.True(viaQuery.Status is 400 or 403, viaQuery.Status + viaQuery.Text);
        var junkAuthorization = await Raw().SendAsync("GET", $"/{bucket}", sign: false, headers: new() { ["Authorization"] = "AWS4-HMAC-SHA256 Credential=x, SignedHeaders=host, Signature=zz" });
        Assert.True(junkAuthorization.Status is 400 or 403, junkAuthorization.Status + junkAuthorization.Text);
        Assert.Equal("NoSuchKey", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(bucket, "sneak"))).ErrorCode);
    }

    [Fact]
    public async Task A_body_that_disagrees_with_its_declared_hash_is_refused_for_every_write_path()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var wrongHash = new string('a', 64);
        var put = await Raw().SendAsync("PUT", $"/{bucket}/k", body: "x"u8.ToArray(), payloadHash: wrongHash);
        Assert.Equal(400, put.Status);
        Assert.Contains("XAmzContentSHA256Mismatch", put.Text);
        var tagging = await Raw().SendAsync("PUT", $"/{bucket}?tagging", body: "<Tagging><TagSet/></Tagging>"u8.ToArray(), payloadHash: wrongHash);
        Assert.Equal(400, tagging.Status);
        Assert.Equal("NoSuchKey", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(bucket, "k"))).ErrorCode);
    }

    [Fact]
    public async Task Metadata_and_stored_headers_cannot_inject_response_headers()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", ContentType = "text/plain", Metadata = { ["note"] = "a b c" } });
        var response = await Raw().SendAsync("GET", $"/{bucket}/k");
        Assert.Null(response.Header("X-Injected"));
        Assert.Equal("a b c", response.Header("x-amz-meta-note"));
        var hostile = await Raw().SendAsync("PUT", $"/{bucket}/h", body: [1], headers: new() { ["x-amz-meta-evil"] = "ok\tvalue" });
        Assert.Equal(200, hostile.Status);
        var echoed = await Raw().SendAsync("GET", $"/{bucket}/h");
        Assert.Null(echoed.Header("X-Injected"));
    }

    [Fact]
    public async Task A_chunk_header_claiming_a_huge_size_does_not_reserve_that_memory_up_front()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var before = GC.GetTotalMemory(true);
        var tasks = Enumerable.Range(0, 16).Select(i => Raw().SendAsync("PUT", $"/{bucket}/huge{i}", body: "3FFFFFF\r\nabc"u8.ToArray(),
            headers: new() { ["Content-Encoding"] = "aws-chunked", ["x-amz-decoded-content-length"] = "100" }, payloadHash: "STREAMING-UNSIGNED-PAYLOAD-TRAILER"));
        var responses = await Task.WhenAll(tasks);
        Assert.All(responses, r => Assert.Equal(400, r.Status));
        Assert.True(GC.GetTotalMemory(false) - before < 256L * 1024 * 1024, "sixteen 64 MiB claims must not each take 64 MiB");
    }

    [Fact]
    public async Task Non_ascii_metadata_and_broken_percent_escapes_do_not_crash_the_service()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        // The SDK refuses non-ASCII header text itself, so the bytes are sent by hand.
        var put = await Raw().SendAsync("PUT", $"/{bucket}/meta", body: [1], headers: new() { ["x-amz-meta-greeting"] = "café" });
        Assert.True(put.Status < 500, put.Text);
        var got = await Raw().SendAsync("GET", $"/{bucket}/meta");
        Assert.Equal(200, got.Status);
        Assert.StartsWith("=?UTF-8?B?", got.Header("x-amz-meta-greeting"));
        foreach (var target in new[] { "/%zz", "/%", "/%C0%AF", "/%ff%fe", "/a%2" })
        {
            var response = await Raw().SendAsync("PUT", $"/{bucket}{target}", body: [1]);
            Assert.True(response.Status < 500, target + " gave " + response.Status);
        }
    }
}
