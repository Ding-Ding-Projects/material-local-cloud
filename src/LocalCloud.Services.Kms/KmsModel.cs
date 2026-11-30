using System.Security.Cryptography;
using LocalCloud.Core;

namespace LocalCloud.Services.Kms;

public sealed class KeyVersion
{
    public int Version { get; set; }
    public string Sealed { get; set; } = "";
    public DateTimeOffset Created { get; set; }
}

public sealed class RotationRecord
{
    public DateTimeOffset Date { get; set; }
    public string Type { get; set; } = "AUTOMATIC";
}

public sealed class ImportParameters
{
    public string TokenHash { get; set; } = "";
    public string SealedPrivate { get; set; } = "";
    public string Algorithm { get; set; } = "";
    public DateTimeOffset ValidTo { get; set; }
}

public sealed class KeyEntity
{
    public string Id { get; set; } = "";
    public string Account { get; set; } = "";
    public string Region { get; set; } = "";
    public string Spec { get; set; } = "SYMMETRIC_DEFAULT";
    public string Usage { get; set; } = "ENCRYPT_DECRYPT";
    public string State { get; set; } = "Enabled";
    public string Origin { get; set; } = "AWS_KMS";
    public string Manager { get; set; } = "CUSTOMER";
    public string Description { get; set; } = "";
    public string Policy { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? DeletionDate { get; set; }
    public int PendingWindow { get; set; }
    public string? PublicKey { get; set; }
    public List<KeyVersion> Versions { get; set; } = [];
    public int CurrentVersion { get; set; } = 1;
    public Dictionary<string, string> Tags { get; set; } = new();
    public bool RotationEnabled { get; set; }
    public int RotationPeriod { get; set; } = 365;
    public DateTimeOffset? NextRotation { get; set; }
    public List<RotationRecord> Rotations { get; set; } = [];
    public ImportParameters? Import { get; set; }
    public string? ExpirationModel { get; set; }
    public DateTimeOffset? ValidTo { get; set; }
    public string Arn => $"arn:aws:kms:{Region}:{Account}:key/{Id}";
}

public sealed class AliasEntity
{
    public string Name { get; set; } = "";
    public string KeyId { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset Updated { get; set; }
}

public sealed class GrantEntity
{
    public string Id { get; set; } = "";
    public string KeyId { get; set; } = "";
    public string? Name { get; set; }
    public string Grantee { get; set; } = "";
    public string? Retiring { get; set; }
    public string IssuingAccount { get; set; } = "";
    public List<string> Operations { get; set; } = [];
    public Dictionary<string, string>? ContextEquals { get; set; }
    public Dictionary<string, string>? ContextSubset { get; set; }
    public DateTimeOffset Created { get; set; }
}

/// <summary>The key shapes and algorithms KMS defines, with the combinations it allows.</summary>
public static class KmsSpecs
{
    public static readonly string[] Rsa = ["RSA_2048", "RSA_3072", "RSA_4096"];
    public static readonly string[] Ecc = ["ECC_NIST_P256", "ECC_NIST_P384", "ECC_NIST_P521", "ECC_SECG_P256K1"];
    public static readonly string[] Hmac = ["HMAC_224", "HMAC_256", "HMAC_384", "HMAC_512"];
    public static readonly string[] Usages = ["ENCRYPT_DECRYPT", "SIGN_VERIFY", "GENERATE_VERIFY_MAC", "KEY_AGREEMENT"];

    public static bool IsSymmetric(string spec) => spec == "SYMMETRIC_DEFAULT";
    public static bool IsRsa(string spec) => Rsa.Contains(spec);
    public static bool IsEcc(string spec) => Ecc.Contains(spec);
    public static bool IsHmac(string spec) => Hmac.Contains(spec);
    public static bool IsKnown(string spec) => IsSymmetric(spec) || IsRsa(spec) || IsEcc(spec) || IsHmac(spec);

    public static bool UsageAllowed(string spec, string usage) =>
        IsSymmetric(spec) ? usage == "ENCRYPT_DECRYPT"
        : IsRsa(spec) ? usage is "ENCRYPT_DECRYPT" or "SIGN_VERIFY"
        : IsEcc(spec) ? usage is "SIGN_VERIFY" or "KEY_AGREEMENT"
        : IsHmac(spec) && usage == "GENERATE_VERIFY_MAC";

    public static string[] Encryption(string spec, string usage) =>
        usage != "ENCRYPT_DECRYPT" ? [] : IsSymmetric(spec) ? ["SYMMETRIC_DEFAULT"] : ["RSAES_OAEP_SHA_1", "RSAES_OAEP_SHA_256"];

    public static string[] Signing(string spec, string usage)
    {
        if (usage != "SIGN_VERIFY") return [];
        if (IsRsa(spec)) return ["RSASSA_PKCS1_V1_5_SHA_256", "RSASSA_PKCS1_V1_5_SHA_384", "RSASSA_PKCS1_V1_5_SHA_512", "RSASSA_PSS_SHA_256", "RSASSA_PSS_SHA_384", "RSASSA_PSS_SHA_512"];
        return spec switch
        {
            "ECC_NIST_P256" or "ECC_SECG_P256K1" => ["ECDSA_SHA_256"],
            "ECC_NIST_P384" => ["ECDSA_SHA_384"],
            "ECC_NIST_P521" => ["ECDSA_SHA_512"],
            _ => [],
        };
    }

    public static string[] Mac(string spec) => IsHmac(spec) ? ["HMAC_SHA_" + spec[5..]] : [];
    public static string[] Agreement(string spec, string usage) => usage == "KEY_AGREEMENT" ? ["ECDH"] : [];

    public static int HmacKeyBytes(string spec) => int.Parse(spec[5..]) / 8;
    public static int RsaBits(string spec) => int.Parse(spec[4..]);

    public static HashAlgorithmName Hash(string algorithm) =>
        algorithm.EndsWith("_256", StringComparison.Ordinal) ? HashAlgorithmName.SHA256 :
        algorithm.EndsWith("_384", StringComparison.Ordinal) ? HashAlgorithmName.SHA384 :
        algorithm.EndsWith("_512", StringComparison.Ordinal) ? HashAlgorithmName.SHA512 : throw AwsException.Invalid("The algorithm is not supported.");

    public static int DigestBytes(string algorithm) => Hash(algorithm).Name switch { "SHA256" => 32, "SHA384" => 48, _ => 64 };

    public static ECCurve Curve(string spec) => spec switch
    {
        "ECC_NIST_P256" => ECCurve.NamedCurves.nistP256,
        "ECC_NIST_P384" => ECCurve.NamedCurves.nistP384,
        "ECC_NIST_P521" => ECCurve.NamedCurves.nistP521,
        _ => ECCurve.CreateFromFriendlyName("secp256k1"),
    };
}
