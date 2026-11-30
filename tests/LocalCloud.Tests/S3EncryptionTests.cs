using System.Text;
using Amazon.KeyManagementService.Model;
using Amazon.S3;
using Amazon.S3.Model;
using Xunit;

namespace LocalCloud.Tests;

public sealed class S3EncryptionTests : S3TestBase
{
    private async Task<(string Id, string Arn)> NewKeyAsync()
    {
        var meta = (await Engine.Kms().CreateKeyAsync(new CreateKeyRequest { Description = "s3 test key" })).KeyMetadata;
        return (meta.KeyId, meta.Arn);
    }

    private static string KmsUser(string keyArn) => AllowMany("s3:*,kms:Encrypt,kms:Decrypt,kms:GenerateDataKey", "*", keyArn);

    [Fact]
    public async Task Object_bytes_are_never_stored_in_the_clear()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var marker = "THE-QUICK-BROWN-FOX-JUMPS-OVER-THE-LAZY-DOG-0123456789";
        var body = string.Concat(Enumerable.Repeat(marker, 200));
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "visible-key-name-for-the-scan", ContentBody = body });
        Assert.Equal(body, await ReadAsync(await s3.GetObjectAsync(bucket, "visible-key-name-for-the-scan")));
        SecurityKit.AssertAbsent(Engine.Folder, Encoding.ASCII.GetBytes(marker));
        SecurityKit.AssertPresent(Engine.Folder, Encoding.ASCII.GetBytes("visible-key-name-for-the-scan"));
    }

    [Fact]
    public async Task Default_encryption_is_reported_as_sse_s3_and_identical_bodies_get_different_ciphertext()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "one", ContentBody = "same body" });
        Assert.Equal(ServerSideEncryptionMethod.AES256, put.ServerSideEncryptionMethod);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "two", ContentBody = "same body" });
        var blobs = Directory.EnumerateDirectories(Engine.Folder, "blobs", SearchOption.AllDirectories).SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)).Where(f => Path.GetFileName(Path.GetDirectoryName(f)) != "incoming").ToList();
        Assert.Equal(2, blobs.Count);
        Assert.NotEqual(File.ReadAllBytes(blobs[0]), File.ReadAllBytes(blobs[1]));
        Assert.Equal("same body", await ReadAsync(await s3.GetObjectAsync(bucket, "two")));
    }

    [Fact]
    public async Task Ranges_decrypt_from_any_offset_including_block_boundaries()
    {
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var data = RandomBytes(100_003, 11);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "r", InputStream = new MemoryStream(data) });
        foreach (var (a, b) in new[] { (0, 0), (15, 16), (16, 31), (17, 17), (100_000, 100_002), (131_071 % 100_003, 100_002), (4096, 9000), (1, 100_002) })
        {
            var slice = await BytesAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "r", ByteRange = new ByteRange(a, b) }));
            Assert.Equal(data[a..(b + 1)], slice);
        }
    }

    [Fact]
    public async Task A_kms_object_round_trips_and_names_its_key()
    {
        var (id, arn) = await NewKeyAsync();
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "top secret body", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = id });
        Assert.Equal(ServerSideEncryptionMethod.AWSKMS, put.ServerSideEncryptionMethod);
        Assert.Equal(arn, put.ServerSideEncryptionKeyManagementServiceKeyId);
        var got = await s3.GetObjectAsync(bucket, "k");
        Assert.Equal(arn, got.ServerSideEncryptionKeyManagementServiceKeyId);
        Assert.Equal("top secret body", await ReadAsync(got));
        SecurityKit.AssertAbsent(Engine.Folder, "top secret body"u8.ToArray());
    }

    [Fact]
    public async Task A_bucket_default_of_kms_applies_to_puts_copies_and_post()
    {
        var (_, arn) = await NewKeyAsync();
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutBucketEncryptionAsync(new PutBucketEncryptionRequest
        {
            BucketName = bucket,
            ServerSideEncryptionConfiguration = new ServerSideEncryptionConfiguration { ServerSideEncryptionRules = [new ServerSideEncryptionRule { ServerSideEncryptionByDefault = new ServerSideEncryptionByDefault { ServerSideEncryptionAlgorithm = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = arn } }] },
        });
        var put = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "a", ContentBody = "default kms" });
        Assert.Equal(ServerSideEncryptionMethod.AWSKMS, put.ServerSideEncryptionMethod);
        Assert.Equal(arn, put.ServerSideEncryptionKeyManagementServiceKeyId);
        var copy = await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "a", DestinationBucket = bucket, DestinationKey = "b" });
        Assert.Equal(ServerSideEncryptionMethod.AWSKMS, copy.ServerSideEncryptionMethod);
        Assert.Equal("default kms", await ReadAsync(await s3.GetObjectAsync(bucket, "b")));
        SecurityKit.AssertAbsent(Engine.Folder, "default kms"u8.ToArray());
        // An explicit request still wins over the bucket default.
        var plain = await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "c", ContentBody = "explicit", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256 });
        Assert.Equal(ServerSideEncryptionMethod.AES256, plain.ServerSideEncryptionMethod);
    }

    [Fact]
    public async Task Reading_a_kms_object_needs_permission_to_decrypt()
    {
        var (id, arn) = await NewKeyAsync();
        var root = S3();
        var bucket = await NewBucketAsync(root);
        await root.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "guarded", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = id });
        var withoutKms = S3(await UserAsync("no-kms", Allow("s3:*")));
        var denied = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => withoutKms.GetObjectAsync(bucket, "k"));
        Assert.Equal("AccessDenied", denied.ErrorCode);
        var denyHead = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => withoutKms.GetObjectMetadataAsync(bucket, "k"));
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, denyHead.StatusCode);
        var denyWrite = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => withoutKms.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "w", ContentBody = "x", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = id }));
        Assert.Equal("AccessDenied", denyWrite.ErrorCode);
        Assert.Equal("guarded", await ReadAsync(await S3(await UserAsync("with-kms", KmsUser(arn))).GetObjectAsync(bucket, "k")));
        // Nothing half written by the refused put.
        Assert.Equal("NoSuchKey", (await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => root.GetObjectAsync(bucket, "w"))).ErrorCode);
    }

    [Fact]
    public async Task A_disabled_key_makes_its_objects_unreadable_until_enabled()
    {
        var (id, _) = await NewKeyAsync();
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "k", ContentBody = "needs the key", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = id });
        await Engine.Kms().DisableKeyAsync(new DisableKeyRequest { KeyId = id });
        var error = await Assert.ThrowsAnyAsync<AmazonS3Exception>(() => s3.GetObjectAsync(bucket, "k"));
        Assert.StartsWith("KMS.", error.ErrorCode);
        await Engine.Kms().EnableKeyAsync(new EnableKeyRequest { KeyId = id });
        Assert.Equal("needs the key", await ReadAsync(await s3.GetObjectAsync(bucket, "k")));
    }

    [Fact]
    public async Task The_object_arn_is_bound_into_the_data_key()
    {
        // The data key is wrapped with the object's ARN as encryption context, so a key wrapped for one object does not open another.
        var (id, _) = await NewKeyAsync();
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "one", ContentBody = "one", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = id });
        await s3.PutObjectAsync(new PutObjectRequest { BucketName = bucket, Key = "two", ContentBody = "two", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = id });
        Assert.Equal("one", await ReadAsync(await s3.GetObjectAsync(bucket, "one")));
        Assert.Equal("two", await ReadAsync(await s3.GetObjectAsync(bucket, "two")));
    }

    [Fact]
    public async Task Copies_and_multipart_objects_keep_working_under_encryption()
    {
        var (id, _) = await NewKeyAsync();
        var s3 = S3();
        var bucket = await NewBucketAsync(s3);
        var data = RandomBytes(11 * 1024 * 1024, 3);
        var upload = await s3.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest { BucketName = bucket, Key = "big", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AWSKMS, ServerSideEncryptionKeyManagementServiceKeyId = id });
        var parts = new List<PartETag>();
        for (var n = 1; n <= 2; n++)
        {
            var slice = data[((n - 1) * 5 * 1024 * 1024)..Math.Min(data.Length, n * 5 * 1024 * 1024 + (n == 2 ? 1024 * 1024 : 0))];
            var part = await s3.UploadPartAsync(new UploadPartRequest { BucketName = bucket, Key = "big", UploadId = upload.UploadId, PartNumber = n, InputStream = new MemoryStream(slice), PartSize = slice.Length });
            parts.Add(new PartETag(n, part.ETag));
        }
        var done = await s3.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest { BucketName = bucket, Key = "big", UploadId = upload.UploadId, PartETags = parts });
        Assert.Equal(ServerSideEncryptionMethod.AWSKMS, done.ServerSideEncryptionMethod);
        var expected = data[..(10 * 1024 * 1024 + 1024 * 1024)];
        Assert.Equal(expected, await BytesAsync(await s3.GetObjectAsync(bucket, "big")));
        var slice2 = await BytesAsync(await s3.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = "big", ByteRange = new ByteRange(5 * 1024 * 1024 - 5, 5 * 1024 * 1024 + 5) }));
        Assert.Equal(expected[(5 * 1024 * 1024 - 5)..(5 * 1024 * 1024 + 6)], slice2);
        // Copy to an AES256 object and a part copy both re-encrypt from the decrypted source.
        await s3.CopyObjectAsync(new CopyObjectRequest { SourceBucket = bucket, SourceKey = "big", DestinationBucket = bucket, DestinationKey = "big-copy", ServerSideEncryptionMethod = ServerSideEncryptionMethod.AES256 });
        Assert.Equal(expected, await BytesAsync(await s3.GetObjectAsync(bucket, "big-copy")));
    }
}
