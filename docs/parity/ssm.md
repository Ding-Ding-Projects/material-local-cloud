# Systems Manager parity (Parameter Store only)

Protocol: JSON 1.1, target prefix `AmazonSSM`. A `SecureString` is sealed with the key service (`alias/aws/ssm` or the parameter's own
key) with the encryption context `PARAMETER_ARN`; the clear value is never stored and reading it needs `kms:Decrypt` for the caller.

## Built
- `PutParameter`: `String`, `StringList`, `SecureString`; `Overwrite`; tiers `Standard`, `Advanced`, `Intelligent-Tiering`
  (4096 and 8192 character limits); `AllowedPattern` checked with a non-backtracking engine (a pattern that needs lookahead or
  backreferences is refused); `DataType` `text` and `aws:ec2:image`; tags on create; `Policies` of type `Expiration`.
- Names: letters, digits and `_ . - /`, hierarchies up to 15 levels, `aws` and `ssm` prefixes reserved, 1011 characters.
- Versions: new version on every overwrite, 100 kept (the oldest unlabelled version makes room, a labelled oldest version refuses),
  `GetParameter` with `:version` and `:label` selectors, by name or ARN, `GetParameters`, `GetParametersByPath` (one level or recursive,
  `Type`, `KeyId` and `Label` filters, 10 per page), `GetParameterHistory` (50 per page), `DescribeParameters` (`ParameterFilters`
  `Name`, `Type`, `KeyId`, `Path`, `Label`, `Tier`, `DataType`, `tag:`; the older `Filters`; paging).
- `LabelParameterVersion` (a label moves between versions, 10 per version, invalid labels reported), `UnlabelParameterVersion`,
  `DeleteParameter`, `DeleteParameters`, `AddTagsToResource`, `RemoveTagsFromResource`, `ListTagsForResource` for `Parameter`.
- References `/aws/reference/secretsmanager/<secret>[:stage]` through `GetParameter` and `GetParameters` with decryption, using the
  caller's secret permissions.
- Expiration policies delete the parameter when the engine clock reaches them.
- Access: identity policies on the parameter ARN, path permission for `GetParametersByPath`, `aws:ResourceTag/*` conditions.

## Partial
- `ExpirationNotification` and `NoChangeNotification` policies are accepted and listed but send nothing: no event service delivers them.
- Public parameters (`/aws/service/...`) and shared parameters are not available; `DescribeParameters` ignores `Shared`.
- `GetParametersByPath` is authorized once on the path, not on every parameter it returns.
- The parameter count limits (10000 standard, 100000 advanced) are enforced; the account default tier setting is not.
- `GetParameter` of a `SecureString` without decryption returns the stored blob as base64.

## Unbuilt
Every other Systems Manager area: documents, commands, sessions, inventory, maintenance windows, patching, automation, OpsCenter,
service settings, `GetParameterHistory` filters, `ResetServiceSetting`, `AWS:ssm` integration data types.
