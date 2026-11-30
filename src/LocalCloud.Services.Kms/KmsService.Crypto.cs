using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Kms;

public sealed partial class KmsService
{
    private static readonly string[] PairSpecs = [.. KmsSpecs.Rsa, .. KmsSpecs.Ecc];

    private JsonObject Encrypt(AwsContext c)
    {
        var plaintext = Blob(c, "Plaintext", 1, 4096);
        var context = ContextOf(c.Json);
        var algorithm = c.Json.Text("EncryptionAlgorithm");
        var key = Use(c, Required(c, "KeyId"), "Encrypt", context);
        CheckUsable(key);
        DryRun(c);
        var blob = EncryptWith(key, plaintext, context, algorithm);
        return new JsonObject { ["CiphertextBlob"] = B64(blob), ["KeyId"] = key.Arn, ["EncryptionAlgorithm"] = algorithm ?? "SYMMETRIC_DEFAULT" };
    }

    private (byte[] Plaintext, KeyEntity Key, string Algorithm) DecryptCore(AwsContext c, byte[] blob, string? given, string? algorithm, IReadOnlyDictionary<string, string> context, string op)
    {
        // An RSA ciphertext is random bytes, so one in 256 starts with the format byte. The algorithm tells the two shapes apart.
        var rsa = algorithm is "RSAES_OAEP_SHA_1" or "RSAES_OAEP_SHA_256";
        var headerId = "";
        var version = 0;
        var header = !rsa && KmsCrypto.TryHeader(blob, out headerId, out version);
        KeyEntity key;
        if (header)
        {
            key = Load(Locate(c.AccountId, c.Region, given ?? headerId));
            if (key.Id != headerId) throw new AwsException("IncorrectKeyException", "The key in the request is not the key that encrypted this ciphertext.");
        }
        else
        {
            if (given is null) throw new AwsException("InvalidCiphertextException", "The ciphertext is not valid.");
            key = Load(Locate(c.AccountId, c.Region, given));
        }
        AuthorizeKey(c, key, op, context);
        CheckUsable(key);
        if (key.Usage != "ENCRYPT_DECRYPT") throw Usage($"{key.Arn} key usage is {key.Usage}, which does not allow decryption.");
        if (KmsSpecs.IsSymmetric(key.Spec))
        {
            if (!header) throw new AwsException("InvalidCiphertextException", "The ciphertext is not valid.");
            if (algorithm is not (null or "SYMMETRIC_DEFAULT")) throw Usage($"The algorithm {algorithm} does not match the key spec.");
            return (KmsCrypto.OpenCiphertext(Material(key, version), blob, context), key, "SYMMETRIC_DEFAULT");
        }
        if (algorithm is null or "SYMMETRIC_DEFAULT") throw Usage("An asymmetric key needs an RSAES_OAEP encryption algorithm.");
        if (context.Count > 0) throw Usage("An encryption context cannot be used with an asymmetric key.");
        return (KmsCrypto.RsaDecrypt(Material(key, 1), algorithm, blob), key, algorithm);
    }

    private JsonObject Decrypt(AwsContext c)
    {
        var blob = Blob(c, "CiphertextBlob", 1, 6144);
        var context = ContextOf(c.Json);
        var (plain, key, algorithm) = DecryptCore(c, blob, c.Json.Text("KeyId"), c.Json.Text("EncryptionAlgorithm"), context, "Decrypt");
        DryRun(c);
        return new JsonObject { ["Plaintext"] = B64(plain), ["KeyId"] = key.Arn, ["EncryptionAlgorithm"] = algorithm };
    }

    private JsonObject ReEncrypt(AwsContext c)
    {
        var blob = Blob(c, "CiphertextBlob", 1, 6144);
        var from = ContextOf(c.Json, "SourceEncryptionContext");
        var to = ContextOf(c.Json, "DestinationEncryptionContext");
        var (plain, source, sourceAlgorithm) = DecryptCore(c, blob, c.Json.Text("SourceKeyId"), c.Json.Text("SourceEncryptionAlgorithm"), from, "ReEncryptFrom");
        var destination = Use(c, Required(c, "DestinationKeyId"), "ReEncryptTo", to);
        CheckUsable(destination);
        DryRun(c);
        var algorithm = c.Json.Text("DestinationEncryptionAlgorithm");
        var result = EncryptWith(destination, plain, to, algorithm);
        return new JsonObject
        {
            ["CiphertextBlob"] = B64(result), ["SourceKeyId"] = source.Arn, ["KeyId"] = destination.Arn,
            ["SourceEncryptionAlgorithm"] = sourceAlgorithm, ["DestinationEncryptionAlgorithm"] = algorithm ?? "SYMMETRIC_DEFAULT",
        };
    }

