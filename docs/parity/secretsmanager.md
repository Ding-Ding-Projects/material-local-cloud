# Secrets Manager parity

Protocol: JSON 1.1, target prefix `secretsmanager`. Every value is sealed with the key service (`alias/aws/secretsmanager` or the
secret's own key) and the clear value is never stored. The encryption context is `SecretARN` and `SecretVersionId`, and the key
policy, grants and `kms:ViaService` conditions are checked for the caller who reads or writes.

## Built
- Secrets: `CreateSecret` (text or binary, tags, own key, `ClientRequestToken` idempotency), `DescribeSecret`, `ListSecrets` (filters
  `name`, `description`, `tag-key`, `tag-value`, `primary-region`, `all`, `!` negation, `SortOrder`, paging, `IncludePlannedDeletion`),
  `UpdateSecret` (description, key change that seals the versions in use again, new value as a new current version),
  `DeleteSecret` (7 to 30 day window or `ForceDeleteWithoutRecovery`), `RestoreSecret`.
- Values: `GetSecretValue` (by name, full ARN or partial ARN; by stage or version id), `BatchGetSecretValue` (id list or filters,
  per-secret errors, paging), `PutSecretValue` (idempotent by token, stage list), `ListSecretVersionIds` (`IncludeDeprecated`, paging).
- Stages: `AWSCURRENT`, `AWSPREVIOUS` and `AWSPENDING` plus custom labels. A label sits on one version; moving `AWSCURRENT` makes the old
  version `AWSPREVIOUS`. At most 20 labels per version and 100 versions per secret (the oldest unlabelled version is dropped).
  `UpdateSecretVersionStage` follows the `MoveToVersionId` and `RemoveFromVersionId` rules.
- Rotation: `RotateSecret` calls the rotation function through the engine target `lambda` with `createSecret`, `setSecret`,
  `testSecret` and `finishSecret` in order, creates the empty `AWSPENDING` version, reuses an unfinished one, sets `LastRotatedDate` when the
  version became current. `AutomaticallyAfterDays`, `ScheduleExpression` as `rate(N days)`, `Duration`, `RotateImmediately`; the
  schedule runs from the engine clock. `CancelRotateSecret`.
- Policies: `PutResourcePolicy` (`BlockPublicPolicy`), `GetResourcePolicy`, `DeleteResourcePolicy`, `ValidateResourcePolicy`. Identity
  policies, resource policies and `aws:ResourceTag/*` conditions decide access.
- `TagResource`, `UntagResource`, `GetRandomPassword` (every exclusion option, `RequireEachIncludedType`).
- Parameter Store reads a secret through `/aws/reference/secretsmanager/` with the caller's own permissions.

## Partial
- `BlockPublicPolicy` is off when the request leaves it out; the validation reports a wildcard principal without a condition only.
- A rotation runs in the engine process; no real function is invoked. Only an engine target registered for `lambda` receives the steps,
  and `lambda:InvokeFunction` permission is not checked.
- `ScheduleExpression` accepts `rate(N days)` only. `Duration` is stored and has no effect on when a rotation starts.
- `LastAccessedDate` is rounded to the day, as the service does.
- `OwningService` filters match nothing: no managed secrets exist.

## Unbuilt
`cron(...)` rotation schedules, `ReplicateSecretToRegions`, `RemoveRegionsFromReplication`, `StopReplicationToReplica`,
`AddReplicaRegions` on `CreateSecret`, managed rotation, and the Lambda rotation templates.
