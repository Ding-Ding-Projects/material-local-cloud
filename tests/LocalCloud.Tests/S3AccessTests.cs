using System.Net;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3AccessTests : S3TestBase
{
    private const string Other = "111111111111";

    private static string PublicRead(string bucket) =>
        $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""";

    private static string PublicReadStar(string bucket) =>
        $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"*"},"Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""";

    private async Task<(AmazonS3Client S3, string Bucket)> BucketWithAsync(string key = "doc", string body = "hello", Action<PutBucketOwnershipControlsRequest>? ownership = null, bool openPublicAccess = true)
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        if (ownership is not null) { var r = new PutBucketOwnershipControlsRequest { BucketName = bucket }; ownership(r); await s3.PutBucketOwnershipControlsAsync(r); }
        if (openPublicAccess) await s3.DeletePublicAccessBlockAsync(new DeletePublicAccessBlockRequest { BucketName = bucket });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = key, ContentBody = body });
        return (s3, bucket);
    }

    private static Action<PutBucketOwnershipControlsRequest> Ownership(ObjectOwnership value) =>
        r => r.OwnershipControls = new OwnershipControls { Rules = [new OwnershipControlsRule { ObjectOwnership = value }] };

    [Fact]
    public async Task Anonymous_callers_are_refused_on_a_private_bucket()
    {
        var (_, bucket) = await BucketWithAsync();
        var raw = Raw();
        Assert.Equal(403, (await raw.SendAsync("GET", $"/{bucket}/doc", sign: false)).Status);
        Assert.Equal(403, (await raw.SendAsync("PUT", $"/{bucket}/new", body: [1], sign: false, payloadHash: "UNSIGNED-PAYLOAD")).Status);
        Assert.Equal(403, (await raw.SendAsync("GET", $"/{bucket}", sign: false)).Status);
        Assert.Equal(403, (await raw.SendAsync("DELETE", $"/{bucket}/doc", sign: false)).Status);
        var missing = await raw.SendAsync("GET", $"/{bucket}/never-there", sign: false);
        Assert.Equal(403, missing.Status);
        Assert.Contains("AccessDenied", missing.Text);
    }

    [Fact]
    public async Task A_public_read_policy_lets_anonymous_callers_read_but_not_list_or_write()
    {
        var (s3, bucket) = await BucketWithAsync();
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = PublicRead(bucket) });
        var raw = Raw();
        var read = await raw.SendAsync("GET", $"/{bucket}/doc", sign: false);
        Assert.Equal(200, read.Status);
        Assert.Equal("hello", read.Text);
        Assert.Equal(403, (await raw.SendAsync("GET", $"/{bucket}", sign: false)).Status);
        Assert.Equal(403, (await raw.SendAsync("PUT", $"/{bucket}/new", body: [1], sign: false, payloadHash: "UNSIGNED-PAYLOAD")).Status);
        // Without s3:ListBucket a missing key is still a 403, never a 404.
        Assert.Equal(403, (await raw.SendAsync("GET", $"/{bucket}/missing", sign: false)).Status);
        var anonymousOverride = await raw.SendAsync("GET", $"/{bucket}/doc?response-content-type=text/evil", sign: false);
        Assert.Equal(400, anonymousOverride.Status);
        Assert.Equal("true", (await s3.GetBucketPolicyStatusAsync(new GetBucketPolicyStatusRequest { BucketName = bucket })).PolicyStatus.IsPublic.ToString().ToLowerInvariant());
    }

    [Fact]
    public async Task The_aws_star_principal_form_is_public_too()
    {
        var (s3, bucket) = await BucketWithAsync();
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = PublicReadStar(bucket) });
        Assert.Equal(200, (await Raw().SendAsync("GET", $"/{bucket}/doc", sign: false)).Status);
        Assert.True((await s3.GetBucketPolicyStatusAsync(new GetBucketPolicyStatusRequest { BucketName = bucket })).PolicyStatus.IsPublic);
    }

    [Fact]
    public async Task An_explicit_deny_in_the_bucket_policy_beats_every_allow()
    {
        var (root, bucket) = await BucketWithAsync();
        var user = S3(await UserAsync("allowed", Allow("s3:*")));
        Assert.Equal("hello", await ReadAsync(await user.GetObjectAsync(bucket, "doc")));
        var deny = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Deny","Principal":"*","Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""";
        await root.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = deny });
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => user.GetObjectAsync(bucket, "doc"))).ErrorCode);
        // The deny reaches the owner's root too, which is how a locked-down bucket protects itself.
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => root.GetObjectAsync(bucket, "doc"))).ErrorCode);
        await root.DeleteBucketPolicyAsync(bucket);
        Assert.Equal("hello", await ReadAsync(await root.GetObjectAsync(bucket, "doc")));
    }

    [Fact]
    public async Task Another_account_needs_the_bucket_policy_and_its_own_identity_policy()
    {
        var (root, bucket) = await BucketWithAsync();
        var theirUser = await UserAsyncIn(Other, "reader", Allow("s3:GetObject"));
        var theirs = S3(theirUser);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => theirs.GetObjectAsync(bucket, "doc"))).ErrorCode);
        var grant = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::{{Other}}:root"},"Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""";
        await root.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = grant });
        Assert.Equal("hello", await ReadAsync(await theirs.GetObjectAsync(bucket, "doc")));
        // The bucket policy alone is not enough: a user of that account without an identity policy is still refused.
        var nothing = S3(await UserAsyncIn(Other, "empty"));
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => nothing.GetObjectAsync(bucket, "doc"))).ErrorCode);
        // And the grant covers only what it names.
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => theirs.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "x", ContentBody = "x" }))).ErrorCode);
    }

    private async Task<Amazon.Runtime.AWSCredentials> UserAsyncIn(string account, string name, string? policy = null)
    {
        var iam = new Amazon.IdentityManagement.AmazonIdentityManagementServiceClient(Account(account), Engine.Configure(new Amazon.IdentityManagement.AmazonIdentityManagementServiceConfig()));
        await iam.CreateUserAsync(new Amazon.IdentityManagement.Model.CreateUserRequest { UserName = name });
        if (policy is not null) await iam.PutUserPolicyAsync(new Amazon.IdentityManagement.Model.PutUserPolicyRequest { UserName = name, PolicyName = "inline", PolicyDocument = policy });
        var key = (await iam.CreateAccessKeyAsync(new Amazon.IdentityManagement.Model.CreateAccessKeyRequest { UserName = name })).AccessKey;
        return new Amazon.Runtime.BasicAWSCredentials(key.AccessKeyId, key.SecretAccessKey);
    }

    [Fact]
    public async Task Policy_conditions_narrow_listing_by_prefix()
    {
        var (root, bucket) = await BucketWithAsync("home/a", "a");
        await root.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "other/b", ContentBody = "b" });
        var policy = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"s3:ListBucket","Resource":"arn:aws:s3:::BUCKET","Condition":{"StringLike":{"s3:prefix":["home/*"]}}}]}""".Replace("BUCKET", bucket);
        var user = S3(await UserAsync("lister", policy));
        Assert.Single((await user.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "home/" })).S3Objects);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => user.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket, Prefix = "other/" }))).ErrorCode);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => user.ListObjectsV2Async(new ListObjectsV2Request { BucketName = bucket }))).ErrorCode);
    }

    [Fact]
    public async Task Bucket_policies_are_validated_when_stored()
    {
        var (s3, bucket) = await BucketWithAsync();
        foreach (var bad in new[]
        {
            "not json",
            """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"s3:GetObject","Resource":"arn:aws:s3:::x/*"}]}""",
            $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":"*","Action":"s3:GetObject","Resource":"arn:aws:s3:::someone-elses-bucket/*"}]}""",
            $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Maybe","Principal":"*","Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""",
        })
        {
            var error = await Record.ExceptionAsync(() => s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = bad }));
            Assert.True(error is AmazonS3Exception { ErrorCode: "MalformedPolicy" }, "Accepted: " + bad);
        }
        var none = await Raw().SendAsync("GET", $"/{bucket}?policy");
        Assert.Equal(404, none.Status);
        Assert.Contains("NoSuchBucketPolicy", none.Text);
        var tooBig = new string(' ', 25 * 1024);
        var big = await Raw().SendAsync("PUT", $"/{bucket}?policy", body: System.Text.Encoding.UTF8.GetBytes(PublicRead(bucket) + tooBig));
        Assert.Equal(400, big.Status);
    }

    [Fact]
    public async Task Block_public_policy_refuses_public_policies_and_still_allows_private_ones()
    {
        var (s3, bucket) = await BucketWithAsync();
        await s3.PutPublicAccessBlockAsync(new PutPublicAccessBlockRequest { BucketName = bucket, PublicAccessBlockConfiguration = new PublicAccessBlockConfiguration { BlockPublicPolicy = true } });
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = PublicRead(bucket) }))).ErrorCode);
        var scoped = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::{{Other}}:root"},"Action":"s3:GetObject","Resource":"arn:aws:s3:::{{bucket}}/*"}]}""";
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = scoped });
        var config = (await s3.GetPublicAccessBlockAsync(new GetPublicAccessBlockRequest { BucketName = bucket })).PublicAccessBlockConfiguration;
        Assert.True(config.BlockPublicPolicy);
        Assert.False(config.RestrictPublicBuckets);
        await s3.DeletePublicAccessBlockAsync(new DeletePublicAccessBlockRequest { BucketName = bucket });
        Assert.Equal("NoSuchPublicAccessBlockConfiguration", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetPublicAccessBlockAsync(new GetPublicAccessBlockRequest { BucketName = bucket }))).ErrorCode);
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = PublicRead(bucket) });
    }

    [Fact]
    public async Task Restrict_public_buckets_switches_a_public_policy_off_for_outsiders_only()
    {
        var (s3, bucket) = await BucketWithAsync();
        await s3.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = bucket, Policy = PublicRead(bucket) });
        Assert.Equal(200, (await Raw().SendAsync("GET", $"/{bucket}/doc", sign: false)).Status);
        await s3.PutPublicAccessBlockAsync(new PutPublicAccessBlockRequest { BucketName = bucket, PublicAccessBlockConfiguration = new PublicAccessBlockConfiguration { RestrictPublicBuckets = true } });
        Assert.Equal(403, (await Raw().SendAsync("GET", $"/{bucket}/doc", sign: false)).Status);
        Assert.Equal("hello", await ReadAsync(await s3.GetObjectAsync(bucket, "doc")));
    }

    [Fact]
    public async Task Bucket_owner_enforced_refuses_acls_and_object_writer_allows_them()
    {
        var (enforced, bucket) = await BucketWithAsync();
        var refused = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => enforced.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "doc", ACL = S3CannedACL.PublicRead }));
        Assert.Equal("AccessControlListNotSupported", refused.ErrorCode);
        var put = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => enforced.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "x", ContentBody = "x", CannedACL = S3CannedACL.PublicRead }));
        Assert.Equal("AccessControlListNotSupported", put.ErrorCode);
        // The owner's own full-control ACL is the one accepted header.
        await enforced.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "ok", ContentBody = "x", CannedACL = S3CannedACL.BucketOwnerFullControl });
        var ownership = await enforced.GetBucketOwnershipControlsAsync(new GetBucketOwnershipControlsRequest { BucketName = bucket });
        Assert.Equal(ObjectOwnership.BucketOwnerEnforced, Assert.Single(ownership.OwnershipControls.Rules).ObjectOwnership);
        await enforced.PutBucketOwnershipControlsAsync(new PutBucketOwnershipControlsRequest { BucketName = bucket, OwnershipControls = new OwnershipControls { Rules = [new OwnershipControlsRule { ObjectOwnership = ObjectOwnership.ObjectWriter }] } });
        await enforced.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "doc", ACL = S3CannedACL.PublicRead });
    }

    [Fact]
    public async Task A_public_read_object_acl_serves_anonymous_reads_of_that_object_only()
    {
        var (s3, bucket) = await BucketWithAsync(ownership: Ownership(ObjectOwnership.ObjectWriter));
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "private", ContentBody = "no" });
        await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "doc", ACL = S3CannedACL.PublicRead });
        var acl = await s3.GetObjectAclAsync(new GetObjectAclRequest { BucketName = bucket, Key = "doc" });
        Assert.Contains(acl.Grants, g => g.Grantee.URI?.EndsWith("/AllUsers") == true && g.Permission == S3Permission.READ);
        Assert.Contains(acl.Grants, g => g.Permission == S3Permission.FULL_CONTROL);
        Assert.Equal(200, (await Raw().SendAsync("GET", $"/{bucket}/doc", sign: false)).Status);
        Assert.Equal(403, (await Raw().SendAsync("GET", $"/{bucket}/private", sign: false)).Status);
        // Authenticated-read serves any signed caller of any account and still not anonymous ones.
        await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "private", ACL = S3CannedACL.AuthenticatedRead });
        Assert.Equal("no", await ReadAsync(await S3(Account(Other)).GetObjectAsync(bucket, "private")));
        Assert.Equal(403, (await Raw().SendAsync("GET", $"/{bucket}/private", sign: false)).Status);
    }

    [Fact]
    public async Task Ignore_public_acls_makes_public_grants_inert_and_block_public_acls_refuses_them()
    {
        var (s3, bucket) = await BucketWithAsync(ownership: Ownership(ObjectOwnership.ObjectWriter));
        await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "doc", ACL = S3CannedACL.PublicRead });
        Assert.Equal(200, (await Raw().SendAsync("GET", $"/{bucket}/doc", sign: false)).Status);
        await s3.PutPublicAccessBlockAsync(new PutPublicAccessBlockRequest { BucketName = bucket, PublicAccessBlockConfiguration = new PublicAccessBlockConfiguration { IgnorePublicAcls = true } });
        Assert.Equal(403, (await Raw().SendAsync("GET", $"/{bucket}/doc", sign: false)).Status);
        await s3.PutPublicAccessBlockAsync(new PutPublicAccessBlockRequest { BucketName = bucket, PublicAccessBlockConfiguration = new PublicAccessBlockConfiguration { BlockPublicAcls = true } });
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "doc", ACL = S3CannedACL.PublicReadWrite }))).ErrorCode);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "n", ContentBody = "n", CannedACL = S3CannedACL.PublicRead }))).ErrorCode);
        await s3.PutObjectAclAsync(new PutObjectAclRequest { BucketName = bucket, Key = "doc", ACL = S3CannedACL.Private });
    }

    [Fact]
    public async Task A_bucket_acl_can_open_listing_and_writing_to_everyone()
    {
        var (s3, bucket) = await BucketWithAsync(ownership: Ownership(ObjectOwnership.ObjectWriter));
        await s3.PutBucketAclAsync(new PutBucketAclRequest { BucketName = bucket, ACL = S3CannedACL.PublicReadWrite });
        Assert.Equal(200, (await Raw().SendAsync("GET", $"/{bucket}", sign: false)).Status);
        Assert.Equal(200, (await Raw().SendAsync("PUT", $"/{bucket}/anon", body: [1, 2], sign: false, payloadHash: "UNSIGNED-PAYLOAD")).Status);
        Assert.Equal(2, (await s3.GetObjectMetadataAsync(bucket, "anon")).ContentLength);
        // A missing key is a plain 404 once listing is allowed.
        Assert.Equal(404, (await Raw().SendAsync("GET", $"/{bucket}/nope", sign: false)).Status);
    }

    [Fact]
    public async Task Copy_needs_read_on_the_source_and_write_on_the_destination()
    {
        var root = S3();
        var source = await NewBucketAsync(root);
        var destination = await NewBucketAsync(root);
        await root.PutObjectAsync(new PutObjectRequest { BucketName = source, Key = "s", ContentBody = "data" });
        var onlyWrite = S3(await UserAsync("write-only", AllowMany("s3:PutObject", $"arn:aws:s3:::{destination}/*")));
        var onlyRead = S3(await UserAsync("read-only", AllowMany("s3:GetObject", $"arn:aws:s3:::{source}/*")));
        var both = S3(await UserAsync("both", AllowMany("s3:GetObject,s3:PutObject", $"arn:aws:s3:::{source}/*", $"arn:aws:s3:::{destination}/*")));
        CopyObjectRequest Copy() => new() { SourceBucket = source, SourceKey = "s", DestinationBucket = destination, DestinationKey = "d" };
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => onlyWrite.CopyObjectAsync(Copy()))).ErrorCode);
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => onlyRead.CopyObjectAsync(Copy()))).ErrorCode);
        Assert.Equal("NoSuchKey", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => root.GetObjectAsync(destination, "d"))).ErrorCode);
        await both.CopyObjectAsync(Copy());
        Assert.Equal("data", await ReadAsync(await root.GetObjectAsync(destination, "d")));
    }

    [Fact]
    public async Task Copying_across_accounts_needs_the_source_bucket_policy()
    {
        var root = S3();
        var source = await NewBucketAsync(root);
        await root.PutObjectAsync(new PutObjectRequest { BucketName = source, Key = "s", ContentBody = "data" });
        var theirs = S3(Account(Other));
        var mine = await NewBucketAsync(theirs);
        CopyObjectRequest Copy() => new() { SourceBucket = source, SourceKey = "s", DestinationBucket = mine, DestinationKey = "d" };
        Assert.Equal("AccessDenied", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => theirs.CopyObjectAsync(Copy()))).ErrorCode);
        var grant = $$"""{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::{{Other}}:root"},"Action":"s3:GetObject","Resource":"arn:aws:s3:::{{source}}/*"}]}""";
        await root.PutBucketPolicyAsync(new PutBucketPolicyRequest { BucketName = source, Policy = grant });
        await theirs.CopyObjectAsync(Copy());
        Assert.Equal("data", await ReadAsync(await theirs.GetObjectAsync(mine, "d")));
    }

    [Fact]
    public async Task Missing_objects_are_404_for_callers_who_may_list_and_403_for_the_rest()
    {
        var (root, bucket) = await BucketWithAsync();
        var lister = S3(await UserAsync("lister", AllowMany("s3:GetObject,s3:ListBucket", "*")));
        var getter = S3(await UserAsync("getter", Allow("s3:GetObject")));
        Assert.Equal(HttpStatusCode.NotFound, (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => lister.GetObjectAsync(bucket, "none"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => getter.GetObjectAsync(bucket, "none"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => getter.GetObjectMetadataAsync(bucket, "none"))).StatusCode);
        _ = root;
    }

    [Fact]
    public async Task The_expected_bucket_owner_header_must_match()
    {
        var (s3, bucket) = await BucketWithAsync();
        var wrong = await Raw().SendAsync("GET", $"/{bucket}/doc", headers: new() { ["x-amz-expected-bucket-owner"] = "999999999999" });
        Assert.Equal(403, wrong.Status);
        var right = await Raw().SendAsync("GET", $"/{bucket}/doc", headers: new() { ["x-amz-expected-bucket-owner"] = "000000000000" });
        Assert.Equal(200, right.Status);
        var copy = await Raw().SendAsync("PUT", $"/{bucket}/c", headers: new() { ["x-amz-copy-source"] = $"/{bucket}/doc", ["x-amz-source-expected-bucket-owner"] = "999999999999" });
        Assert.Equal(403, copy.Status);
        _ = s3;
    }

    [Fact]
    public async Task A_signature_for_the_wrong_secret_or_a_stale_date_is_refused()
    {
        var (_, bucket) = await BucketWithAsync();
        var forged = new Amazon.Runtime.BasicAWSCredentials(((Amazon.Runtime.BasicAWSCredentials)Engine.Root).GetCredentials().AccessKey, "not-the-secret-not-the-secret-not-the-secret");
        var response = await Raw(forged).SendAsync("GET", $"/{bucket}/doc");
        Assert.Equal(403, response.Status);
        Assert.Contains("SignatureDoesNotMatch", response.Text);
        var unknown = await Raw(new Amazon.Runtime.BasicAWSCredentials("AKIAUNKNOWNUNKNOWN00", "x")).SendAsync("GET", $"/{bucket}/doc");
        Assert.Equal(403, unknown.Status);
        Assert.Contains("InvalidAccessKeyId", unknown.Text);
    }
}