    private KeyEntity SymmetricForData(AwsContext c, string op, IReadOnlyDictionary<string, string> context)
    {
        var key = Use(c, Required(c, "KeyId"), op, context);
        CheckUsable(key);
        if (!KmsSpecs.IsSymmetric(key.Spec) || key.Usage != "ENCRYPT_DECRYPT") throw Usage($"{key.Arn} is not a symmetric encryption key.");
        return key;
    }

    private JsonObject DataKey(AwsContext c, bool withPlaintext)
    {
        var context = ContextOf(c.Json);
        var spec = c.Json.Text("KeySpec");
        var count = c.Json.Number("NumberOfBytes");
        if ((spec is null) == (count is null)) throw AwsException.Invalid("Specify exactly one of KeySpec and NumberOfBytes.");
        var length = spec switch
        {
            "AES_128" => 16,
            "AES_256" => 32,
            null when count is >= 1 and <= 1024 => (int)count.Value,
            null => throw AwsException.Invalid("NumberOfBytes must be between 1 and 1024."),
            _ => throw AwsException.Invalid($"KeySpec {spec} is not valid."),
        };
        var key = SymmetricForData(c, withPlaintext ? "GenerateDataKey" : "GenerateDataKeyWithoutPlaintext", context);
        DryRun(c);
        var data = RandomNumberGenerator.GetBytes(length);
        var result = new JsonObject { ["CiphertextBlob"] = B64(EncryptWith(key, data, context, null)), ["KeyId"] = key.Arn };
        if (withPlaintext) result["Plaintext"] = B64(data);
        return result;
    }

    private JsonObject DataKeyPair(AwsContext c, bool withPlaintext)
    {
        var context = ContextOf(c.Json);
        var spec = Required(c, "KeyPairSpec");
        if (!PairSpecs.Contains(spec)) throw AwsException.Invalid($"KeyPairSpec {spec} is not valid.");
        var key = SymmetricForData(c, withPlaintext ? "GenerateDataKeyPair" : "GenerateDataKeyPairWithoutPlaintext", context);
        DryRun(c);
        var (priv, pub) = KmsCrypto.NewAsymmetric(spec);
        var result = new JsonObject
        {
            ["PrivateKeyCiphertextBlob"] = B64(EncryptWith(key, priv, context, null)), ["PublicKey"] = B64(pub), ["KeyId"] = key.Arn, ["KeyPairSpec"] = spec,
        };
        if (withPlaintext) result["PrivateKeyPlaintext"] = B64(priv);
        return result;
    }

    private JsonObject GenerateRandom(AwsContext c)
    {
        if (c.Json.Text("CustomKeyStoreId") is not null) throw AwsException.NotBuilt("kms", "GenerateRandom with a custom key store");
        var count = c.Json.Number("NumberOfBytes") ?? throw AwsException.Invalid("NumberOfBytes is required.");
        if (count is < 1 or > 1024) throw AwsException.Invalid("NumberOfBytes must be between 1 and 1024.");
        c.Authorize("kms:GenerateRandom", "*");
        return new JsonObject { ["Plaintext"] = B64(RandomNumberGenerator.GetBytes((int)count)) };
    }

    private KeyEntity ForSigning(AwsContext c, string op, string algorithm)
    {
        var key = Use(c, Required(c, "KeyId"), op);
        CheckUsable(key);
        if (key.Usage != "SIGN_VERIFY") throw Usage($"{key.Arn} key usage is {key.Usage}, which does not allow signing.");
        if (!KmsSpecs.Signing(key.Spec, key.Usage).Contains(algorithm)) throw Usage($"The signing algorithm {algorithm} is not valid for key spec {key.Spec}.");
        return key;
    }

    private static string MessageType(AwsContext c) => c.Json.Text("MessageType") is "DIGEST" ? "DIGEST" : c.Json.Text("MessageType") is null or "RAW" ? "RAW" : throw AwsException.Invalid("MessageType must be RAW or DIGEST.");

    private JsonObject Sign(AwsContext c)
    {
        var message = Blob(c, "Message", 1, 4096);
        var algorithm = Required(c, "SigningAlgorithm");
        var type = MessageType(c);
        var key = ForSigning(c, "Sign", algorithm);
        DryRun(c);
        var signature = KmsCrypto.Sign(key.Spec, Material(key, 1), algorithm, type == "DIGEST", message);
        return new JsonObject { ["KeyId"] = key.Arn, ["Signature"] = B64(signature), ["SigningAlgorithm"] = algorithm };
    }

