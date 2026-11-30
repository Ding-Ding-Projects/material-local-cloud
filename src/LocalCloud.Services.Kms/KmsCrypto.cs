using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalCloud.Core;

namespace LocalCloud.Services.Kms;

/// <summary>SHA-224, which the platform does not offer. It is SHA-256 with other start values and a shorter result.</summary>
public static class Sha224
{
    private static readonly uint[] K =
    [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
        0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
        0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85, 0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
        0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ];

    public const int Size = 28;
    public const int Block = 64;

    public static byte[] Hash(ReadOnlySpan<byte> data)
    {
        uint[] h = [0xc1059ed8, 0x367cd507, 0x3070dd17, 0xf70e5939, 0xffc00b31, 0x68581511, 0x64f98fa7, 0xbefa4fa4];
        var padded = new byte[(data.Length + 9 + 63) / 64 * 64];
        data.CopyTo(padded);
        padded[data.Length] = 0x80;
        BinaryPrimitives.WriteUInt64BigEndian(padded.AsSpan(padded.Length - 8), (ulong)data.Length * 8);
        var w = new uint[64];
        for (var offset = 0; offset < padded.Length; offset += 64)
        {
            for (var i = 0; i < 16; i++) w[i] = BinaryPrimitives.ReadUInt32BigEndian(padded.AsSpan(offset + i * 4));
            for (var i = 16; i < 64; i++)
            {
                var s0 = uint.RotateRight(w[i - 15], 7) ^ uint.RotateRight(w[i - 15], 18) ^ (w[i - 15] >> 3);
                var s1 = uint.RotateRight(w[i - 2], 17) ^ uint.RotateRight(w[i - 2], 19) ^ (w[i - 2] >> 10);
                w[i] = w[i - 16] + s0 + w[i - 7] + s1;
            }
            uint a = h[0], b = h[1], c = h[2], d = h[3], e = h[4], f = h[5], g = h[6], hh = h[7];
            for (var i = 0; i < 64; i++)
            {
                var t1 = hh + (uint.RotateRight(e, 6) ^ uint.RotateRight(e, 11) ^ uint.RotateRight(e, 25)) + ((e & f) ^ (~e & g)) + K[i] + w[i];
                var t2 = (uint.RotateRight(a, 2) ^ uint.RotateRight(a, 13) ^ uint.RotateRight(a, 22)) + ((a & b) ^ (a & c) ^ (b & c));
                hh = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
            }
            h[0] += a; h[1] += b; h[2] += c; h[3] += d; h[4] += e; h[5] += f; h[6] += g; h[7] += hh;
        }
        var result = new byte[32];
        for (var i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(i * 4), h[i]);
        return result[..Size];
    }

    public static byte[] Hmac(byte[] key, byte[] message)
    {
        if (key.Length > Block) key = Hash(key);
        var inner = new byte[Block + message.Length];
        var outer = new byte[Block + Size];
        for (var i = 0; i < Block; i++)
        {
            var k = i < key.Length ? key[i] : (byte)0;
            inner[i] = (byte)(k ^ 0x36);
            outer[i] = (byte)(k ^ 0x5c);
        }
        message.CopyTo(inner, Block);
        Hash(inner).CopyTo(outer, Block);
        return Hash(outer);
    }
}

/// <summary>Key operations. Nothing here touches storage, and no key material leaves this class unsealed.</summary>
public static class KmsCrypto
{
    private const byte Format = 1;
    private const int HeaderSize = 21;

    public static string Canonical(IReadOnlyDictionary<string, string> context) =>
        JsonSerializer.Serialize(new SortedDictionary<string, string>(context.ToDictionary(p => p.Key, p => p.Value), StringComparer.Ordinal));

