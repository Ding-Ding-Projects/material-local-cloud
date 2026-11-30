using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3ListTests : S3TestBase
{
    private async Task<(AmazonS3Client S3, string Bucket)> SeedAsync(params string[] keys)
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        foreach (var key in keys) await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = key });
        return (s3, bucket);
    }

    private static readonly string[] Tree = ["a/1", "a/2", "a/b/3", "b/1", "c", "d/e/f", "d/e/g", "root.txt"];

    [Fact]
    public async Task Keys_come_back_in_binary_order()
    {
        var (s3, bucket) = await SeedAsync("b", "a", "B", "ä", "a1", "a-", "a/", "é");
        var keys = (await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket })).S3Objects.Select(o => o.Key).ToList();
        Assert.Equal(keys.Order(StringComparer.Ordinal), keys);
        Assert.Equal(8, keys.Count);
    }

    [Fact]
    public async Task A_delimiter_groups_keys_into_common_prefixes()
    {
        var (s3, bucket) = await SeedAsync(Tree);
        var root = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Delimiter = "/" });
        Assert.Equal(["c", "root.txt"], root.S3Objects.Select(o => o.Key));
        Assert.Equal(["a/", "b/", "d/"], root.CommonPrefixes);
        Assert.Equal(5, root.KeyCount);
        var nested = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "a/", Delimiter = "/" });
        Assert.Equal(["a/1", "a/2"], nested.S3Objects.Select(o => o.Key));
        Assert.Equal(["a/b/"], nested.CommonPrefixes);
        var none = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "zzz" });
        Assert.True(none.S3Objects is null or { Count: 0 });
    }

    [Fact]
    public async Task Paging_with_a_delimiter_never_splits_or_repeats_a_group()
    {
        var (s3, bucket) = await SeedAsync(Tree);
        var seen = new List<string>();
        string? token = null;
        var pages = 0;
        do
        {
            var page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Delimiter = "/", MaxKeys = 2, ContinuationToken = token });
            seen.AddRange((page.S3Objects ?? []).Select(o => o.Key));
            seen.AddRange(page.CommonPrefixes ?? []);
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
            pages++;
        } while (token is not null);
        Assert.Equal(3, pages);
        Assert.Equal(new[] { "a/", "b/", "c", "d/", "root.txt" }, seen.Order(StringComparer.Ordinal));
        Assert.Equal(5, seen.Count);
    }

    [Fact]
    public async Task Paging_without_a_delimiter_returns_every_key_once()
    {
        var keys = Enumerable.Range(0, 25).Select(i => $"k{i:D2}").ToArray();
        var (s3, bucket) = await SeedAsync(keys);
        var seen = new List<string>();
        string? token = null;
        do
        {
            var page = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, MaxKeys = 7, ContinuationToken = token });
            Assert.True(page.S3Objects.Count <= 7);
            seen.AddRange((page.S3Objects ?? []).Select(o => o.Key));
            token = page.IsTruncated == true ? page.NextContinuationToken : null;
        } while (token is not null);
        Assert.Equal(keys, seen);
    }

    [Fact]
    public async Task Start_after_and_the_v1_marker_skip_earlier_keys()
    {
        var (s3, bucket) = await SeedAsync("a", "b", "c", "d");
        var v2 = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, StartAfter = "b" });
        Assert.Equal(["c", "d"], v2.S3Objects.Select(o => o.Key));
        var v1 = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = bucket, Marker = "c" });
        Assert.Equal(["d"], v1.S3Objects.Select(o => o.Key));
        var page = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = bucket, MaxKeys = 2 });
        Assert.True(page.IsTruncated);
        Assert.Equal(["a", "b"], page.S3Objects.Select(o => o.Key));
    }

    [Fact]
    public async Task V1_next_marker_resumes_after_a_common_prefix()
    {
        var (s3, bucket) = await SeedAsync(Tree);
        var first = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = bucket, Delimiter = "/", MaxKeys = 1 });
        Assert.Equal(["a/"], first.CommonPrefixes);
        Assert.Equal("a/", first.NextMarker);
        var second = await s3.ListObjectsAsync(new ListObjectsRequest { BucketName = bucket, Delimiter = "/", MaxKeys = 1, Marker = first.NextMarker });
        Assert.Equal(["b/"], second.CommonPrefixes);
    }

    [Fact]
    public async Task Url_encoding_is_applied_when_asked()
    {
        var (s3, bucket) = await SeedAsync("sp ace", "plus+sign", "日本");
        var plain = await Raw().SendAsync("GET", $"/{bucket}?list-type=2");
        Assert.Contains("<Key>sp ace</Key>", plain.Text);
        var encoded = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&encoding-type=url");
        Assert.Contains("<Key>sp%20ace</Key>", encoded.Text);
        Assert.Contains("<Key>plus%2Bsign</Key>", encoded.Text);
        Assert.Contains("<EncodingType>url</EncodingType>", encoded.Text);
        var bad = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&encoding-type=base64");
        Assert.Equal(400, bad.Status);
        Assert.NotNull(s3);
    }

    [Fact]
    public async Task Bad_listing_parameters_are_refused()
    {
        var (_, bucket) = await SeedAsync("a");
        Assert.Equal(400, (await Raw().SendAsync("GET", $"/{bucket}?list-type=2&max-keys=-1")).Status);
        Assert.Equal(400, (await Raw().SendAsync("GET", $"/{bucket}?list-type=2&max-keys=abc")).Status);
        Assert.Equal(400, (await Raw().SendAsync("GET", $"/{bucket}?list-type=2&continuation-token=%25%25")).Status);
        var zero = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&max-keys=0");
        Assert.Equal(200, zero.Status);
        Assert.Contains("<KeyCount>0</KeyCount>", zero.Text);
        var capped = await Raw().SendAsync("GET", $"/{bucket}?list-type=2&max-keys=100000");
        Assert.Contains("<MaxKeys>1000</MaxKeys>", capped.Text);
    }

    [Fact]
    public async Task A_listing_of_many_keys_is_read_in_pages_not_all_at_once()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Task.WhenAll(Enumerable.Range(0, 1500).Chunk(100).Select(async chunk =>
        {
            foreach (var i in chunk) await Raw().SendAsync("PUT", $"/{bucket}/bulk/{i:D5}", body: "x"u8.ToArray(), payloadHash: "UNSIGNED-PAYLOAD");
        }));
        var first = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, MaxKeys = 1000 });
        Assert.Equal(1000, first.S3Objects.Count);
        Assert.True(first.IsTruncated);
        var rest = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, ContinuationToken = first.NextContinuationToken });
        Assert.Equal(500, rest.S3Objects.Count);
        Assert.False(rest.IsTruncated);
        var grouped = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Delimiter = "/" });
        Assert.Equal(["bulk/"], grouped.CommonPrefixes);
    }

    [Fact]
    public async Task Owner_is_listed_for_v1_and_only_on_request_for_v2()
    {
        var (_, bucket) = await SeedAsync("a");
        Assert.Contains("<Owner>", (await Raw().SendAsync("GET", $"/{bucket}")).Text);
        Assert.DoesNotContain("<Owner>", (await Raw().SendAsync("GET", $"/{bucket}?list-type=2")).Text);
        Assert.Contains("<Owner>", (await Raw().SendAsync("GET", $"/{bucket}?list-type=2&fetch-owner=true")).Text);
    }
}