    private JsonObject Verify(AwsContext c)
    {
        var message = Blob(c, "Message", 1, 4096);
        var signature = Blob(c, "Signature", 1, 6144);
        var algorithm = Required(c, "SigningAlgorithm");
        var type = MessageType(c);
        var key = ForSigning(c, "Verify", algorithm);
        DryRun(c);
        if (!KmsCrypto.Verify(key.Spec, Convert.FromBase64String(key.PublicKey!), algorithm, type == "DIGEST", message, signature))
            throw new AwsException("KMSInvalidSignatureException", "The signature verification failed.");
        return new JsonObject { ["KeyId"] = key.Arn, ["SignatureValid"] = true, ["SigningAlgorithm"] = algorithm };
    }

    private KeyEntity ForMac(AwsContext c, string op, string algorithm)
    {
        var key = Use(c, Required(c, "KeyId"), op);
        CheckUsable(key);
        if (key.Usage != "GENERATE_VERIFY_MAC") throw Usage($"{key.Arn} key usage is {key.Usage}, which does not allow MAC operations.");
        if (!KmsSpecs.Mac(key.Spec).Contains(algorithm)) throw Usage($"The MAC algorithm {algorithm} is not valid for key spec {key.Spec}.");
        return key;
    }

    private JsonObject GenerateMac(AwsContext c)
    {
        var message = Blob(c, "Message", 1, 4096);
        var algorithm = Required(c, "MacAlgorithm");
        var key = ForMac(c, "GenerateMac", algorithm);
        DryRun(c);
        return new JsonObject { ["Mac"] = B64(KmsCrypto.Mac(algorithm, Material(key, 1), message)), ["MacAlgorithm"] = algorithm, ["KeyId"] = key.Arn };
    }

    private JsonObject VerifyMac(AwsContext c)
    {
        var message = Blob(c, "Message", 1, 4096);
        var mac = Blob(c, "Mac", 1, 6144);
        var algorithm = Required(c, "MacAlgorithm");
        var key = ForMac(c, "VerifyMac", algorithm);
        DryRun(c);
        var expected = KmsCrypto.Mac(algorithm, Material(key, 1), message);
        if (!CryptographicOperations.FixedTimeEquals(expected, mac)) throw new AwsException("KMSInvalidMacException", "The MAC verification failed.");
        return new JsonObject { ["KeyId"] = key.Arn, ["MacValid"] = true, ["MacAlgorithm"] = algorithm };
    }

    private JsonObject GetPublicKey(AwsContext c)
    {
        var key = Use(c, Required(c, "KeyId"), "GetPublicKey");
        CheckUsable(key);
        if (key.PublicKey is null) throw Unsupported($"{key.Arn} has no public key.");
        DryRun(c);
        var json = new JsonObject
        {
            ["KeyId"] = key.Arn, ["PublicKey"] = key.PublicKey, ["CustomerMasterKeySpec"] = key.Spec, ["KeySpec"] = key.Spec, ["KeyUsage"] = key.Usage,
        };
        if (KmsSpecs.Encryption(key.Spec, key.Usage) is { Length: > 0 } enc) json["EncryptionAlgorithms"] = Array(enc);
        if (KmsSpecs.Signing(key.Spec, key.Usage) is { Length: > 0 } sig) json["SigningAlgorithms"] = Array(sig);
        if (KmsSpecs.Agreement(key.Spec, key.Usage) is { Length: > 0 } agree) json["KeyAgreementAlgorithms"] = Array(agree);
        return json;
    }

    private JsonObject DeriveSharedSecret(AwsContext c)
    {
        var algorithm = Required(c, "KeyAgreementAlgorithm");
        if (algorithm != "ECDH") throw AwsException.Invalid("KeyAgreementAlgorithm must be ECDH.");
        var peer = Blob(c, "PublicKey", 1, 2048);
        var key = Use(c, Required(c, "KeyId"), "DeriveSharedSecret");
        CheckUsable(key);
        if (key.Usage != "KEY_AGREEMENT") throw Usage($"{key.Arn} key usage is {key.Usage}, which does not allow key agreement.");
        DryRun(c);
        return new JsonObject
        {
            ["KeyId"] = key.Arn, ["SharedSecret"] = B64(KmsCrypto.SharedSecret(Material(key, 1), peer)), ["KeyAgreementAlgorithm"] = algorithm, ["KeyOrigin"] = key.Origin,
        };
    }
}
