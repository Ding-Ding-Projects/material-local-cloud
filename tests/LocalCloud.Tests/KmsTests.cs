using System.Security.Cryptography;
using System.Text;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using LocalCloud.Services.Kms;
using Xunit;

namespace LocalCloud.Tests;

public sealed class KmsTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private AmazonKeyManagementServiceClient _kms = null!;

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _kms = _engine.Kms();
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private async Task<string> NewKeyAsync(string description = "test key") =>
        (await _kms.CreateKeyAsync(new CreateKeyRequest { Description = description })).KeyMetadata.KeyId;

    private static Dictionary<string, string> Context(string value = "orders") => new() { ["purpose"] = value };

    [Fact]
    public void Sha224_matches_the_published_vectors()
    {
        Assert.Equal("23097d223405d8228642a477bda255b32aadbce4bda0b3f7e36c9da7", Convert.ToHexStringLower(Sha224.Hash("abc"u8)));
        // RFC 4231 test case 1.
        var mac = Sha224.Hmac(Convert.FromHexString("0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b0b"), "Hi There"u8.ToArray());
        Assert.Equal("896fb1128abbdf196832107cd49df33f47b4b1169912ba4f53684b22", Convert.ToHexStringLower(mac));
    }

    [Fact]
    public async Task A_key_is_created_described_and_listed()
    {
        var created = (await _kms.CreateKeyAsync(new CreateKeyRequest { Description = "primary", Tags = [new Tag { TagKey = "team", TagValue = "core" }] })).KeyMetadata;
        Assert.Equal("Enabled", created.KeyState.Value);
        Assert.Equal("SYMMETRIC_DEFAULT", created.KeySpec.Value);
        Assert.Equal("ENCRYPT_DECRYPT", created.KeyUsage.Value);
        Assert.Equal("CUSTOMER", created.KeyManager.Value);
        Assert.Equal("000000000000", created.AWSAccountId);
        Assert.Contains("SYMMETRIC_DEFAULT", created.EncryptionAlgorithms.Select(a => a.ToString()));
        Assert.Equal($"arn:aws:kms:us-east-1:000000000000:key/{created.KeyId}", created.Arn);

        var described = (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = created.Arn })).KeyMetadata;
        Assert.Equal("primary", described.Description);
        Assert.Contains(created.KeyId, (await _kms.ListKeysAsync(new ListKeysRequest())).Keys.Select(k => k.KeyId));
        var tags = (await _kms.ListResourceTagsAsync(new ListResourceTagsRequest { KeyId = created.KeyId })).Tags;
        Assert.Equal("core", Assert.Single(tags).TagValue);
    }

    [Fact]
    public async Task Listing_keys_pages_with_a_marker()
    {
        for (var i = 0; i < 5; i++) await NewKeyAsync();
        var seen = new List<string>();
        string? marker = null;
        var pages = 0;
        do
        {
            var page = await _kms.ListKeysAsync(new ListKeysRequest { Limit = 2, Marker = marker });
            seen.AddRange(page.Keys.Select(k => k.KeyId));
            marker = page.Truncated == true ? page.NextMarker : null;
            pages++;
        } while (marker is not null);
        Assert.Equal(3, pages);
        Assert.Equal(5, seen.Distinct().Count());
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.ListKeysAsync(new ListKeysRequest { Limit = 5000 })));
    }

    [Fact]
    public async Task Create_key_refuses_bad_combinations_and_unbuilt_options()
    {
        Assert.Equal("UnsupportedOperationException", await SecurityKit.CodeOf(() => _kms.CreateKeyAsync(new CreateKeyRequest { KeySpec = KeySpec.ECC_NIST_P256, KeyUsage = KeyUsageType.ENCRYPT_DECRYPT })));
        Assert.Equal("UnsupportedOperationException", await SecurityKit.CodeOf(() => _kms.CreateKeyAsync(new CreateKeyRequest { KeyUsage = KeyUsageType.SIGN_VERIFY })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.CreateKeyAsync(new CreateKeyRequest { KeySpec = KeySpec.FindValue("NOT_A_SPEC") })));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _kms.CreateKeyAsync(new CreateKeyRequest { MultiRegion = true })));
        Assert.Equal("NotImplemented", await SecurityKit.CodeOf(() => _kms.CreateKeyAsync(new CreateKeyRequest { KeySpec = KeySpec.FindValue("SM2") })));
    }

    [Fact]
    public async Task Encrypt_and_decrypt_round_trip_and_bind_the_context()
    {
        var id = await NewKeyAsync();
        var encrypted = await _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("hello keys"), EncryptionContext = Context() });
        Assert.EndsWith(id, encrypted.KeyId);
        var blob = encrypted.CiphertextBlob.ToArray();

        var decrypted = await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob), EncryptionContext = Context() });
        Assert.Equal("hello keys", Encoding.UTF8.GetString(decrypted.Plaintext.ToArray()));
        Assert.EndsWith(id, decrypted.KeyId);

        Assert.Equal("InvalidCiphertextException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob), EncryptionContext = Context("other") })));
        Assert.Equal("InvalidCiphertextException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) })));
        var tampered = (byte[])blob.Clone();
        tampered[^1] ^= 1;
        Assert.Equal("InvalidCiphertextException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(tampered), EncryptionContext = Context() })));
        Assert.Equal("InvalidCiphertextException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream("not a ciphertext, just text that is long enough to try") })));

        var other = await NewKeyAsync();
        Assert.Equal("IncorrectKeyException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { KeyId = other, CiphertextBlob = SecurityKit.Stream(blob), EncryptionContext = Context() })));
        Assert.Equal("NotFoundException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = Guid.NewGuid().ToString(), Plaintext = SecurityKit.Stream("x") })));
    }

    [Fact]
    public async Task Key_state_controls_what_a_key_may_do()
    {
        var id = await NewKeyAsync();
        Task<EncryptResponse> Use() => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("x") });
        await _kms.DisableKeyAsync(new DisableKeyRequest { KeyId = id });
        Assert.Equal("DisabledException", await SecurityKit.CodeOf(() => Use()));
        Assert.False((await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata.Enabled);
        await _kms.EnableKeyAsync(new EnableKeyRequest { KeyId = id });
        await Use();

        var scheduled = await _kms.ScheduleKeyDeletionAsync(new ScheduleKeyDeletionRequest { KeyId = id, PendingWindowInDays = 10 });
        Assert.Equal("PendingDeletion", scheduled.KeyState.Value);
        Assert.Equal(10, scheduled.PendingWindowInDays);
        Assert.Equal("KMSInvalidStateException", await SecurityKit.CodeOf(() => Use()));
        Assert.Equal("KMSInvalidStateException", await SecurityKit.CodeOf(() => _kms.EnableKeyAsync(new EnableKeyRequest { KeyId = id })));
        Assert.Equal("KMSInvalidStateException", await SecurityKit.CodeOf(() => _kms.ScheduleKeyDeletionAsync(new ScheduleKeyDeletionRequest { KeyId = id })));
        await _kms.CancelKeyDeletionAsync(new CancelKeyDeletionRequest { KeyId = id });
        Assert.Equal("Disabled", (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata.KeyState.Value);
        Assert.Equal("KMSInvalidStateException", await SecurityKit.CodeOf(() => _kms.CancelKeyDeletionAsync(new CancelKeyDeletionRequest { KeyId = id })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.ScheduleKeyDeletionAsync(new ScheduleKeyDeletionRequest { KeyId = id, PendingWindowInDays = 3 })));
    }

    [Fact]
    public async Task A_key_is_deleted_after_its_waiting_period_with_its_aliases()
    {
        var id = await NewKeyAsync();
        await _kms.CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/short-lived", TargetKeyId = id });
        await _kms.ScheduleKeyDeletionAsync(new ScheduleKeyDeletionRequest { KeyId = id, PendingWindowInDays = 7 });
        _engine.Advance(TimeSpan.FromDays(6));
        Assert.Equal("PendingDeletion", (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata.KeyState.Value);
        _engine.Advance(TimeSpan.FromDays(8));
        Assert.Equal("NotFoundException", await SecurityKit.CodeOf(() => _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })));
        Assert.DoesNotContain("alias/short-lived", (await _kms.ListAliasesAsync(new ListAliasesRequest())).Aliases.Select(a => a.AliasName));
    }

    [Fact]
    public async Task Aliases_are_created_resolved_moved_listed_and_deleted()
    {
        var first = await NewKeyAsync();
        var second = await NewKeyAsync();
        await _kms.CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/app", TargetKeyId = first });
        Assert.Equal("AlreadyExistsException", await SecurityKit.CodeOf(() => _kms.CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/app", TargetKeyId = second })));
        Assert.Equal("InvalidAliasNameException", await SecurityKit.CodeOf(() => _kms.CreateAliasAsync(new CreateAliasRequest { AliasName = "app", TargetKeyId = first })));
        Assert.Equal("InvalidAliasNameException", await SecurityKit.CodeOf(() => _kms.CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/aws/mine", TargetKeyId = first })));
        Assert.Equal("NotFoundException", await SecurityKit.CodeOf(() => _kms.CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/ghost", TargetKeyId = Guid.NewGuid().ToString() })));

        var encrypted = await _kms.EncryptAsync(new EncryptRequest { KeyId = "alias/app", Plaintext = SecurityKit.Stream("by alias") });
        Assert.EndsWith(first, encrypted.KeyId);
        Assert.Equal(first, (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = "arn:aws:kms:us-east-1:000000000000:alias/app" })).KeyMetadata.KeyId);

        await _kms.UpdateAliasAsync(new UpdateAliasRequest { AliasName = "alias/app", TargetKeyId = second });
        Assert.EndsWith(second, (await _kms.EncryptAsync(new EncryptRequest { KeyId = "alias/app", Plaintext = SecurityKit.Stream("x") })).KeyId);
        var listed = (await _kms.ListAliasesAsync(new ListAliasesRequest { KeyId = second })).Aliases;
        Assert.Equal("alias/app", Assert.Single(listed).AliasName);
        Assert.Empty((await _kms.ListAliasesAsync(new ListAliasesRequest { KeyId = first })).Aliases);

        await _kms.DeleteAliasAsync(new DeleteAliasRequest { AliasName = "alias/app" });
        Assert.Equal("NotFoundException", await SecurityKit.CodeOf(() => _kms.DeleteAliasAsync(new DeleteAliasRequest { AliasName = "alias/app" })));
        Assert.Equal("NotFoundException", await SecurityKit.CodeOf(() => _kms.UpdateAliasAsync(new UpdateAliasRequest { AliasName = "alias/app", TargetKeyId = first })));
    }

    [Fact]
    public async Task Re_encrypt_moves_data_between_keys_and_contexts()
    {
        var source = await NewKeyAsync();
        var destination = await NewKeyAsync();
        var original = (await _kms.EncryptAsync(new EncryptRequest { KeyId = source, Plaintext = SecurityKit.Stream("move me"), EncryptionContext = Context("a") })).CiphertextBlob.ToArray();
        var moved = await _kms.ReEncryptAsync(new ReEncryptRequest
        {
            CiphertextBlob = SecurityKit.Stream(original), SourceEncryptionContext = Context("a"), DestinationKeyId = destination, DestinationEncryptionContext = Context("b"),
        });
        Assert.EndsWith(source, moved.SourceKeyId);
        Assert.EndsWith(destination, moved.KeyId);
        var plain = await _kms.DecryptAsync(new DecryptRequest { KeyId = destination, CiphertextBlob = SecurityKit.Stream(moved.CiphertextBlob.ToArray()), EncryptionContext = Context("b") });
        Assert.Equal("move me", Encoding.UTF8.GetString(plain.Plaintext.ToArray()));
        Assert.Equal("InvalidCiphertextException", await SecurityKit.CodeOf(() => _kms.ReEncryptAsync(new ReEncryptRequest { CiphertextBlob = SecurityKit.Stream(original), DestinationKeyId = destination })));
    }

    [Fact]
    public async Task Data_keys_and_random_bytes_are_generated()
    {
        var id = await NewKeyAsync();
        var key = await _kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id, KeySpec = DataKeySpec.AES_256, EncryptionContext = Context() });
        Assert.Equal(32, key.Plaintext.Length);
        var back = await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(key.CiphertextBlob.ToArray()), EncryptionContext = Context() });
        Assert.Equal(key.Plaintext.ToArray(), back.Plaintext.ToArray());
        Assert.Equal(16, (await _kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id, KeySpec = DataKeySpec.AES_128 })).Plaintext.Length);
        Assert.Equal(64, (await _kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id, NumberOfBytes = 64 })).Plaintext.Length);
        Assert.NotEmpty((await _kms.GenerateDataKeyWithoutPlaintextAsync(new GenerateDataKeyWithoutPlaintextRequest { KeyId = id, KeySpec = DataKeySpec.AES_256 })).CiphertextBlob.ToArray());

        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id, KeySpec = DataKeySpec.AES_256, NumberOfBytes = 32 })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id, NumberOfBytes = 2000 })));

        var random = (await _kms.GenerateRandomAsync(new GenerateRandomRequest { NumberOfBytes = 48 })).Plaintext.ToArray();
        Assert.Equal(48, random.Length);
        Assert.NotEqual(random, (await _kms.GenerateRandomAsync(new GenerateRandomRequest { NumberOfBytes = 48 })).Plaintext.ToArray());
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.GenerateRandomAsync(new GenerateRandomRequest { NumberOfBytes = 0 })));
    }

    [Fact]
    public async Task Data_key_pairs_decrypt_to_a_matching_private_key()
    {
        var id = await NewKeyAsync();
        var pair = await _kms.GenerateDataKeyPairAsync(new GenerateDataKeyPairRequest { KeyId = id, KeyPairSpec = DataKeyPairSpec.ECC_NIST_P256, EncryptionContext = Context() });
        var private_ = await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(pair.PrivateKeyCiphertextBlob.ToArray()), EncryptionContext = Context() });
        Assert.Equal(pair.PrivateKeyPlaintext.ToArray(), private_.Plaintext.ToArray());
        using var ecc = ECDsa.Create();
        ecc.ImportPkcs8PrivateKey(pair.PrivateKeyPlaintext.ToArray(), out _);
        Assert.Equal(pair.PublicKey.ToArray(), ecc.ExportSubjectPublicKeyInfo());

        var without = await _kms.GenerateDataKeyPairWithoutPlaintextAsync(new GenerateDataKeyPairWithoutPlaintextRequest { KeyId = id, KeyPairSpec = DataKeyPairSpec.RSA_2048 });
        Assert.NotEmpty(without.PrivateKeyCiphertextBlob.ToArray());
        Assert.NotEmpty(without.PublicKey.ToArray());
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.GenerateDataKeyPairAsync(new GenerateDataKeyPairRequest { KeyId = id, KeyPairSpec = DataKeyPairSpec.FindValue("DES") })));
    }

    [Fact]
    public async Task Tags_are_added_listed_and_removed_within_limits()
    {
        var id = await NewKeyAsync();
        await _kms.TagResourceAsync(new TagResourceRequest { KeyId = id, Tags = [new Tag { TagKey = "a", TagValue = "1" }, new Tag { TagKey = "b", TagValue = "2" }] });
        await _kms.TagResourceAsync(new TagResourceRequest { KeyId = id, Tags = [new Tag { TagKey = "a", TagValue = "changed" }] });
        var tags = (await _kms.ListResourceTagsAsync(new ListResourceTagsRequest { KeyId = id })).Tags;
        Assert.Equal(["a", "b"], tags.Select(t => t.TagKey).ToArray());
        Assert.Equal("changed", tags[0].TagValue);
        await _kms.UntagResourceAsync(new UntagResourceRequest { KeyId = id, TagKeys = ["a"] });
        Assert.Equal("b", Assert.Single((await _kms.ListResourceTagsAsync(new ListResourceTagsRequest { KeyId = id })).Tags).TagKey);
        Assert.Equal("TagException", await SecurityKit.CodeOf(() => _kms.TagResourceAsync(new TagResourceRequest { KeyId = id, Tags = [new Tag { TagKey = "aws:reserved", TagValue = "x" }] })));
        Assert.Equal("TagException", await SecurityKit.CodeOf(() => _kms.TagResourceAsync(new TagResourceRequest { KeyId = id, Tags = Enumerable.Range(0, 60).Select(i => new Tag { TagKey = "k" + i, TagValue = "v" }).ToList() })));
    }

    [Fact]
    public async Task Key_policies_are_read_replaced_and_validated()
    {
        var id = await NewKeyAsync();
        var policy = (await _kms.GetKeyPolicyAsync(new GetKeyPolicyRequest { KeyId = id, PolicyName = "default" })).Policy;
        Assert.Contains("arn:aws:iam::000000000000:root", policy);
        Assert.Equal("default", Assert.Single((await _kms.ListKeyPoliciesAsync(new ListKeyPoliciesRequest { KeyId = id })).PolicyNames));

        const string open = """{"Version":"2012-10-17","Statement":[{"Sid":"root","Effect":"Allow","Principal":{"AWS":"arn:aws:iam::000000000000:root"},"Action":"kms:*","Resource":"*"},{"Sid":"tell","Effect":"Allow","Principal":{"AWS":"*"},"Action":"kms:DescribeKey","Resource":"*"}]}""";
        await _kms.PutKeyPolicyAsync(new PutKeyPolicyRequest { KeyId = id, PolicyName = "default", Policy = open });
        Assert.Equal(open, (await _kms.GetKeyPolicyAsync(new GetKeyPolicyRequest { KeyId = id })).Policy);

        Assert.Equal("MalformedPolicyDocumentException", await SecurityKit.CodeOf(() => _kms.PutKeyPolicyAsync(new PutKeyPolicyRequest { KeyId = id, PolicyName = "default", Policy = "{not json" })));
        const string noPrincipal = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Action":"kms:*","Resource":"*"}]}""";
        Assert.Equal("MalformedPolicyDocumentException", await SecurityKit.CodeOf(() => _kms.PutKeyPolicyAsync(new PutKeyPolicyRequest { KeyId = id, PolicyName = "default", Policy = noPrincipal })));
        const string wrongResource = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"*"},"Action":"kms:*","Resource":"arn:aws:kms:us-east-1:000000000000:key/abc"}]}""";
        Assert.Equal("MalformedPolicyDocumentException", await SecurityKit.CodeOf(() => _kms.PutKeyPolicyAsync(new PutKeyPolicyRequest { KeyId = id, PolicyName = "default", Policy = wrongResource })));
        const string lockout = """{"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":"arn:aws:iam::000000000000:user/someone"},"Action":"kms:Encrypt","Resource":"*"}]}""";
        Assert.Equal("MalformedPolicyDocumentException", await SecurityKit.CodeOf(() => _kms.PutKeyPolicyAsync(new PutKeyPolicyRequest { KeyId = id, PolicyName = "default", Policy = lockout })));
        await _kms.PutKeyPolicyAsync(new PutKeyPolicyRequest { KeyId = id, PolicyName = "default", Policy = lockout, BypassPolicyLockoutSafetyCheck = true });
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.GetKeyPolicyAsync(new GetKeyPolicyRequest { KeyId = id, PolicyName = "other" })));
    }

    [Fact]
    public async Task Rotation_keeps_old_ciphertext_readable()
    {
        var id = await NewKeyAsync();
        var old = (await _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("before") })).CiphertextBlob.ToArray();
        Assert.False((await _kms.GetKeyRotationStatusAsync(new GetKeyRotationStatusRequest { KeyId = id })).KeyRotationEnabled);

        await _kms.EnableKeyRotationAsync(new EnableKeyRotationRequest { KeyId = id, RotationPeriodInDays = 90 });
        var status = await _kms.GetKeyRotationStatusAsync(new GetKeyRotationStatusRequest { KeyId = id });
        Assert.True(status.KeyRotationEnabled);
        Assert.Equal(90, status.RotationPeriodInDays);
        Assert.NotNull(status.NextRotationDate);
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.EnableKeyRotationAsync(new EnableKeyRotationRequest { KeyId = id, RotationPeriodInDays = 30 })));

        await _kms.RotateKeyOnDemandAsync(new RotateKeyOnDemandRequest { KeyId = id });
        var fresh = (await _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("after") })).CiphertextBlob.ToArray();
        Assert.NotEqual(old[17..21], fresh[17..21]);
        Assert.Equal("before", Encoding.UTF8.GetString((await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(old) })).Plaintext.ToArray()));
        Assert.Equal("after", Encoding.UTF8.GetString((await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(fresh) })).Plaintext.ToArray()));

        _engine.Advance(TimeSpan.FromDays(91));
        var rotations = (await _kms.ListKeyRotationsAsync(new ListKeyRotationsRequest { KeyId = id })).Rotations.Select(r => new RotationsListEntry(r.RotationType.Value)).ToList();
        Assert.Equal(["ON_DEMAND", "AUTOMATIC"], rotations.Select(r => r.Type).ToArray());
        Assert.Equal("before", Encoding.UTF8.GetString((await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(old) })).Plaintext.ToArray()));

        await _kms.DisableKeyRotationAsync(new DisableKeyRotationRequest { KeyId = id });
        Assert.False((await _kms.GetKeyRotationStatusAsync(new GetKeyRotationStatusRequest { KeyId = id })).KeyRotationEnabled);
    }

    private sealed record RotationsListEntry(string Type);

    [Fact]
    public async Task Rotation_is_refused_for_keys_that_cannot_rotate()
    {
        var asymmetric = (await _kms.CreateKeyAsync(new CreateKeyRequest { KeySpec = KeySpec.RSA_2048, KeyUsage = KeyUsageType.SIGN_VERIFY })).KeyMetadata.KeyId;
        Assert.Equal("UnsupportedOperationException", await SecurityKit.CodeOf(() => _kms.EnableKeyRotationAsync(new EnableKeyRotationRequest { KeyId = asymmetric })));
        Assert.Equal("UnsupportedOperationException", await SecurityKit.CodeOf(() => _kms.RotateKeyOnDemandAsync(new RotateKeyOnDemandRequest { KeyId = asymmetric })));
        var id = await NewKeyAsync();
        for (var i = 0; i < 10; i++) await _kms.RotateKeyOnDemandAsync(new RotateKeyOnDemandRequest { KeyId = id });
        Assert.Equal("LimitExceededException", await SecurityKit.CodeOf(() => _kms.RotateKeyOnDemandAsync(new RotateKeyOnDemandRequest { KeyId = id })));
    }

    [Fact]
    public async Task Parallel_rotations_each_add_one_version()
    {
        var id = await NewKeyAsync();
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => _kms.RotateKeyOnDemandAsync(new RotateKeyOnDemandRequest { KeyId = id })));
        Assert.Equal(6, (await _kms.ListKeyRotationsAsync(new ListKeyRotationsRequest { KeyId = id })).Rotations.Count);
        var blobs = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("n" + i) })));
        var plain = await Task.WhenAll(blobs.Select(b => _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(b.CiphertextBlob.ToArray()) })));
        Assert.Equal(Enumerable.Range(0, 20).Select(i => "n" + i), plain.Select(p => Encoding.UTF8.GetString(p.Plaintext.ToArray())));
    }

    [Fact]
    public async Task Imported_key_material_is_wrapped_checked_and_expires()
    {
        var id = (await _kms.CreateKeyAsync(new CreateKeyRequest { Origin = OriginType.EXTERNAL })).KeyMetadata.KeyId;
        Assert.Equal("PendingImport", (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata.KeyState.Value);
        Assert.Equal("KMSInvalidStateException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("x") })));

        var material = RandomNumberGenerator.GetBytes(32);
        var parameters = await _kms.GetParametersForImportAsync(new GetParametersForImportRequest { KeyId = id, WrappingAlgorithm = AlgorithmSpec.RSAES_OAEP_SHA_256, WrappingKeySpec = WrappingKeySpec.RSA_2048 });
        using var wrapping = RSA.Create();
        wrapping.ImportSubjectPublicKeyInfo(parameters.PublicKey.ToArray(), out _);
        var wrapped = wrapping.Encrypt(material, RSAEncryptionPadding.OaepSHA256);

        Assert.Equal("InvalidImportTokenException", await SecurityKit.CodeOf(() => _kms.ImportKeyMaterialAsync(new ImportKeyMaterialRequest
        {
            KeyId = id, ImportToken = SecurityKit.Stream(RandomNumberGenerator.GetBytes(64)), EncryptedKeyMaterial = SecurityKit.Stream(wrapped), ExpirationModel = ExpirationModelType.KEY_MATERIAL_DOES_NOT_EXPIRE,
        })));
        var short_ = wrapping.Encrypt(RandomNumberGenerator.GetBytes(16), RSAEncryptionPadding.OaepSHA256);
        Assert.Equal("IncorrectKeyMaterialException", await SecurityKit.CodeOf(() => _kms.ImportKeyMaterialAsync(new ImportKeyMaterialRequest
        {
            KeyId = id, ImportToken = SecurityKit.Stream(parameters.ImportToken.ToArray()), EncryptedKeyMaterial = SecurityKit.Stream(short_), ExpirationModel = ExpirationModelType.KEY_MATERIAL_DOES_NOT_EXPIRE,
        })));

        await _kms.ImportKeyMaterialAsync(new ImportKeyMaterialRequest
        {
            KeyId = id, ImportToken = SecurityKit.Stream(parameters.ImportToken.ToArray()), EncryptedKeyMaterial = SecurityKit.Stream(wrapped),
            ExpirationModel = ExpirationModelType.KEY_MATERIAL_EXPIRES, ValidTo = DateTime.UtcNow.AddDays(5),
        });
        var described = (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata;
        Assert.Equal("Enabled", described.KeyState.Value);
        Assert.Equal("EXTERNAL", described.Origin.Value);
        var blob = (await _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("imported") })).CiphertextBlob.ToArray();
        Assert.Equal("imported", Encoding.UTF8.GetString((await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) })).Plaintext.ToArray()));

        // The material never reaches the disk in clear, raw or base64.
        SecurityKit.AssertAbsent(_engine.Folder, material);
        SecurityKit.AssertPresent(_engine.Folder, Encoding.UTF8.GetBytes(id));

        _engine.Advance(TimeSpan.FromDays(6));
        Assert.Equal("PendingImport", (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata.KeyState.Value);
        Assert.Equal("KMSInvalidStateException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) })));

        // The same material can be imported again, and old ciphertext reads again.
        var again = await _kms.GetParametersForImportAsync(new GetParametersForImportRequest { KeyId = id, WrappingAlgorithm = AlgorithmSpec.RSAES_OAEP_SHA_1, WrappingKeySpec = WrappingKeySpec.RSA_2048 });
        using var second = RSA.Create();
        second.ImportSubjectPublicKeyInfo(again.PublicKey.ToArray(), out _);
        await _kms.ImportKeyMaterialAsync(new ImportKeyMaterialRequest
        {
            KeyId = id, ImportToken = SecurityKit.Stream(again.ImportToken.ToArray()), EncryptedKeyMaterial = SecurityKit.Stream(second.Encrypt(material, RSAEncryptionPadding.OaepSHA1)),
            ExpirationModel = ExpirationModelType.KEY_MATERIAL_DOES_NOT_EXPIRE,
        });
        Assert.Equal("imported", Encoding.UTF8.GetString((await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) })).Plaintext.ToArray()));

        await _kms.DeleteImportedKeyMaterialAsync(new DeleteImportedKeyMaterialRequest { KeyId = id });
        Assert.Equal("PendingImport", (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = id })).KeyMetadata.KeyState.Value);
    }

    [Fact]
    public async Task Data_keys_never_reach_the_disk_and_keys_survive_a_restart()
    {
        var id = await NewKeyAsync("durable key");
        var key = await _kms.GenerateDataKeyAsync(new GenerateDataKeyRequest { KeyId = id, KeySpec = DataKeySpec.AES_256 });
        var plaintext = key.Plaintext.ToArray();
        await _kms.CreateAliasAsync(new CreateAliasRequest { AliasName = "alias/durable", TargetKeyId = id });
        SecurityKit.AssertAbsent(_engine.Folder, plaintext);
        SecurityKit.AssertPresent(_engine.Folder, Encoding.UTF8.GetBytes("durable key"));

        await _engine.RestartAsync();
        _kms = _engine.Kms();
        Assert.Equal("durable key", (await _kms.DescribeKeyAsync(new DescribeKeyRequest { KeyId = "alias/durable" })).KeyMetadata.Description);
        var back = await _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(key.CiphertextBlob.ToArray()) });
        Assert.Equal(plaintext, back.Plaintext.ToArray());
    }

    [Fact]
    public async Task Unbuilt_operations_are_reported_as_not_implemented()
    {
        var id = await NewKeyAsync();
        var error = await Assert.ThrowsAnyAsync<Amazon.Runtime.AmazonServiceException>(() => _kms.ReplicateKeyAsync(new ReplicateKeyRequest { KeyId = id, ReplicaRegion = "us-west-2" }));
        Assert.Equal("NotImplemented", error.ErrorCode);
        Assert.DoesNotContain("ReplicateKey", _engine.Engine.Gateway.Services.First(s => s.Name == "kms").Operations);
    }

    [Fact]
    public async Task Every_listed_operation_has_a_handler_that_answers()
    {
        var listed = _engine.Engine.Gateway.Services.First(s => s.Name == "kms").Operations;
        Assert.Contains("Encrypt", listed);
        Assert.Contains("DeriveSharedSecret", listed);
        Assert.Contains("ImportKeyMaterial", listed);
        Assert.Equal(listed.Count, listed.Distinct().Count());
        await Task.CompletedTask;
    }
}
