using System.Security.Cryptography;
using System.Text;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using LocalCloud.Services.Kms;
using Xunit;

namespace LocalCloud.Tests;

public sealed class KmsAsymmetricTests : IAsyncLifetime
{
    private EngineFixture _engine = null!;
    private AmazonKeyManagementServiceClient _kms = null!;

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _kms = _engine.Kms();
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private async Task<string> KeyAsync(KeySpec spec, KeyUsageType usage) =>
        (await _kms.CreateKeyAsync(new CreateKeyRequest { KeySpec = spec, KeyUsage = usage })).KeyMetadata.KeyId;

    private async Task<byte[]> PublicKeyAsync(string id) => (await _kms.GetPublicKeyAsync(new GetPublicKeyRequest { KeyId = id })).PublicKey.ToArray();

    [Theory]
    [InlineData("RSAES_OAEP_SHA_256")]
    [InlineData("RSAES_OAEP_SHA_1")]
    public async Task Rsa_keys_encrypt_and_decrypt_with_oaep(string algorithm)
    {
        var id = await KeyAsync(KeySpec.RSA_2048, KeyUsageType.ENCRYPT_DECRYPT);
        var encrypted = await _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("asymmetric"), EncryptionAlgorithm = EncryptionAlgorithmSpec.FindValue(algorithm) });
        var decrypted = await _kms.DecryptAsync(new DecryptRequest { KeyId = id, CiphertextBlob = SecurityKit.Stream(encrypted.CiphertextBlob.ToArray()), EncryptionAlgorithm = EncryptionAlgorithmSpec.FindValue(algorithm) });
        Assert.Equal("asymmetric", Encoding.UTF8.GetString(decrypted.Plaintext.ToArray()));

        // Anyone holding the public key can produce a ciphertext the service opens.
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(await PublicKeyAsync(id), out _);
        var outside = rsa.Encrypt("from outside"u8.ToArray(), algorithm == "RSAES_OAEP_SHA_1" ? RSAEncryptionPadding.OaepSHA1 : RSAEncryptionPadding.OaepSHA256);
        var opened = await _kms.DecryptAsync(new DecryptRequest { KeyId = id, CiphertextBlob = SecurityKit.Stream(outside), EncryptionAlgorithm = EncryptionAlgorithmSpec.FindValue(algorithm) });
        Assert.Equal("from outside", Encoding.UTF8.GetString(opened.Plaintext.ToArray()));
    }

    [Fact]
    public async Task An_rsa_ciphertext_that_starts_with_the_service_format_byte_still_decrypts()
    {
        // One RSA ciphertext in 256 starts with the byte the service uses for its own symmetric format.
        // That used to make decryption read it as a symmetric ciphertext and fail at random.
        var id = await KeyAsync(KeySpec.RSA_2048, KeyUsageType.ENCRYPT_DECRYPT);
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(await PublicKeyAsync(id), out _);
        byte[]? unlucky = null;
        for (var i = 0; i < 20000 && unlucky is null; i++)
        {
            var candidate = rsa.Encrypt("lucky"u8.ToArray(), RSAEncryptionPadding.OaepSHA1);
            if (candidate[0] == 1) unlucky = candidate;
        }
        Assert.NotNull(unlucky);
        var opened = await _kms.DecryptAsync(new DecryptRequest { KeyId = id, CiphertextBlob = SecurityKit.Stream(unlucky!), EncryptionAlgorithm = EncryptionAlgorithmSpec.RSAES_OAEP_SHA_1 });
        Assert.Equal("lucky", Encoding.UTF8.GetString(opened.Plaintext.ToArray()));
    }

    [Fact]
    public async Task Rsa_encryption_refuses_wrong_use()
    {
        var id = await KeyAsync(KeySpec.RSA_2048, KeyUsageType.ENCRYPT_DECRYPT);
        var other = await KeyAsync(KeySpec.RSA_2048, KeyUsageType.ENCRYPT_DECRYPT);
        var blob = (await _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("x"), EncryptionAlgorithm = EncryptionAlgorithmSpec.RSAES_OAEP_SHA_256 })).CiphertextBlob.ToArray();
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("x") })));
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("x"), EncryptionAlgorithm = EncryptionAlgorithmSpec.RSAES_OAEP_SHA_256, EncryptionContext = new() { ["a"] = "b" } })));
        Assert.Equal("IncorrectKeyException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { KeyId = other, CiphertextBlob = SecurityKit.Stream(blob), EncryptionAlgorithm = EncryptionAlgorithmSpec.RSAES_OAEP_SHA_256 })));
        Assert.Equal("InvalidCiphertextException", await SecurityKit.CodeOf(() => _kms.DecryptAsync(new DecryptRequest { CiphertextBlob = SecurityKit.Stream(blob) })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream(new string('x', 300)), EncryptionAlgorithm = EncryptionAlgorithmSpec.RSAES_OAEP_SHA_256 })));
        var signing = await KeyAsync(KeySpec.RSA_2048, KeyUsageType.SIGN_VERIFY);
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = signing, Plaintext = SecurityKit.Stream("x"), EncryptionAlgorithm = EncryptionAlgorithmSpec.RSAES_OAEP_SHA_256 })));
    }

    [Theory]
    [InlineData("RSASSA_PKCS1_V1_5_SHA_256", "SHA256", false)]
    [InlineData("RSASSA_PKCS1_V1_5_SHA_384", "SHA384", false)]
    [InlineData("RSASSA_PKCS1_V1_5_SHA_512", "SHA512", false)]
    [InlineData("RSASSA_PSS_SHA_256", "SHA256", true)]
    [InlineData("RSASSA_PSS_SHA_384", "SHA384", true)]
    [InlineData("RSASSA_PSS_SHA_512", "SHA512", true)]
    public async Task Rsa_signatures_verify_for_raw_messages_and_digests(string algorithm, string hash, bool pss)
    {
        var id = await KeyAsync(KeySpec.RSA_3072, KeyUsageType.SIGN_VERIFY);
        var message = "sign this"u8.ToArray();
        var name = new HashAlgorithmName(hash);
        var spec = SigningAlgorithmSpec.FindValue(algorithm);
        var raw = await _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream(message), MessageType = MessageType.RAW, SigningAlgorithm = spec });
        Assert.True((await _kms.VerifyAsync(new VerifyRequest { KeyId = id, Message = SecurityKit.Stream(message), MessageType = MessageType.RAW, Signature = SecurityKit.Stream(raw.Signature.ToArray()), SigningAlgorithm = spec })).SignatureValid);

        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(await PublicKeyAsync(id), out _);
        var padding = pss ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
        Assert.True(rsa.VerifyData(message, raw.Signature.ToArray(), name, padding));

        var digest = hash switch { "SHA256" => SHA256.HashData(message), "SHA384" => SHA384.HashData(message), _ => SHA512.HashData(message) };
        var signed = await _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream(digest), MessageType = MessageType.DIGEST, SigningAlgorithm = spec });
        Assert.True(rsa.VerifyHash(digest, signed.Signature.ToArray(), name, padding));
        Assert.True((await _kms.VerifyAsync(new VerifyRequest { KeyId = id, Message = SecurityKit.Stream(digest), MessageType = MessageType.DIGEST, Signature = SecurityKit.Stream(signed.Signature.ToArray()), SigningAlgorithm = spec })).SignatureValid);

        Assert.Equal("KMSInvalidSignatureException", await SecurityKit.CodeOf(() => _kms.VerifyAsync(new VerifyRequest { KeyId = id, Message = SecurityKit.Stream("other"), Signature = SecurityKit.Stream(raw.Signature.ToArray()), SigningAlgorithm = spec })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream("short"), MessageType = MessageType.DIGEST, SigningAlgorithm = spec })));
    }

    [Theory]
    [InlineData("ECC_NIST_P256", "ECDSA_SHA_256", "SHA256")]
    [InlineData("ECC_NIST_P384", "ECDSA_SHA_384", "SHA384")]
    [InlineData("ECC_NIST_P521", "ECDSA_SHA_512", "SHA512")]
    public async Task Ecc_signatures_are_der_encoded_and_verify_outside(string keySpec, string algorithm, string hash)
    {
        var id = await KeyAsync(KeySpec.FindValue(keySpec), KeyUsageType.SIGN_VERIFY);
        var spec = SigningAlgorithmSpec.FindValue(algorithm);
        var message = "ecc message"u8.ToArray();
        var signature = (await _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream(message), SigningAlgorithm = spec })).Signature.ToArray();
        Assert.Equal(0x30, signature[0]);
        using var ecc = ECDsa.Create();
        ecc.ImportSubjectPublicKeyInfo(await PublicKeyAsync(id), out _);
        Assert.True(ecc.VerifyData(message, signature, new HashAlgorithmName(hash), DSASignatureFormat.Rfc3279DerSequence));
        Assert.True((await _kms.VerifyAsync(new VerifyRequest { KeyId = id, Message = SecurityKit.Stream(message), Signature = SecurityKit.Stream(signature), SigningAlgorithm = spec })).SignatureValid);
        var tampered = (byte[])signature.Clone();
        tampered[^1] ^= 1;
        Assert.Equal("KMSInvalidSignatureException", await SecurityKit.CodeOf(() => _kms.VerifyAsync(new VerifyRequest { KeyId = id, Message = SecurityKit.Stream(message), Signature = SecurityKit.Stream(tampered), SigningAlgorithm = spec })));
        var wrong = algorithm == "ECDSA_SHA_256" ? SigningAlgorithmSpec.ECDSA_SHA_384 : SigningAlgorithmSpec.ECDSA_SHA_256;
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(() => _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream(message), SigningAlgorithm = wrong })));
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(() => _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream(message), SigningAlgorithm = SigningAlgorithmSpec.RSASSA_PSS_SHA_256 })));
    }

    [Fact]
    public async Task The_secp256k1_curve_works_where_the_platform_has_it_and_says_so_where_it_does_not()
    {
        string? code = null;
        string? id = null;
        try { id = await KeyAsync(KeySpec.ECC_SECG_P256K1, KeyUsageType.SIGN_VERIFY); }
        catch (Amazon.Runtime.AmazonServiceException e) { code = e.ErrorCode; }
        if (id is null) { Assert.Equal("UnsupportedOperationException", code); return; }
        var message = "k1"u8.ToArray();
        var signature = await _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream(message), SigningAlgorithm = SigningAlgorithmSpec.ECDSA_SHA_256 });
        Assert.True((await _kms.VerifyAsync(new VerifyRequest { KeyId = id, Message = SecurityKit.Stream(message), Signature = SecurityKit.Stream(signature.Signature.ToArray()), SigningAlgorithm = SigningAlgorithmSpec.ECDSA_SHA_256 })).SignatureValid);
    }

    [Fact]
    public async Task The_largest_rsa_size_can_sign()
    {
        var id = await KeyAsync(KeySpec.RSA_4096, KeyUsageType.SIGN_VERIFY);
        var signature = await _kms.SignAsync(new SignRequest { KeyId = id, Message = SecurityKit.Stream("big"), SigningAlgorithm = SigningAlgorithmSpec.RSASSA_PSS_SHA_512 });
        Assert.Equal(512, signature.Signature.Length);
    }

    [Fact]
    public async Task Public_keys_are_returned_only_for_asymmetric_keys()
    {
        var signing = await KeyAsync(KeySpec.ECC_NIST_P256, KeyUsageType.SIGN_VERIFY);
        var response = await _kms.GetPublicKeyAsync(new GetPublicKeyRequest { KeyId = signing });
        Assert.Equal("ECC_NIST_P256", response.KeySpec.Value);
        Assert.Equal(["ECDSA_SHA_256"], response.SigningAlgorithms.Select(a => a.ToString()).ToArray());
        var symmetric = (await _kms.CreateKeyAsync(new CreateKeyRequest())).KeyMetadata.KeyId;
        Assert.Equal("UnsupportedOperationException", await SecurityKit.CodeOf(() => _kms.GetPublicKeyAsync(new GetPublicKeyRequest { KeyId = symmetric })));
    }

    [Theory]
    [InlineData("HMAC_224", "HMAC_SHA_224", 28)]
    [InlineData("HMAC_256", "HMAC_SHA_256", 32)]
    [InlineData("HMAC_384", "HMAC_SHA_384", 48)]
    [InlineData("HMAC_512", "HMAC_SHA_512", 64)]
    public async Task Hmac_keys_generate_and_verify_codes(string keySpec, string algorithm, int size)
    {
        var id = await KeyAsync(KeySpec.FindValue(keySpec), KeyUsageType.GENERATE_VERIFY_MAC);
        var spec = MacAlgorithmSpec.FindValue(algorithm);
        var message = "mac me"u8.ToArray();
        var mac = (await _kms.GenerateMacAsync(new GenerateMacRequest { KeyId = id, Message = SecurityKit.Stream(message), MacAlgorithm = spec })).Mac.ToArray();
        Assert.Equal(size, mac.Length);
        Assert.Equal(mac, (await _kms.GenerateMacAsync(new GenerateMacRequest { KeyId = id, Message = SecurityKit.Stream(message), MacAlgorithm = spec })).Mac.ToArray());
        Assert.True((await _kms.VerifyMacAsync(new VerifyMacRequest { KeyId = id, Message = SecurityKit.Stream(message), Mac = SecurityKit.Stream(mac), MacAlgorithm = spec })).MacValid);
        Assert.Equal("KMSInvalidMacException", await SecurityKit.CodeOf(() => _kms.VerifyMacAsync(new VerifyMacRequest { KeyId = id, Message = SecurityKit.Stream("different"), Mac = SecurityKit.Stream(mac), MacAlgorithm = spec })));
        var wrong = algorithm == "HMAC_SHA_256" ? MacAlgorithmSpec.HMAC_SHA_512 : MacAlgorithmSpec.HMAC_SHA_256;
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(() => _kms.GenerateMacAsync(new GenerateMacRequest { KeyId = id, Message = SecurityKit.Stream(message), MacAlgorithm = wrong })));
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("x") })));
    }

    [Fact]
    public async Task Key_agreement_matches_the_secret_the_other_side_derives()
    {
        var id = await KeyAsync(KeySpec.ECC_NIST_P256, KeyUsageType.KEY_AGREEMENT);
        using var peer = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var response = await _kms.DeriveSharedSecretAsync(new DeriveSharedSecretRequest
        {
            KeyId = id, KeyAgreementAlgorithm = KeyAgreementAlgorithmSpec.ECDH, PublicKey = SecurityKit.Stream(peer.ExportSubjectPublicKeyInfo()),
        });
        using var service = ECDiffieHellman.Create();
        service.ImportSubjectPublicKeyInfo(await PublicKeyAsync(id), out _);
        Assert.Equal(peer.DeriveRawSecretAgreement(service.PublicKey), response.SharedSecret.ToArray());
        Assert.Equal("InvalidKeyUsageException", await SecurityKit.CodeOf(async () => _ = await _kms.DeriveSharedSecretAsync(new DeriveSharedSecretRequest
        {
            KeyId = await KeyAsync(KeySpec.ECC_NIST_P256, KeyUsageType.SIGN_VERIFY), KeyAgreementAlgorithm = KeyAgreementAlgorithmSpec.ECDH, PublicKey = SecurityKit.Stream(peer.ExportSubjectPublicKeyInfo()),
        })));
        Assert.Equal("ValidationException", await SecurityKit.CodeOf(() => _kms.DeriveSharedSecretAsync(new DeriveSharedSecretRequest
        {
            KeyId = id, KeyAgreementAlgorithm = KeyAgreementAlgorithmSpec.ECDH, PublicKey = SecurityKit.Stream(RandomNumberGenerator.GetBytes(40)),
        })));
    }

    [Fact]
    public async Task A_dry_run_authorizes_but_does_nothing()
    {
        var id = (await _kms.CreateKeyAsync(new CreateKeyRequest())).KeyMetadata.KeyId;
        Assert.Equal("DryRunOperationException", await SecurityKit.CodeOf(() => _kms.EncryptAsync(new EncryptRequest { KeyId = id, Plaintext = SecurityKit.Stream("x"), DryRun = true })));
    }
}