    public static byte[] SealCiphertext(byte[] key, string keyId, int version, byte[] plaintext, IReadOnlyDictionary<string, string> context)
    {
        var header = new byte[HeaderSize];
        header[0] = Format;
        Guid.Parse(keyId).ToByteArray().CopyTo(header, 1);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(17), version);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plaintext.Length];
        using var aes = new AesGcm(key, 16);
        byte[] aad = [.. header, .. Encoding.UTF8.GetBytes(Canonical(context))];
        aes.Encrypt(nonce, plaintext, cipher, tag, aad);
        return [.. header, .. nonce, .. tag, .. cipher];
    }

    /// <summary>Reads the key and version a ciphertext names. Returns false when it is not one of ours.</summary>
    public static bool TryHeader(byte[] blob, out string keyId, out int version)
    {
        keyId = "";
        version = 0;
        if (blob.Length < HeaderSize + 28 || blob[0] != Format) return false;
        keyId = new Guid(blob.AsSpan(1, 16)).ToString();
        version = BinaryPrimitives.ReadInt32BigEndian(blob.AsSpan(17));
        return true;
    }

    public static byte[] OpenCiphertext(byte[] key, byte[] blob, IReadOnlyDictionary<string, string> context)
    {
        var header = blob.AsSpan(0, HeaderSize);
        var plain = new byte[blob.Length - HeaderSize - 28];
        try
        {
            using var aes = new AesGcm(key, 16);
            byte[] aad = [.. header, .. Encoding.UTF8.GetBytes(Canonical(context))];
            aes.Decrypt(blob.AsSpan(HeaderSize, 12), blob.AsSpan(HeaderSize + 28), blob.AsSpan(HeaderSize + 12, 16), plain, aad);
        }
        catch (CryptographicException) { throw new AwsException("InvalidCiphertextException", "The ciphertext or the encryption context is not valid for this key."); }
        return plain;
    }

    public static (byte[] Private, byte[] Public) NewAsymmetric(string spec)
    {
        if (KmsSpecs.IsRsa(spec))
        {
            using var rsa = RSA.Create(KmsSpecs.RsaBits(spec));
            return (rsa.ExportPkcs8PrivateKey(), rsa.ExportSubjectPublicKeyInfo());
        }
        try
        {
            using var ecc = ECDsa.Create(KmsSpecs.Curve(spec));
            return (ecc.ExportPkcs8PrivateKey(), ecc.ExportSubjectPublicKeyInfo());
        }
        catch (Exception e) when (e is CryptographicException or PlatformNotSupportedException or ArgumentException)
        {
            throw new AwsException("UnsupportedOperationException", $"The key spec {spec} is not available on this computer.");
        }
    }

    public static RSAEncryptionPadding Oaep(string algorithm) => algorithm switch
    {
        "RSAES_OAEP_SHA_1" => RSAEncryptionPadding.OaepSHA1,
        "RSAES_OAEP_SHA_256" => RSAEncryptionPadding.OaepSHA256,
        _ => throw AwsException.Invalid($"The encryption algorithm {algorithm} is not supported."),
    };

    public static byte[] RsaEncrypt(byte[] publicKey, string algorithm, byte[] plaintext)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
        try { return rsa.Encrypt(plaintext, Oaep(algorithm)); }
        catch (CryptographicException) { throw AwsException.Invalid("The plaintext is too long for this key and algorithm."); }
    }

    public static byte[] RsaDecrypt(byte[] privateKey, string algorithm, byte[] ciphertext)
    {
        using var rsa = RSA.Create();
        rsa.ImportPkcs8PrivateKey(privateKey, out _);
        try { return rsa.Decrypt(ciphertext, Oaep(algorithm)); }
        catch (CryptographicException) { throw new AwsException("IncorrectKeyException", "The ciphertext was not encrypted with this key."); }
    }

    public static byte[] Sign(string spec, byte[] privateKey, string algorithm, bool digest, byte[] message)
    {
        var hash = KmsSpecs.Hash(algorithm);
        if (digest && message.Length != KmsSpecs.DigestBytes(algorithm)) throw AwsException.Invalid("The digest does not have the length of the algorithm's hash.");
        if (KmsSpecs.IsRsa(spec))
        {
            using var rsa = RSA.Create();
            rsa.ImportPkcs8PrivateKey(privateKey, out _);
            var padding = algorithm.StartsWith("RSASSA_PSS", StringComparison.Ordinal) ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
            return digest ? rsa.SignHash(message, hash, padding) : rsa.SignData(message, hash, padding);
        }
        using var ecc = ECDsa.Create();
        ecc.ImportPkcs8PrivateKey(privateKey, out _);
        return digest ? ecc.SignHash(message, DSASignatureFormat.Rfc3279DerSequence) : ecc.SignData(message, hash, DSASignatureFormat.Rfc3279DerSequence);
    }

    public static bool Verify(string spec, byte[] publicKey, string algorithm, bool digest, byte[] message, byte[] signature)
    {
        var hash = KmsSpecs.Hash(algorithm);
        if (digest && message.Length != KmsSpecs.DigestBytes(algorithm)) throw AwsException.Invalid("The digest does not have the length of the algorithm's hash.");
        try
        {
            if (KmsSpecs.IsRsa(spec))
            {
                using var rsa = RSA.Create();
                rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
                var padding = algorithm.StartsWith("RSASSA_PSS", StringComparison.Ordinal) ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1;
                return digest ? rsa.VerifyHash(message, signature, hash, padding) : rsa.VerifyData(message, signature, hash, padding);
            }
            using var ecc = ECDsa.Create();
            ecc.ImportSubjectPublicKeyInfo(publicKey, out _);
            return digest ? ecc.VerifyHash(message, signature, DSASignatureFormat.Rfc3279DerSequence) : ecc.VerifyData(message, signature, hash, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException) { return false; }
    }

    public static byte[] Mac(string algorithm, byte[] key, byte[] message) => algorithm switch
    {
        "HMAC_SHA_224" => Sha224.Hmac(key, message),
        "HMAC_SHA_256" => HMACSHA256.HashData(key, message),
        "HMAC_SHA_384" => HMACSHA384.HashData(key, message),
        "HMAC_SHA_512" => HMACSHA512.HashData(key, message),
        _ => throw AwsException.Invalid($"The MAC algorithm {algorithm} is not supported."),
    };

    public static byte[] SharedSecret(byte[] privateKey, byte[] peerPublic)
    {
        try
        {
            using var mine = ECDiffieHellman.Create();
            mine.ImportPkcs8PrivateKey(privateKey, out _);
            using var theirs = ECDiffieHellman.Create();
            theirs.ImportSubjectPublicKeyInfo(peerPublic, out _);
            return mine.DeriveRawSecretAgreement(theirs.PublicKey);
        }
        catch (CryptographicException) { throw AwsException.Invalid("The public key is not valid for this key's curve."); }
    }
}
