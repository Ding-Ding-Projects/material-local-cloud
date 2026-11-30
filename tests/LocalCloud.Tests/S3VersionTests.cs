using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3VersionTests : S3TestBase
{
    private async Task<(AmazonS3Client S3, string Bucket)> VersionedAsync(VersionStatus status = default!)
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = status ?? VersionStatus.Enabled } });
        return (s3, bucket);
    }

    private static async Task<string> PutAsync(AmazonS3Client s3, string bucket, string key, string body) =>
        (await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = body })).VersionId;

    [Fact]
    public async Task Versioning_state_is_reported_and_unversioned_buckets_hide_version_ids()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        Assert.Contains((await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket })).VersioningConfig.Status?.Value ?? "Off", new[] { "Off", "" });
        Assert.True(string.IsNullOrEmpty(await PutAsync(s3, bucket, "k", "x")));
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } });
        Assert.Equal(VersionStatus.Enabled, (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket })).VersioningConfig.Status);
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Suspended } });
        Assert.Equal(VersionStatus.Suspended, (await s3.GetBucketVersioningAsync(new GetBucketVersioningRequest { BucketName = bucket })).VersioningConfig.Status);
        var bad = await Raw().SendAsync("PUT", $"/{bucket}?versioning", body: "<VersioningConfiguration><Status>Bogus</Status></VersioningConfiguration>"u8.ToArray());
        Assert.Contains("MalformedXML", bad.Text);
        var mfa = await Raw().SendAsync("PUT", $"/{bucket}?versioning", body: "<VersioningConfiguration><Status>Enabled</Status><MfaDelete>Enabled</MfaDelete></VersioningConfiguration>"u8.ToArray());
        Assert.Equal(501, mfa.Status);
    }

    [Fact]
    public async Task Every_put_makes_a_new_version_and_old_versions_stay_readable()
    {
        var (s3, bucket) = await VersionedAsync();
        var v1 = await PutAsync(s3, bucket, "doc", "one");
        var v2 = await PutAsync(s3, bucket, "doc", "two");
        Assert.NotEqual(v1, v2);
        Assert.Equal("two", await ReadAsync(await s3.GetObjectAsync(bucket, "doc")));
        Assert.Equal("one", await ReadAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "doc", VersionId = v1 })));
        Assert.Equal(v2, (await s3.GetObjectMetadataAsync(bucket, "doc")).VersionId);
        var missing = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "doc", VersionId = "nope" }));
        Assert.Equal("NoSuchVersion", missing.ErrorCode);
    }

    [Fact]
    public async Task A_delete_adds_a_marker_and_deleting_the_marker_restores_the_object()
    {
        var (s3, bucket) = await VersionedAsync();
        var v1 = await PutAsync(s3, bucket, "doc", "one");
        var deleted = await s3.DeleteObjectAsync(bucket, "doc");
        Assert.Equal("true", deleted.DeleteMarker);
        Assert.False(string.IsNullOrEmpty(deleted.VersionId));
        var gone = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(bucket, "doc"));
        Assert.Equal("NoSuchKey", gone.ErrorCode);
        var response = await Raw().SendAsync("GET", $"/{bucket}/doc");
        Assert.Equal("true", response.Header("x-amz-delete-marker"));
        Assert.Equal(deleted.VersionId, response.Header("x-amz-version-id"));
        Assert.Equal("one", await ReadAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "doc", VersionId = v1 })));
        var marker = await Raw().SendAsync("GET", $"/{bucket}/doc?versionId={deleted.VersionId}");
        Assert.Equal(405, marker.Status);
        var restored = await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "doc", VersionId = deleted.VersionId });
        Assert.Equal("true", restored.DeleteMarker);
        Assert.Equal("one", await ReadAsync(await s3.GetObjectAsync(bucket, "doc")));
    }

    [Fact]
    public async Task Deleting_the_newest_version_promotes_the_previous_one()
    {
        var (s3, bucket) = await VersionedAsync();
        await PutAsync(s3, bucket, "doc", "one");
        var v2 = await PutAsync(s3, bucket, "doc", "two");
        await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "doc", VersionId = v2 });
        Assert.Equal("one", await ReadAsync(await s3.GetObjectAsync(bucket, "doc")));
        var list = await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket });
        Assert.Single(list.S3Objects);
    }

    [Fact]
    public async Task A_suspended_bucket_overwrites_the_null_version_but_keeps_earlier_versions()
    {
        var (s3, bucket) = await VersionedAsync();
        var v1 = await PutAsync(s3, bucket, "doc", "versioned");
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Suspended } });
        var a = await PutAsync(s3, bucket, "doc", "null one");
        var b = await PutAsync(s3, bucket, "doc", "null two");
        Assert.Equal("null", a);
        Assert.Equal("null", b);
        var versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket });
        Assert.Equal(2, versions.Versions.Count);
        Assert.Equal("null two", await ReadAsync(await s3.GetObjectAsync(bucket, "doc")));
        Assert.Equal("versioned", await ReadAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "doc", VersionId = v1 })));
        var deleted = await s3.DeleteObjectAsync(bucket, "doc");
        Assert.Equal("null", deleted.VersionId);
        Assert.Equal("true", deleted.DeleteMarker);
        Assert.Equal(2, (await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket })).Versions.Count);
    }

    [Fact]
    public async Task Objects_written_before_versioning_keep_the_null_version()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await PutAsync(s3, bucket, "old", "before");
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } });
        var v = await PutAsync(s3, bucket, "old", "after");
        Assert.Equal("before", await ReadAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "old", VersionId = "null" })));
        Assert.Equal("after", await ReadAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "old", VersionId = v })));
    }

    [Fact]
    public async Task Version_listing_orders_newest_first_and_pages_without_repeats()
    {
        var (s3, bucket) = await VersionedAsync();
        var expected = new List<(string Key, string Version)>();
        foreach (var key in new[] { "a", "b", "c" })
            foreach (var n in Enumerable.Range(0, 3)) expected.Add((key, await PutAsync(s3, bucket, key, $"{key}{n}")));
        var marker = await s3.DeleteObjectAsync(bucket, "b");
        var all = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket });
        Assert.Equal(10, all.Versions.Count); // nine versions plus one delete marker
        Assert.Equal(marker.VersionId, Assert.Single(all.Versions, v => v.IsDeleteMarker == true).VersionId);
        var seen = new List<string>();
        string? keyMarker = null, versionMarker = null;
        do
        {
            var page = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, MaxKeys = 4, KeyMarker = keyMarker, VersionIdMarker = versionMarker });
            Assert.True(page.Versions.Count <= 4);
            seen.AddRange(page.Versions.Select(v => v.Key + ":" + v.VersionId));
            (keyMarker, versionMarker) = page.IsTruncated == true ? (page.NextKeyMarker, page.NextVersionIdMarker) : (null, null);
        } while (keyMarker is not null);
        Assert.Equal(all.Versions.Select(v => v.Key + ":" + v.VersionId), seen);
        var aVersions = all.Versions.Where(v => v.Key == "a").Select(v => v.VersionId).ToList();
        Assert.Equal(expected.Where(e => e.Key == "a").Select(e => e.Version).Reverse(), aVersions);
        Assert.True(all.Versions.First(v => v.Key == "a").IsLatest);
        Assert.False(all.Versions.Last(v => v.Key == "a").IsLatest);
    }

    [Fact]
    public async Task Version_listing_supports_prefix_and_delimiter()
    {
        var (s3, bucket) = await VersionedAsync();
        foreach (var key in new[] { "d1/a", "d1/b", "d2/a", "top" }) await PutAsync(s3, bucket, key, key);
        var grouped = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Delimiter = "/" });
        Assert.Equal(["top"], grouped.Versions.Select(v => v.Key));
        Assert.Equal(["d1/", "d2/"], grouped.CommonPrefixes);
        var prefixed = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket, Prefix = "d1/" });
        Assert.Equal(2, prefixed.Versions.Count);
    }

    [Fact]
    public async Task Delete_objects_can_target_versions_and_reports_markers()
    {
        var (s3, bucket) = await VersionedAsync();
        var v1 = await PutAsync(s3, bucket, "x", "1");
        await PutAsync(s3, bucket, "x", "2");
        var result = await s3.DeleteObjectsAsync(new DeleteObjectsRequest { BucketName = bucket, Objects = [new KeyVersion { Key = "x", VersionId = v1 }, new KeyVersion { Key = "x" }] });
        Assert.Equal(2, result.DeletedObjects.Count);
        Assert.Contains(result.DeletedObjects, d => d.DeleteMarker == true && !string.IsNullOrEmpty(d.DeleteMarkerVersionId));
        Assert.Contains(result.DeletedObjects, d => d.VersionId == v1);
        var remaining = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket });
        Assert.Equal(2, remaining.Versions.Count);
    }

    [Fact]
    public async Task Tags_and_copies_work_per_version()
    {
        var (s3, bucket) = await VersionedAsync();
        var v1 = await PutAsync(s3, bucket, "t", "one");
        await PutAsync(s3, bucket, "t", "two");
        await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "t", VersionId = v1, Tagging = new Tagging { TagSet = [new Tag { Key = "k", Value = "v" }] } });
        Assert.Single((await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "t", VersionId = v1 })).Tagging);
        Assert.Empty((await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "t" })).Tagging ?? []);
        var copy = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "t", SourceVersionId = v1, DestinationBucket = bucket, DestinationKey = "t2" });
        Assert.Equal(v1, copy.SourceVersionId);
        Assert.False(string.IsNullOrEmpty(copy.VersionId));
        Assert.Equal("one", await ReadAsync(await s3.GetObjectAsync(bucket, "t2")));
    }

    [Fact]
    public async Task Versions_survive_a_restart()
    {
        var (s3, bucket) = await VersionedAsync();
        var v1 = await PutAsync(s3, bucket, "r", "first");
        await PutAsync(s3, bucket, "r", "second");
        await Engine.RestartAsync();
        var after = S3();
        Assert.Equal("first", await ReadAsync(await after.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "r", VersionId = v1 })));
        Assert.Equal(2, (await after.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket })).Versions.Count);
        Assert.NotNull(s3);
    }

    [Fact]
    public async Task Parallel_puts_to_a_versioned_key_keep_every_version()
    {
        var (s3, bucket) = await VersionedAsync();
        var ids = await Task.WhenAll(Enumerable.Range(0, 10).Select(i => PutAsync(s3, bucket, "p", "v" + i)));
        Assert.Equal(10, ids.Distinct().Count());
        var versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket });
        Assert.Equal(10, versions.Versions.Count);
        Assert.Single(versions.Versions, v => v.IsLatest == true);
        Assert.Equal(HttpStatusCode.OK, (await s3.GetObjectMetadataAsync(bucket, "p")).HttpStatusCode);
    }
}
