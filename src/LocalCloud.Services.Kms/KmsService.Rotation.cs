using System.Security.Cryptography;
using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Kms;

public sealed partial class KmsService
{
    private static void RequireRotatable(KeyEntity key)
    {
        if (!KmsSpecs.IsSymmetric(key.Spec) || key.Origin != "AWS_KMS" || key.Manager == "AWS") throw Unsupported($"{key.Arn} does not support rotation. Only symmetric keys with their own material rotate.");
    }

    private JsonObject SetRotation(AwsContext c, bool enable) => Change(c, enable ? "EnableKeyRotation" : "DisableKeyRotation", (_, key) =>
    {
        RequireRotatable(key);
        CheckUsable(key);
        if (enable)
        {
            var period = c.Json.Number("RotationPeriodInDays") ?? (key.RotationEnabled ? key.RotationPeriod : 365);
            if (period is < 90 or > 2560) throw AwsException.Invalid("RotationPeriodInDays must be between 90 and 2560.");
            key.RotationEnabled = true;
            key.RotationPeriod = (int)period;
            key.NextRotation = c.Now.AddDays(period);
        }
        else
        {
            key.RotationEnabled = false;
            key.NextRotation = null;
        }
        return null;
    });

    private JsonObject RotationStatus(AwsContext c)
    {
        var key = Use(c, Required(c, "KeyId"), "GetKeyRotationStatus");
        RequireRotatable(key);
        var json = new JsonObject { ["KeyId"] = key.Arn, ["KeyRotationEnabled"] = key.RotationEnabled };
        if (key.RotationEnabled) { json["RotationPeriodInDays"] = key.RotationPeriod; json["NextRotationDate"] = Wire.Epoch(key.NextRotation!.Value); }
        return json;
    }

    private JsonObject RotateOnDemand(AwsContext c) => Change(c, "RotateKeyOnDemand", (_, key) =>
    {
        RequireRotatable(key);
        CheckUsable(key);
        if (key.Rotations.Count(r => r.Type == "ON_DEMAND") >= 10) throw new AwsException("LimitExceededException", "A key may be rotated on demand 10 times at most.");
        AddVersion(key, c.Now, "ON_DEMAND");
        return new JsonObject { ["KeyId"] = key.Arn };
    });

