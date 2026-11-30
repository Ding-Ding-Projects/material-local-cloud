using System.Security.Cryptography;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3MultipartTests : S3TestBase
{
    private const int Five = 5 * 1024 * 1024;

    private static readonly byte[] PartA = RandomBytes(Five, 1);
    private static readonly byte[] PartB = RandomBytes(Five, 2);

    private async Task<(AmazonS3Client S3, string Bucket, string UploadId)> StartAsync(string key = "obj", Action<InitiateMultipartUploadRequest>? tweak = null)
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var request = new InitiateMultipartUploadRequest { BucketName = bucket, Key = key };
        tweak?.Invoke(request);
        return (s3, bucket, (await s3.InitiateMultipartUploadAsync(request)).UploadId);
    }

    private static Task<UploadPartResponse> PartAsync(AmazonS3Client s3, string bucket, string key, string id, int number, byte[] data, Action<UploadPartRequest>? tweak = null)
    {
        var request = new UploadPartRequest { BucketName = bucket, Key = key, UploadId = id, PartNumber = number, InputStream = new MemoryStream(data), PartSize = data.Length };
        tweak?.Invoke(request);
        return s3.UploadPartAsync(request);
    }

    private static Task<CompleteMultipartUploadResponse> CompleteAsync(AmazonS3Client s3, string bucket, string key, string id, params PartETag[] parts) =>
        s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = key, UploadId = id, PartETags = [.. parts] });

    private static string Md5Hex(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    [Fact]
    public async Task Parts_join_into_one_object_with_the_published_etag()
    {
        var (s3, bucket, id) = await StartAsync();
        var a = await PartAsync(s3, bucket, "obj", id, 1, PartA);
        var b = await PartAsync(s3, bucket, "obj", id, 2, PartB[..1234]);
        Assert.Equal("\"" + Md5Hex(PartA) + "\"", a.ETag);
        var done = await CompleteAsync(s3, bucket, "obj", id, new PartETag(1, a.ETag), new PartETag(2, b.ETag));
        var expected = Md5Hex(MD5.HashData(PartA).Concat(MD5.HashData(PartB[..1234])).ToArray()) + "-2";
        Assert.Equal("\"" + expected + "\"", done.ETag);
        var got = await s3.GetObjectAsync(bucket, "obj");
        Assert.Equal("\"" + expected + "\"", got.ETag);
        Assert.Equal(PartA.Concat(PartB[..1234]).ToArray(), await BytesAsync(got));
        Assert.Equal(2, (await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "obj", PartNumber = 2 })).PartsCount);
        var second = await BytesAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "obj", PartNumber = 2 }));
        Assert.Equal(PartB[..1234], second);
    }

    [Fact]
    public async Task A_single_small_part_is_allowed_but_a_small_middle_part_is_not()
    {
        var (s3, bucket, id) = await StartAsync();
        var tiny = await PartAsync(s3, bucket, "obj", id, 1, [1, 2, 3]);
        var last = await PartAsync(s3, bucket, "obj", id, 2, [4, 5]);
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => CompleteAsync(s3, bucket, "obj", id, new PartETag(1, tiny.ETag), new PartETag(2, last.ETag)));
        Assert.Equal("EntityTooSmall", error.ErrorCode);
        var done = await CompleteAsync(s3, bucket, "obj", id, new PartETag(1, tiny.ETag));
        Assert.EndsWith("-1\"", done.ETag);
        Assert.Equal(new byte[] { 1, 2, 3 }, await BytesAsync(await s3.GetObjectAsync(bucket, "obj")));
    }

    [Fact]
    public async Task Complete_checks_parts_etags_and_order()
    {
        var (s3, bucket, id) = await StartAsync();
        var a = await PartAsync(s3, bucket, "obj", id, 1, PartA);
        var b = await PartAsync(s3, bucket, "obj", id, 2, [9]);
        var unordered = $"<CompleteMultipartUpload><Part><PartNumber>2</PartNumber><ETag>{b.ETag}</ETag></Part><Part><PartNumber>1</PartNumber><ETag>{a.ETag}</ETag></Part></CompleteMultipartUpload>";
        var order = await Raw().SendAsync("POST", $"/{bucket}/obj?uploadId={id}", body: System.Text.Encoding.UTF8.GetBytes(unordered));
        Assert.Equal(400, order.Status);
        Assert.True(order.Text.Contains("InvalidPartOrder"), order.Text);
        Assert.Equal("InvalidPart", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => CompleteAsync(s3, bucket, "obj", id, new PartETag(1, a.ETag), new PartETag(3, b.ETag)))).ErrorCode);
        Assert.Equal("InvalidPart", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => CompleteAsync(s3, bucket, "obj", id, new PartETag(1, "\"" + new string('0', 32) + "\"")))).ErrorCode);
        var empty = await Raw().SendAsync("POST", $"/{bucket}/obj?uploadId={id}", body: "<CompleteMultipartUpload></CompleteMultipartUpload>"u8.ToArray());
        Assert.Contains("MalformedXML", empty.Text);
        // None of the refused attempts changed anything: the upload is still complete-able.
        Assert.StartsWith("\"", (await CompleteAsync(s3, bucket, "obj", id, new PartETag(1, a.ETag), new PartETag(2, b.ETag))).ETag);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10001)]
    [InlineData(-1)]
    public async Task Part_numbers_outside_the_range_are_refused(int number)
    {
        var (s3, bucket, id) = await StartAsync();
        var response = await Raw().SendAsync("PUT", $"/{bucket}/obj?partNumber={number}&uploadId={id}", body: [1]);
        Assert.Equal(400, response.Status);
        Assert.Contains("InvalidArgument", response.Text);
        _ = s3;
    }

    [Fact]
    public async Task The_highest_part_number_is_accepted()
    {
        var (s3, bucket, id) = await StartAsync();
        var part = await PartAsync(s3, bucket, "obj", id, 10000, [1, 2, 3]);
        await CompleteAsync(s3, bucket, "obj", id, new PartETag(10000, part.ETag));
        Assert.Equal(3, (await s3.GetObjectMetadataAsync(bucket, "obj")).ContentLength);
    }

    [Fact]
    public async Task Uploading_a_part_again_replaces_it()
    {
        var (s3, bucket, id) = await StartAsync();
        await PartAsync(s3, bucket, "obj", id, 1, [1, 1, 1]);
        var again = await PartAsync(s3, bucket, "obj", id, 1, [2, 2]);
        var listed = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "obj", UploadId = id });
        Assert.Equal(2, Assert.Single(listed.Parts).Size);
        await CompleteAsync(s3, bucket, "obj", id, new PartETag(1, again.ETag));
        Assert.Equal(new byte[] { 2, 2 }, await BytesAsync(await s3.GetObjectAsync(bucket, "obj")));
    }

    [Fact]
    public async Task An_upload_cannot_be_used_after_it_completes_or_is_aborted_or_under_another_key()
    {
        var (s3, bucket, id) = await StartAsync();
        var part = await PartAsync(s3, bucket, "obj", id, 1, [7]);
        Assert.Equal("NoSuchUpload", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => PartAsync(s3, bucket, "other-key", id, 1, [7]))).ErrorCode);
        Assert.Equal("NoSuchUpload", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => CompleteAsync(s3, bucket, "other-key", id, new PartETag(1, part.ETag)))).ErrorCode);
        await CompleteAsync(s3, bucket, "obj", id, new PartETag(1, part.ETag));
        Assert.Equal("NoSuchUpload", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => PartAsync(s3, bucket, "obj", id, 2, [7]))).ErrorCode);
        Assert.Equal("NoSuchUpload", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => CompleteAsync(s3, bucket, "obj", id, new PartETag(1, part.ETag)))).ErrorCode);
        var (s3b, bucketB, idB) = await StartAsync("gone");
        await PartAsync(s3b, bucketB, "gone", idB, 1, [1]);
        await s3b.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucketB, Key = "gone", UploadId = idB });
        Assert.Equal("NoSuchUpload", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3b.ListPartsAsync(new ListPartsRequest { BucketName = bucketB, Key = "gone", UploadId = idB }))).ErrorCode);
        Assert.Equal("NoSuchUpload", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3b.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucketB, Key = "gone", UploadId = idB }))).ErrorCode);
        Assert.Equal("NoSuchKey", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3b.GetObjectAsync(bucketB, "gone"))).ErrorCode);
    }

    [Fact]
    public async Task Aborting_frees_the_parts_so_the_blob_sweep_can_reclaim_them()
    {
        var (s3, bucket, id) = await StartAsync();
        await PartAsync(s3, bucket, "obj", id, 1, PartA);
        await s3.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = "obj", UploadId = id });
        Assert.True(Service.SweepBlobs(TimeSpan.Zero) >= 1);
    }

    [Fact]
    public async Task Listing_parts_pages_in_order()
    {
        var (s3, bucket, id) = await StartAsync();
        foreach (var n in new[] { 3, 1, 5, 2, 4 }) await PartAsync(s3, bucket, "obj", id, n, [(byte)n]);
        var seen = new List<int>();
        int? marker = null;
        var pages = 0;
        do
        {
            var page = await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "obj", UploadId = id, MaxParts = 2, PartNumberMarker = marker?.ToString() });
            seen.AddRange(page.Parts.Select(p => p.PartNumber ?? 0));
            marker = page.IsTruncated == true ? page.NextPartNumberMarker : null;
            pages++;
        } while (marker is not null);
        Assert.Equal([1, 2, 3, 4, 5], seen);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task Listing_uploads_supports_prefix_delimiter_and_paging()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var started = new List<(string Key, string Id)>();
        foreach (var key in new[] { "a/1", "a/2", "b/1", "top", "top" })
            started.Add((key, (await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = key })).UploadId));
        var all = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket });
        Assert.Equal(5, all.MultipartUploads.Count);
        Assert.Equal(all.MultipartUploads.Select(u => u.Key).Order(StringComparer.Ordinal), all.MultipartUploads.Select(u => u.Key));
        var grouped = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, Delimiter = "/" });
        Assert.Equal(["a/", "b/"], grouped.CommonPrefixes);
        Assert.Equal(2, grouped.MultipartUploads.Count);
        var prefixed = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, Prefix = "a/" });
        Assert.Equal(["a/1", "a/2"], prefixed.MultipartUploads.Select(u => u.Key));
        var seen = new List<string>();
        string? keyMarker = null, idMarker = null;
        do
        {
            var page = await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket, MaxUploads = 2, KeyMarker = keyMarker, UploadIdMarker = idMarker });
            seen.AddRange(page.MultipartUploads.Select(u => u.Key + ":" + u.UploadId));
            (keyMarker, idMarker) = page.IsTruncated == true ? (page.NextKeyMarker, page.NextUploadIdMarker) : (null, null);
        } while (keyMarker is not null);
        Assert.Equal(5, seen.Count);
        Assert.Equal(5, seen.Distinct().Count());
    }

    [Fact]
    public async Task Composite_sha256_checksums_follow_the_published_calculation()
    {
        var (s3, bucket, id) = await StartAsync("c", r => r.ChecksumAlgorithm = ChecksumAlgorithm.SHA256);
        var a = await PartAsync(s3, bucket, "c", id, 1, PartA, r => r.ChecksumSHA256 = Convert.ToBase64String(SHA256.HashData(PartA)));
        var b = await PartAsync(s3, bucket, "c", id, 2, PartB[..777], r => r.ChecksumSHA256 = Convert.ToBase64String(SHA256.HashData(PartB[..777])));
        var done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
        {
            BucketName = bucket, Key = "c", UploadId = id,
            PartETags = [new PartETag(1, a.ETag) { ChecksumSHA256 = a.ChecksumSHA256 }, new PartETag(2, b.ETag) { ChecksumSHA256 = b.ChecksumSHA256 }],
        });
        var expected = Convert.ToBase64String(SHA256.HashData(SHA256.HashData(PartA).Concat(SHA256.HashData(PartB[..777])).ToArray())) + "-2";
        Assert.Equal(expected, done.ChecksumSHA256);
        var head = await s3.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = "c", ChecksumMode = ChecksumMode.ENABLED });
        Assert.Equal(expected, head.ChecksumSHA256);
        Assert.Equal(ChecksumType.COMPOSITE, head.ChecksumType);
    }

    [Fact]
    public async Task A_wrong_part_checksum_stores_nothing_and_a_missing_one_blocks_completion()
    {
        var (s3, bucket, id) = await StartAsync("c", r => r.ChecksumAlgorithm = ChecksumAlgorithm.SHA256);
        var bad = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => PartAsync(s3, bucket, "c", id, 1, [1, 2, 3], r => r.ChecksumSHA256 = Convert.ToBase64String(SHA256.HashData([9]))));
        Assert.Equal("BadDigest", bad.ErrorCode);
        Assert.Empty((await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "c", UploadId = id })).Parts ?? []);
        var good = await PartAsync(s3, bucket, "c", id, 1, [1, 2, 3], r => r.ChecksumSHA256 = Convert.ToBase64String(SHA256.HashData([1, 2, 3])));
        var wrongOnComplete = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
        {
            BucketName = bucket, Key = "c", UploadId = id, PartETags = [new PartETag(1, good.ETag) { ChecksumSHA256 = Convert.ToBase64String(SHA256.HashData([4])) }],
        }));
        Assert.Equal("InvalidPart", wrongOnComplete.ErrorCode);
    }

    [Fact]
    public async Task Full_object_checksums_cover_the_whole_object()
    {
        var (s3, bucket, id) = await StartAsync("f", r => { r.ChecksumAlgorithm = ChecksumAlgorithm.CRC32; r.ChecksumType = ChecksumType.FULL_OBJECT; });
        var a = await PartAsync(s3, bucket, "f", id, 1, PartA);
        var b = await PartAsync(s3, bucket, "f", id, 2, PartB[..99]);
        var done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = "f", UploadId = id, PartETags = [new PartETag(1, a.ETag), new PartETag(2, b.ETag)] });
        Assert.Equal(TestHashes.Crc("crc32", PartA.Concat(PartB[..99]).ToArray()), done.ChecksumCRC32);
        Assert.Equal(ChecksumType.FULL_OBJECT, done.ChecksumType);
    }

    [Fact]
    public async Task Checksum_algorithm_and_type_combinations_are_validated()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var sha1Full = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "x", ChecksumAlgorithm = ChecksumAlgorithm.SHA1, ChecksumType = ChecksumType.FULL_OBJECT }));
        Assert.Equal("InvalidRequest", sha1Full.ErrorCode);
        var typeOnly = await Raw().SendAsync("POST", $"/{bucket}/x?uploads", headers: new() { ["x-amz-checksum-type"] = "COMPOSITE" });
        Assert.Equal(400, typeOnly.Status);
        var unknown = await Raw().SendAsync("POST", $"/{bucket}/x?uploads", headers: new() { ["x-amz-checksum-algorithm"] = "MD7" });
        Assert.Equal(400, unknown.Status);
    }

    [Fact]
    public async Task Metadata_tags_and_storage_class_are_fixed_when_the_upload_starts()
    {
        var (s3, bucket, id) = await StartAsync("m", r =>
        {
            r.Metadata["owner"] = "me";
            r.ContentType = "text/x-test";
            r.TagSet = [new Tag { Key = "k", Value = "v" }];
            r.StorageClass = S3StorageClass.StandardInfrequentAccess;
        });
        var part = await PartAsync(s3, bucket, "m", id, 1, [1]);
        await CompleteAsync(s3, bucket, "m", id, new PartETag(1, part.ETag));
        var head = await s3.GetObjectMetadataAsync(bucket, "m");
        Assert.Equal("me", head.Metadata["owner"]);
        Assert.Equal("text/x-test", head.Headers.ContentType);
        Assert.Equal(S3StorageClass.StandardInfrequentAccess, head.StorageClass);
        Assert.Equal("v", Assert.Single((await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "m" })).Tagging).Value);
    }

    [Fact]
    public async Task Part_copy_takes_a_range_of_another_object_and_checks_it()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var source = RandomBytes(Five + 100, 5);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "src", InputStream = new MemoryStream(source) });
        var id = (await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "dst" })).UploadId;
        var one = await s3.CopyPartAsync(new CopyPartRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "dst", UploadId = id, PartNumber = 1, FirstByte = 0, LastByte = Five - 1 });
        var two = await s3.CopyPartAsync(new CopyPartRequest { SourceBucket = bucket, SourceKey = "src", DestinationBucket = bucket, DestinationKey = "dst", UploadId = id, PartNumber = 2, FirstByte = Five, LastByte = Five + 99 });
        await CompleteAsync(s3, bucket, "dst", id, new PartETag(1, one.ETag), new PartETag(2, two.ETag));
        Assert.Equal(source, await BytesAsync(await s3.GetObjectAsync(bucket, "dst")));
        id = (await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "dst" })).UploadId;
        var bad = await Raw().SendAsync("PUT", $"/{bucket}/dst?partNumber=3&uploadId={id}", headers: new() { ["x-amz-copy-source"] = $"/{bucket}/src", ["x-amz-copy-source-range"] = "bytes=100-50" });
        Assert.Equal(400, bad.Status);
        var past = await Raw().SendAsync("PUT", $"/{bucket}/dst?partNumber=3&uploadId={id}", headers: new() { ["x-amz-copy-source"] = $"/{bucket}/src", ["x-amz-copy-source-range"] = $"bytes={Five + 1000}-{Five + 2000}" });
        Assert.Equal(400, past.Status);
    }

    [Fact]
    public async Task Parts_uploaded_at_the_same_time_all_land()
    {
        var (s3, bucket, id) = await StartAsync();
        var data = Enumerable.Range(1, 8).Select(n => RandomBytes(Five, 100 + n)).ToArray();
        var responses = await Task.WhenAll(Enumerable.Range(1, 8).Select(n => PartAsync(s3, bucket, "obj", id, n, n == 8 ? data[n - 1][..10] : data[n - 1])));
        var parts = responses.Select((r, i) => new PartETag(i + 1, r.ETag)).ToArray();
        await CompleteAsync(s3, bucket, "obj", id, parts);
        var expected = data.Take(7).SelectMany(d => d).Concat(data[7][..10]).ToArray();
        Assert.Equal(expected, await BytesAsync(await s3.GetObjectAsync(bucket, "obj")));
    }

    [Fact]
    public async Task Two_completions_at_once_produce_exactly_one_object()
    {
        var (s3, bucket, id) = await StartAsync();
        var part = await PartAsync(s3, bucket, "obj", id, 1, [1, 2, 3]);
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            try { await CompleteAsync(s3, bucket, "obj", id, new PartETag(1, part.ETag)); return "ok"; }
            catch (AmazonS3Exception e) { return e.ErrorCode; }
        }));
        Assert.Equal(1, results.Count(r => r == "ok"));
        Assert.All(results.Where(r => r != "ok"), r => Assert.Equal("NoSuchUpload", r));
        Assert.Single((await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects);
    }

    [Fact]
    public async Task A_part_whose_body_is_cut_off_leaves_no_part()
    {
        var (s3, bucket, id) = await StartAsync();
        await Raw().SendTruncatedAsync("PUT", $"/{bucket}/obj?partNumber=1&uploadId={id}", 5000, new byte[100]);
        Assert.Empty((await s3.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "obj", UploadId = id })).Parts ?? []);
        var strays = Directory.EnumerateDirectories(Engine.Folder, "incoming", SearchOption.AllDirectories).SelectMany(d => Directory.EnumerateFiles(d));
        Assert.Empty(strays);
    }

    [Fact]
    public async Task Uploads_and_parts_survive_a_restart()
    {
        var (s3, bucket, id) = await StartAsync();
        var part = await PartAsync(s3, bucket, "obj", id, 1, [5, 6, 7]);
        await Engine.RestartAsync();
        var after = S3();
        Assert.Equal(3, Assert.Single((await after.ListPartsAsync(new ListPartsRequest { BucketName = bucket, Key = "obj", UploadId = id })).Parts).Size);
        await CompleteAsync(after, bucket, "obj", id, new PartETag(1, part.ETag));
        Assert.Equal(new byte[] { 5, 6, 7 }, await BytesAsync(await after.GetObjectAsync(bucket, "obj")));
        _ = s3;
    }

    [Fact]
    public async Task Multipart_needs_permission_and_other_accounts_cannot_see_the_upload()
    {
        var root = S3();
        var bucket = await NewBucketAsync(root);
        var id = (await root.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "o" })).UploadId;
        var reader = S3(await UserAsync("reader", Allow("s3:GetObject")));
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => reader.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "o" }))).ErrorCode);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => reader.AbortMultipartUploadAsync(new AbortMultipartUploadRequest { BucketName = bucket, Key = "o", UploadId = id }))).ErrorCode);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => reader.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket }))).ErrorCode);
        var stranger = S3(Account("111111111111"));
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => PartAsync(stranger, bucket, "o", id, 1, [1]))).ErrorCode);
    }
}
