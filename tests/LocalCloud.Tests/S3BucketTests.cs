using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3BucketTests : S3TestBase
{
    [Fact]
    public async Task A_bucket_can_be_created_listed_found_and_deleted()
    {
        var s3 = S3();
        var name = await NewBucketAsync(s3);
        Assert.Contains((await s3.ListBucketsAsync()).Buckets ?? [], b => b.BucketName == name);
        var head = await s3.GetBucketAclAsync(new GetBucketAclRequest { BucketName = name });
        Assert.Equal("000000000000", head.Owner.Id);
        var location = await s3.GetBucketLocationAsync(new GetBucketLocationRequest { BucketName = name });
        Assert.True(string.IsNullOrEmpty(location.Location?.Value) || location.Location == S3Region.USEast1);
        await s3.DeleteBucketAsync(name);
        Assert.DoesNotContain((await s3.ListBucketsAsync()).Buckets ?? [], b => b.BucketName == name);
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name }));
        Assert.Equal("NoSuchBucket", error.ErrorCode);
        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("Upper-Case")]
    [InlineData("bad..name")]
    [InlineData("192.168.1.1")]
    [InlineData("-leading")]
    [InlineData("trailing-")]
    [InlineData("xn--thing")]
    [InlineData("under_score")]
    public async Task Invalid_bucket_names_are_refused(string name)
    {
        var response = await Raw().SendAsync("PUT", "/" + name);
        Assert.Equal(400, response.Status);
        Assert.Contains("InvalidBucketName", response.Text);
    }

    [Fact]
    public async Task Names_are_unique_across_accounts()
    {
        var s3 = S3();
        var name = await NewBucketAsync(s3);
        var own = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.PutBucketAsync(name));
        Assert.Equal("BucketAlreadyOwnedByYou", own.ErrorCode);
        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        var other = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => S3(Account("111111111111")).PutBucketAsync(name));
        Assert.Equal("BucketAlreadyExists", other.ErrorCode);
    }

    [Fact]
    public async Task Other_accounts_cannot_see_or_open_a_bucket()
    {
        var name = await NewBucketAsync();
        var theirs = S3(Account("111111111111"));
        Assert.DoesNotContain((await theirs.ListBucketsAsync()).Buckets ?? [], b => b.BucketName == name);
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => theirs.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name }));
        Assert.Equal("AccessDenied", error.ErrorCode);
    }

    [Fact]
    public async Task A_location_constraint_must_match_the_request_region()
    {
        var wrongRegion = await Raw().SendAsync("PUT", "/" + NewName(), body: "<CreateBucketConfiguration><LocationConstraint>eu-west-1</LocationConstraint></CreateBucketConfiguration>"u8.ToArray());
        Assert.Contains("IllegalLocationConstraintException", wrongRegion.Text);
        var name = NewName();
        var ok = await Raw().SendAsync("PUT", "/" + name, body: "<CreateBucketConfiguration><LocationConstraint>eu-west-1</LocationConstraint></CreateBucketConfiguration>"u8.ToArray(), region: "eu-west-1");
        Assert.Equal(200, ok.Status);
        var location = await Raw().SendAsync("GET", $"/{name}?location", region: "eu-west-1");
        Assert.Contains(">eu-west-1<", location.Text);
        var usEast = await Raw().SendAsync("PUT", "/" + NewName(), body: "<CreateBucketConfiguration><LocationConstraint>us-east-1</LocationConstraint></CreateBucketConfiguration>"u8.ToArray());
        Assert.Contains("InvalidLocationConstraint", usEast.Text);
    }

    [Fact]
    public async Task A_bucket_with_objects_cannot_be_deleted()
    {
        var s3 = S3();
        var name = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = name, Key = "k", ContentBody = "x" });
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.DeleteBucketAsync(name));
        Assert.Equal("BucketNotEmpty", error.ErrorCode);
        await s3.DeleteObjectAsync(name, "k");
        await s3.DeleteBucketAsync(name);
    }

    [Fact]
    public async Task A_versioned_bucket_with_only_a_delete_marker_is_not_empty()
    {
        var s3 = S3();
        var name = await NewBucketAsync(s3);
        await s3.PutBucketVersioningAsync(new PutBucketVersioningRequest { BucketName = name, VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled } });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = name, Key = "k", ContentBody = "x" });
        await s3.DeleteObjectAsync(name, "k");
        Assert.Empty((await s3.ListObjectsV2Async(new ListObjectsV2Request { BucketName = name })).S3Objects ?? []);
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.DeleteBucketAsync(name));
        Assert.Equal("BucketNotEmpty", error.ErrorCode);
    }

    [Fact]
    public async Task A_head_on_a_missing_bucket_is_a_404()
    {
        var response = await Raw().SendAsync("HEAD", "/no-such-bucket-here");
        Assert.Equal(404, response.Status);
        var exists = await Raw().SendAsync("HEAD", "/" + await NewBucketAsync());
        Assert.Equal(200, exists.Status);
        Assert.Equal("us-east-1", exists.Header("x-amz-bucket-region"));
    }

    [Fact]
    public async Task Unbuilt_sub_resources_say_so()
    {
        var name = await NewBucketAsync();
        var response = await Raw().SendAsync("GET", $"/{name}?object-lock");
        Assert.Equal(501, response.Status);
        Assert.Contains("NotImplemented", response.Text);
    }

    [Fact]
    public async Task A_listing_of_buckets_pages_by_prefix()
    {
        var s3 = S3();
        var prefix = "pg" + Guid.NewGuid().ToString("N")[..8];
        foreach (var i in Enumerable.Range(0, 3)) await NewBucketAsync(s3, $"{prefix}-{i}");
        var first = await s3.ListBucketsAsync(new ListBucketsRequest { Prefix = prefix, MaxBuckets = 2 });
        Assert.Equal(2, first.Buckets.Count);
        Assert.False(string.IsNullOrEmpty(first.ContinuationToken));
        var second = await s3.ListBucketsAsync(new ListBucketsRequest { Prefix = prefix, MaxBuckets = 2, ContinuationToken = first.ContinuationToken });
        Assert.Single(second.Buckets);
    }
}
