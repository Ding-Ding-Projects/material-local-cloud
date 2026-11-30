# KMS parity

Protocol: JSON 1.1, target prefix `TrentService`. Key material is sealed with the engine master key and never stored in clear.

## Built
- Keys: `CreateKey` (symmetric, RSA 2048/3072/4096, ECC NIST P-256/P-384/P-521, secp256k1, HMAC 224/256/384/512; usages
  `ENCRYPT_DECRYPT`, `SIGN_VERIFY`, `GENERATE_VERIFY_MAC`, `KEY_AGREEMENT`; `Origin` `AWS_KMS` or `EXTERNAL`), `DescribeKey`,
  `ListKeys`, `EnableKey`, `DisableKey`, `ScheduleKeyDeletion` and `CancelKeyDeletion` (the key is removed with its aliases and grants
  when the window ends), tags (`TagResource`, `UntagResource`, `ListResourceTags`).
- Aliases: `CreateAlias`, `UpdateAlias`, `DeleteAlias`, `ListAliases`. `alias/aws/*` managed keys are created the first time an
  engine service needs one and can be used by other services only.
- Cryptography: `Encrypt`, `Decrypt`, `ReEncrypt` (ciphertext carries key id and version, AES-256-GCM with the encryption context as
  authenticated data; RSAES-OAEP SHA-1 and SHA-256 for asymmetric keys), `GenerateDataKey`, `GenerateDataKeyWithoutPlaintext`,
  `GenerateDataKeyPair`, `GenerateDataKeyPairWithoutPlaintext`, `GenerateRandom`, `Sign` and `Verify` (`RAW` and `DIGEST`, RSA PKCS#1 v1.5,
  RSA-PSS and DER-encoded ECDSA), `GenerateMac` and `VerifyMac`, `GetPublicKey`, `DeriveSharedSecret` (ECDH), `DryRun` on these.
- Policies: `GetKeyPolicy`, `PutKeyPolicy`, `ListKeyPolicies`, default key policy, lockout check (`BypassPolicyLockoutSafetyCheck`).
  A statement naming the account root only delegates to identity policies; any other principal is opened by the key policy alone.
  Conditions read `kms:EncryptionContext:*`, `kms:EncryptionContextKeys`, `kms:CallerAccount`, `kms:ViaService`, `kms:GrantOperations`,
  `kms:GranteePrincipal` and `kms:RetiringPrincipal`.
- Grants: `CreateGrant` (idempotent by name, `EncryptionContextEquals` and `EncryptionContextSubset` constraints honoured when
  authorizing), `ListGrants`, `ListRetirableGrants`, `RevokeGrant`, `RetireGrant` (by token or by key and grant id).
- Rotation: `EnableKeyRotation`, `DisableKeyRotation`, `GetKeyRotationStatus`, `RotateKeyOnDemand`, `ListKeyRotations`; scheduled rotation runs
  from the engine clock and old ciphertext keeps decrypting.
- Imported key material: `GetParametersForImport`, `ImportKeyMaterial` (RSAES-OAEP SHA-1 and SHA-256 wrapping, 256-bit material,
  expiry), `DeleteImportedKeyMaterial`.
- Other services encrypt through `IKeyService` (`Encrypt`, `Decrypt`) with the same key policy, grant and condition checks.

## Fixed
- Decrypting an RSA ciphertext no longer fails one time in 256 when its first byte equals the service format byte; the request's
  `EncryptionAlgorithm` now decides which ciphertext shape to expect.

## Partial
- A root statement in a key policy delegates whenever its actions match; conditions on that statement are not evaluated.
- Principals named in a key policy are not checked for existence.
- `GrantTokens` are accepted and ignored: grants take effect at once.
- Grant constraints are checked only for operations that take an encryption context.
- Managed keys (`alias/aws/*`) are limited to a fixed set of service names and cannot be tagged, aliased or scheduled for deletion.
- Imported key material accepts only symmetric keys.
- `ListKeyRotations` reports key versions created by this engine only.
- `Describe*` output omits fields the engine has no use for (`CloudHsmClusterId`, `XksKeyConfiguration`, `MacAlgorithms` for non-HMAC keys).

## Unbuilt
Multi-region keys (`ReplicateKey`, `UpdatePrimaryRegion`, `MultiRegion`), custom key stores, external key stores, SM2 and ML-DSA key specs,
`RSAES_PKCS1_V1_5` and `RSA_AES_KEY_WRAP_*` wrapping, `ListKeyRotations` filtering, `UpdateKeyDescription`, `GetKeyRotationStatus` for
on-demand progress, `UpdateCustomKeyStore`, `ConnectCustomKeyStore`, and `CreateKey` with `XksKeyId`.