    private JsonObject ListRotations(AwsContext c)
    {
        var key = Use(c, Required(c, "KeyId"), "ListKeyRotations");
        RequireRotatable(key);
        var items = key.Rotations.Select((r, i) => (Index: i.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), Record: r)).ToList();
        return Paged(c, "Rotations", items, i => i.Index, i => new JsonObject { ["KeyId"] = key.Id, ["RotationDate"] = Wire.Epoch(i.Record.Date), ["RotationType"] = i.Record.Type }, 100, 1000);
    }

    // ---- imported key material ----

    private JsonObject ImportParametersFor(AwsContext c)
    {
        var algorithm = Required(c, "WrappingAlgorithm");
        var spec = Required(c, "WrappingKeySpec");
        if (algorithm.StartsWith("RSA_AES_KEY_WRAP", StringComparison.Ordinal) || algorithm == "RSAES_PKCS1_V1_5" || algorithm.StartsWith("SM2", StringComparison.Ordinal)) throw AwsException.NotBuilt("kms", "GetParametersForImport with " + algorithm);
        if (algorithm is not ("RSAES_OAEP_SHA_1" or "RSAES_OAEP_SHA_256")) throw AwsException.Invalid($"WrappingAlgorithm {algorithm} is not valid.");
        if (!KmsSpecs.IsRsa(spec)) throw AwsException.Invalid($"WrappingKeySpec {spec} is not valid.");
        return Change(c, "GetParametersForImport", (_, key) =>
        {
            if (key.Origin != "EXTERNAL") throw Unsupported($"{key.Arn} does not use imported key material.");
            if (key.State == "PendingDeletion") throw InvalidState($"{key.Arn} is pending deletion.");
            using var rsa = RSA.Create(KmsSpecs.RsaBits(spec));
            var token = RandomNumberGenerator.GetBytes(64);
            var valid = c.Now.AddHours(24);
            key.Import = new ImportParameters
            {
                TokenHash = Convert.ToBase64String(SHA256.HashData(token)), Algorithm = algorithm, ValidTo = valid,
                SealedPrivate = _engine.Keys.Seal(rsa.ExportPkcs8PrivateKey(), "kms:import:" + key.Id),
            };
            return new JsonObject { ["KeyId"] = key.Arn, ["ImportToken"] = B64(token), ["PublicKey"] = B64(rsa.ExportSubjectPublicKeyInfo()), ["ParametersValidTo"] = Wire.Epoch(valid) };
        });
    }

    private JsonObject ImportMaterial(AwsContext c)
    {
        var token = Blob(c, "ImportToken", 1, 4096);
        var wrapped = Blob(c, "EncryptedKeyMaterial", 1, 4096);
        var model = c.Json.Text("ExpirationModel") ?? "KEY_MATERIAL_EXPIRES";
        DateTimeOffset? validTo = c.Json.TryGetPropertyValue("ValidTo", out var node) && node is JsonValue v && v.TryGetValue<double>(out var seconds) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000)) : null;
        if (model is not ("KEY_MATERIAL_EXPIRES" or "KEY_MATERIAL_DOES_NOT_EXPIRE")) throw AwsException.Invalid($"ExpirationModel {model} is not valid.");
        if (model == "KEY_MATERIAL_EXPIRES" && validTo is null) throw AwsException.Invalid("ValidTo is required when the key material expires.");
        if (model == "KEY_MATERIAL_DOES_NOT_EXPIRE" && validTo is not null) throw AwsException.Invalid("ValidTo cannot be used when the key material does not expire.");
        if (validTo is { } until && until <= c.Now) throw AwsException.Invalid("ValidTo must be in the future.");
        return Change(c, "ImportKeyMaterial", (session, key) =>
        {
            if (key.Origin != "EXTERNAL") throw Unsupported($"{key.Arn} does not use imported key material.");
            if (key.State == "PendingDeletion") throw InvalidState($"{key.Arn} is pending deletion.");
            var import = key.Import;
            if (import is null || !CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(import.TokenHash), SHA256.HashData(token))) throw new AwsException("InvalidImportTokenException", "The import token is not valid for this key.");
            if (import.ValidTo <= c.Now) throw new AwsException("ExpiredImportTokenException", "The import token has expired.");
            byte[] material;
            try
            {
                using var rsa = RSA.Create();
                rsa.ImportPkcs8PrivateKey(_engine.Keys.Open(import.SealedPrivate, "kms:import:" + key.Id), out _);
                material = rsa.Decrypt(wrapped, KmsCrypto.Oaep(import.Algorithm));
            }
            catch (CryptographicException) { throw new AwsException("InvalidCiphertextException", "The key material could not be decrypted with the wrapping key."); }
            if (material.Length != 32) throw new AwsException("IncorrectKeyMaterialException", "The key material must be 256 bits.");
            if (key.Versions.Count > 0 && !CryptographicOperations.FixedTimeEquals(Material(key, 1), material)) throw new AwsException("IncorrectKeyMaterialException", "The key material differs from the material imported before.");
            key.Versions = [new KeyVersion { Version = 1, Sealed = _engine.Keys.Seal(material, Purpose(key.Id, 1)), Created = c.Now }];
            key.CurrentVersion = 1;
            if (key.State == "PendingImport") key.State = "Enabled";
            key.ExpirationModel = model;
            key.ValidTo = validTo;
            key.Import = null;
            return new JsonObject { ["KeyId"] = key.Arn };
        });
    }

    private JsonObject DeleteMaterial(AwsContext c) => Change(c, "DeleteImportedKeyMaterial", (_, key) =>
    {
        if (key.Origin != "EXTERNAL") throw Unsupported($"{key.Arn} does not use imported key material.");
        if (key.State is "PendingDeletion" or "PendingImport") throw InvalidState($"{key.Arn} is {(key.State == "PendingImport" ? "pending import" : "pending deletion")}.");
        key.Versions = [];
        key.State = "PendingImport";
        key.ExpirationModel = null;
        key.ValidTo = null;
        return new JsonObject { ["KeyId"] = key.Arn };
    });
}
