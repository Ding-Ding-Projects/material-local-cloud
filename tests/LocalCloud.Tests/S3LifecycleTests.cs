using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3LifecycleTests : S3TestBase
{
    private static LifecycleRule Rule(string id, LifecycleFilterPredicate? predicate = null, int? days = null, Action<LifecycleRule>? tweak = null)
    {
        var rule = new LifecycleRule { Id = id, Status = LifecycleRuleStatus.Enabled, Filter = new LifecycleFilter { LifecycleFilterPredicate = predicate ?? new LifecyclePrefixPredicate { Prefix = "" } } };
        if (days is not null) rule.Expiration = new LifecycleRuleExpiration { Days = days.Value };
        tweak?.Invoke(rule);
        return rule;
    }

    private static Task PutAsync(AmazonS3Client s3, string bucket, params LifecycleRule[] rules) =>
        s3.PutLifecycleConfigurationAsync(new PutLifecycleConfigurationRequest { BucketName = bucket, Configuration = new LifecycleConfiguration { Rules = [.. rules] } });

    private async Task<bool> ExistsAsync(AmazonS3Client s3, string bucket, string key)
    {
        try { await s3.GetObjectMetadataAsync(bucket, key); return true; }
        catch (AmazonS3Exception e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound) { return false; }
    }

    private static Task Put(AmazonS3Client s3, string bucket, string key, string body = "x", params Tag[] tags) =>
        s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = body, TagSet = [.. tags] });

    [Fact]
    public async Task A_rule_expires_objects_only_when_they_are_old_enough()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Put(s3, bucket, "logs/a");
        await Put(s3, bucket, "keep/b");
        await PutAsync(s3, bucket, Rule("expire-logs", new LifecyclePrefixPredicate { Prefix = "logs/" }, 2));
        Assert.Equal(0, await AdvanceAsync(TimeSpan.FromHours(30)));
        Assert.True(await ExistsAsync(s3, bucket, "logs/a"));
        Assert.Equal(1, await AdvanceAsync(TimeSpan.FromDays(3)));
        Assert.False(await ExistsAsync(s3, bucket, "logs/a"));
        Assert.True(await ExistsAsync(s3, bucket, "keep/b"));
    }

    [Fact]
    public async Task Expiry_lands_on_the_next_midnight_utc_after_the_age_is_reached()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Put(s3, bucket, "k");
        await PutAsync(s3, bucket, Rule("r", days: 1));
        // Just short of one day can never be due, whatever the time of day is.
        Assert.Equal(0, await AdvanceAsync(TimeSpan.FromHours(23)));
        Assert.Equal(1, await AdvanceAsync(TimeSpan.FromHours(48)));
    }

    [Fact]
    public async Task Tag_and_size_filters_select_objects()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Put(s3, bucket, "tagged", "x", new Tag { Key = "tier", Value = "temp" });
        await Put(s3, bucket, "untagged");
        await Put(s3, bucket, "big", new string('b', 2000));
        await Put(s3, bucket, "small", "s");
        await PutAsync(s3, bucket,
            Rule("tags", new LifecycleTagPredicate { Tag = new Tag { Key = "tier", Value = "temp" } }, 1),
            Rule("sizes", new LifecycleAndOperator { Operands = [new LifecyclePrefixPredicate { Prefix = "" }, new LifecycleObjectSizeGreaterThanPredicate { ObjectSizeGreaterThan = 1000 }] }, 1));
        await AdvanceAsync(TimeSpan.FromDays(3));
        Assert.False(await ExistsAsync(s3, bucket, "tagged"));
        Assert.False(await ExistsAsync(s3, bucket, "big"));
        Assert.True(await ExistsAsync(s3, bucket, "untagged"));
        Assert.True(await ExistsAsync(s3, bucket, "small"));
    }

    [Fact]
    public async Task A_disabled_rule_does_nothing_and_a_fixed_date_expires_everything_after_it()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Put(s3, bucket, "k");
        await PutAsync(s3, bucket, Rule("off", days: 1, tweak: r => r.Status = LifecycleRuleStatus.Disabled));
        await AdvanceAsync(TimeSpan.FromDays(30));
        Assert.True(await ExistsAsync(s3, bucket, "k"));
        var date = Engine.Engine.Services.Clock.Now.UtcDateTime.Date.AddDays(10);
        await PutAsync(s3, bucket, Rule("on-date", tweak: r => r.Expiration = new LifecycleRuleExpiration { Date = date }));
        await AdvanceAsync(TimeSpan.FromDays(5));
        Assert.True(await ExistsAsync(s3, bucket, "k"));
        await AdvanceAsync(TimeSpan.FromDays(11));
        Assert.False(await ExistsAsync(s3, bucket, "k"));
    }

    [Fact]
    public async Task In_a_versioned_bucket_expiry_adds_a_delete_marker_and_keeps_the_data()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } });
        var version = (await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "keep me" })).VersionId;
        await PutAsync(s3, bucket, Rule("r", days: 1));
        await AdvanceAsync(TimeSpan.FromDays(3));
        Assert.False(await ExistsAsync(s3, bucket, "k"));
        var versions = await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket });
        Assert.Equal(2, versions.Versions.Count);
        Assert.Single(versions.Versions, v => v.IsDeleteMarker == true);
        Assert.Equal("keep me", await ReadAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "k", VersionId = version })));
        // Running the rule again does not pile up markers on a key that is already hidden.
        await AdvanceAsync(TimeSpan.FromDays(3));
        Assert.Equal(2, (await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket })).Versions.Count);
    }

    [Fact]
    public async Task Noncurrent_versions_expire_by_age_and_by_count()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } });
        var ids = new List<string>();
        for (var i = 0; i < 4; i++) ids.Add((await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" + i })).VersionId);
        await PutAsync(s3, bucket, Rule("old", tweak: r => r.NoncurrentVersionExpiration = new LifecycleRuleNoncurrentVersionExpiration { NoncurrentDays = 1, NewerNoncurrentVersions = 1 }));
        Assert.Equal(0, await AdvanceAsync(TimeSpan.FromHours(10)));
        await AdvanceAsync(TimeSpan.FromDays(3));
        var left = (await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket })).Versions.Select(v => v.VersionId).ToList();
        // The newest is current, and one newer noncurrent version is retained.
        Assert.Equal([ids[3], ids[2]], left);
    }

    [Fact]
    public async Task Lone_delete_markers_are_cleaned_up_when_asked()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = bucket, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } });
        var version = (await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "v" })).VersionId;
        await s3.DeleteObjectAsync(bucket, "k");
        await s3.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = "k", VersionId = version });
        Assert.Single((await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket })).Versions);
        await PutAsync(s3, bucket, Rule("clean", tweak: r => r.Expiration = new LifecycleRuleExpiration { ExpiredObjectDeleteMarker = true }));
        await AdvanceAsync(TimeSpan.FromDays(1));
        Assert.Empty((await s3.ListVersionsAsync(new ListVersionsRequest { BucketName = bucket })).Versions ?? []);
    }

    [Fact]
    public async Task Stale_multipart_uploads_are_aborted_and_their_parts_reclaimed()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var id = (await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "p/stale" })).UploadId;
        await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "p/stale", UploadId = id, PartNumber = 1, InputStream = new MemoryStream(new byte[100]), PartSize = 100 });
        var other = (await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "elsewhere" })).UploadId;
        await PutAsync(s3, bucket, Rule("abort", new LifecyclePrefixPredicate { Prefix = "p/" }, tweak: r => r.AbortIncompleteMultipartUpload = new LifecycleRuleAbortIncompleteMultipartUpload { DaysAfterInitiation = 2 }));
        await AdvanceAsync(TimeSpan.FromDays(1));
        Assert.Equal(2, (await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket })).MultipartUploads.Count);
        await AdvanceAsync(TimeSpan.FromDays(4));
        var left = (await s3.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = bucket })).MultipartUploads;
        Assert.Equal(other, Assert.Single(left).UploadId);
        Assert.True(Service.SweepBlobs(TimeSpan.Zero) >= 1);
    }

    [Fact]
    public async Task Configurations_are_validated_round_tripped_and_removable()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var absent = await Raw().SendAsync("GET", $"/{bucket}?lifecycle");
        Assert.Equal(404, absent.Status);
        Assert.Contains("NoSuchLifecycleConfiguration", absent.Text);
        await PutAsync(s3, bucket, Rule("one", days: 5));
        var got = (await s3.GetLifecycleConfigurationAsync(bucket)).Configuration;
        Assert.Equal("one", Assert.Single(got.Rules).Id);
        Assert.Equal(5, got.Rules[0].Expiration.Days);
        var duplicate = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => PutAsync(s3, bucket, Rule("same", days: 1), Rule("same", days: 2)));
        Assert.Equal("InvalidRequest", duplicate.ErrorCode);
        var zero = await Raw().SendAsync("PUT", $"/{bucket}?lifecycle", body: "<LifecycleConfiguration><Rule><ID>z</ID><Status>Enabled</Status><Filter><Prefix></Prefix></Filter><Expiration><Days>0</Days></Expiration></Rule></LifecycleConfiguration>"u8.ToArray());
        Assert.Equal(400, zero.Status);
        var noAction = await Raw().SendAsync("PUT", $"/{bucket}?lifecycle", body: "<LifecycleConfiguration><Rule><ID>n</ID><Status>Enabled</Status><Filter><Prefix></Prefix></Filter></Rule></LifecycleConfiguration>"u8.ToArray());
        Assert.Contains("MalformedXML", noAction.Text);
        var badStatus = await Raw().SendAsync("PUT", $"/{bucket}?lifecycle", body: "<LifecycleConfiguration><Rule><Status>Maybe</Status><Expiration><Days>1</Days></Expiration></Rule></LifecycleConfiguration>"u8.ToArray());
        Assert.Contains("MalformedXML", badStatus.Text);
        await s3.DeleteLifecycleConfigurationAsync(bucket);
        var absentAgain = await Raw().SendAsync("GET", $"/{bucket}?lifecycle");
        Assert.Equal(404, absentAgain.Status);
        Assert.Contains("NoSuchLifecycleConfiguration", absentAgain.Text);
    }

    [Fact]
    public async Task Lifecycle_needs_permission_to_change()
    {
        var root = S3();
        var bucket = await NewBucketAsync(root);
        var user = S3(await UserAsync("no-lifecycle", Allow("s3:GetObject")));
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => PutAsync(user, bucket, Rule("r", days: 1)))).ErrorCode);
    }

    [Fact]
    public async Task Rules_survive_a_restart_and_keep_applying()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await Put(s3, bucket, "k");
        await PutAsync(s3, bucket, Rule("r", days: 1));
        await Engine.RestartAsync();
        var after = S3();
        await AdvanceAsync(TimeSpan.FromDays(3));
        Assert.False(await ExistsAsync(after, bucket, "k"));
    }
}
