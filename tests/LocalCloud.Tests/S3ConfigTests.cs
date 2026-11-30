using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

/// <summary>The small bucket and object settings that the larger suites only touch in passing.</summary>
public sealed class S3ConfigTests : S3TestBase
{
    [Fact]
    public async Task A_stored_bucket_policy_is_returned_unchanged_and_removed_on_request()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var policy = $$"""{"Version":"2012-10-17","Statement":[{"Sid":"One","Effect":"Allow","Principal":{"AWS":"arn:aws:iam::111111111111:root"},"Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""";
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = policy });
        var get = await Raw().SendAsync("GET", $"/{bucket}?policy");
        Assert.Equal(200, get.Status);
        Assert.Equal(policy, get.Text);
        Assert.StartsWith("application/json", get.Header("Content-Type"));
        Assert.False((await s3.GetBucketPolicyStatusAsync(new GetBucketPolicyStatusRequest { BucketName = bucket })).PolicyStatus.IsPublic);
        await s3.DeleteBucketPolicyAsync(new DeleteBucketPolicyRequest { BucketName = bucket });
        Assert.Equal(404, (await Raw().SendAsync("GET", $"/{bucket}?policy")).Status);
    }

    [Fact]
    public async Task Ownership_controls_can_be_read_changed_and_removed()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = bucket, OwnershipControls = new OwnershipControls { Rules = [new OwnershipControlsRule { ObjectOwnership = ObjectOwnership.BucketOwnerPreferred }] } });
        Assert.Equal(ObjectOwnership.BucketOwnerPreferred, Assert.Single((await s3.GetBucketOwnershipControlsAsync(new GetBucketOwnershipControlsRequest { BucketName = bucket })).OwnershipControls.Rules).ObjectOwnership);
        await s3.DeleteBucketOwnershipControlsAsync(new DeleteBucketOwnershipControlsRequest { BucketName = bucket });
        var gone = await Raw().SendAsync("GET", $"/{bucket}?ownershipControls");
        Assert.Equal(404, gone.Status);
        Assert.Contains("OwnershipControlsNotFoundError", gone.Text);
        var bad = await Raw().SendAsync("PUT", $"/{bucket}?ownershipControls", body: "<OwnershipControls><Rule><ObjectOwnership>Everyone</ObjectOwnership></Rule></OwnershipControls>"u8.ToArray());
        Assert.Equal(400, bad.Status);
    }

    [Fact]
    public async Task Bucket_tags_round_trip_are_validated_and_removable()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var absent = await Raw().SendAsync("GET", $"/{bucket}?tagging");
        Assert.Equal(404, absent.Status);
        Assert.Contains("NoSuchTagSet", absent.Text);
        await s3.PutBucketTaggingAsync(new PutBucketTaggingRequest { BucketName = bucket, TagSet = [new Tag { Key = "env", Value = "test" }, new Tag { Key = "team", Value = "core" }] });
        var got = (await s3.GetBucketTaggingAsync(new GetBucketTaggingRequest { BucketName = bucket })).TagSet;
        Assert.Equal(["env", "team"], got.Select(t => t.Key));
        var duplicate = await Raw().SendAsync("PUT", $"/{bucket}?tagging", body: "<Tagging><TagSet><Tag><Key>a</Key><Value>1</Value></Tag><Tag><Key>a</Key><Value>2</Value></Tag></TagSet></Tagging>"u8.ToArray());
        Assert.Equal(400, duplicate.Status);
        var reserved = await Raw().SendAsync("PUT", $"/{bucket}?tagging", body: "<Tagging><TagSet><Tag><Key>aws:x</Key><Value>1</Value></Tag></TagSet></Tagging>"u8.ToArray());
        Assert.Equal(400, reserved.Status);
        await s3.DeleteBucketTaggingAsync(new DeleteBucketTaggingRequest { BucketName = bucket });
        Assert.Equal(404, (await Raw().SendAsync("GET", $"/{bucket}?tagging")).Status);
    }

    [Fact]
    public async Task Object_tags_replace_as_a_set_and_can_be_deleted()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "x", TagSet = [new Tag { Key = "a", Value = "1" }] });
        await s3.PutObjectTaggingAsync(new PutObjectTaggingRequest { BucketName = bucket, Key = "k", Tagging = new Tagging { TagSet = [new Tag { Key = "b", Value = "2" }, new Tag { Key = "c", Value = "3" }] } });
        Assert.Equal(["b", "c"], (await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k" })).Tagging.Select(t => t.Key));
        Assert.Equal(2, (await s3.GetObjectAsync(bucket, "k")).TagCount);
        await s3.DeleteObjectTaggingAsync(new DeleteObjectTaggingRequest { BucketName = bucket, Key = "k" });
        Assert.Empty((await s3.GetObjectTaggingAsync(new GetObjectTaggingRequest { BucketName = bucket, Key = "k" })).Tagging ?? []);
        var many = string.Concat(Enumerable.Range(0, 11).Select(i => $"<Tag><Key>k{i}</Key><Value>v</Value></Tag>"));
        var tooMany = await Raw().SendAsync("PUT", $"/{bucket}/k?tagging", body: System.Text.Encoding.UTF8.GetBytes($"<Tagging><TagSet>{many}</TagSet></Tagging>"));
        Assert.Equal(400, tooMany.Status);
        var missing = await Raw().SendAsync("PUT", $"/{bucket}/absent?tagging", body: "<Tagging><TagSet/></Tagging>"u8.ToArray());
        Assert.Equal(404, missing.Status);
    }

    [Fact]
    public async Task Bucket_encryption_is_read_validated_and_removable()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var none = await Raw().SendAsync("GET", $"/{bucket}?encryption");
        Assert.Equal(200, none.Status);
        Assert.Contains("AES256", none.Text);
        await s3.PutBucketEncryptionAsync(new PutBucketEncryptionRequest
        {
            BucketName = bucket,
            ServerSideEncryptionConfiguration = new ServerSideEncryptionConfiguration { ServerSideEncryptionRules = [new ServerSideEncryptionRule { ServerSideEncryptionByDefault = new ServerSideEncryptionByDefault { ServerSideEncryptionAlgorithm = ServerSideEncryptionMethod.AES256 } }] },
        });
        var got = await s3.GetBucketEncryptionAsync(new GetBucketEncryptionRequest { BucketName = bucket });
        Assert.Equal(ServerSideEncryptionMethod.AES256, Assert.Single(got.ServerSideEncryptionConfiguration.ServerSideEncryptionRules).ServerSideEncryptionByDefault.ServerSideEncryptionAlgorithm);
        var bad = await Raw().SendAsync("PUT", $"/{bucket}?encryption", body: "<ServerSideEncryptionConfiguration><Rule><ApplyServerSideEncryptionByDefault><SSEAlgorithm>ROT13</SSEAlgorithm></ApplyServerSideEncryptionByDefault></Rule></ServerSideEncryptionConfiguration>"u8.ToArray());
        Assert.Equal(400, bad.Status);
        var put = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "x", ContentBody = "x", ServerSideEncryptionMethod = ServerSideEncryptionMethod.FindValue("ROT13") }));
        Assert.Equal("InvalidArgument", put.ErrorCode);
        var customer = await Raw().SendAsync("PUT", $"/{bucket}/c", body: [1], headers: new() { ["x-amz-server-side-encryption-customer-algorithm"] = "AES256" });
        Assert.Equal(501, customer.Status);
        await s3.DeleteBucketEncryptionAsync(new DeleteBucketEncryptionRequest { BucketName = bucket });
        var after = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "after", ContentBody = "x" });
        Assert.Equal(ServerSideEncryptionMethod.AES256, after.ServerSideEncryptionMethod);
    }
}
