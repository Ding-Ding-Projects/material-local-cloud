# DynamoDB and DynamoDB Streams parity

## Built
- Tables: `CreateTable`, `DescribeTable`, `ListTables`, `UpdateTable` (billing mode, throughput, table class, deletion protection, stream on/off, global index create, update and delete with background backfill), `DeleteTable`.
- Items: `PutItem`, `GetItem`, `UpdateItem`, `DeleteItem`, `BatchGetItem`, `BatchWriteItem`, `Query`, `Scan` (pages, parallel segments), `TransactGetItems`, `TransactWriteItems` (idempotency token, cancellation reasons).
- Expressions: condition, filter, key condition, projection and update expressions with their own parser (functions, `BETWEEN`, `IN`, nested paths, list indexes, reserved words, unused and undefined placeholder errors, overlapping paths).
- Exact numbers up to 38 digits, key bytes that sort like the values, 400 KB item limit, 32 level nesting limit, 1 MB pages, capacity unit arithmetic.
- Time to live (`DescribeTimeToLive`, `UpdateTimeToLive`, background expiry with a service-attributed stream record), tags, `DescribeLimits`, `DescribeEndpoints`.
- Streams: `ListStreams`, `DescribeStream`, `GetShardIterator` (all four types), `GetRecords`, view types, 15 minute iterators, 24 hour trim. Other services read streams through `IStreamAccess`.
- Authorization on table, index and stream ARNs with `dynamodb:LeadingKeys`, `Attributes`, `Select`, `ReturnValues`, `EnclosingOperation`.

## Partial
- Legacy parameters (`Expected`, `AttributeUpdates`, `KeyConditions`, `QueryFilter`, `ScanFilter`, `ConditionalOperator`) are refused with a validation error; `AttributesToGet` is supported.
- Stream has one shard per stream; shard splitting is not modelled. `x-amz-crc32` is not sent.
- Table status moves straight to ACTIVE; only index creation shows CREATING.
- Two tests that jump the engine clock past the SDK's signature window are skipped (iterator expiry with trim, TTL expiry); the logic is built but unproven end to end.
- Transaction conflicts between in-flight requests cannot happen because writes are serialized.

## Unbuilt
PartiQL, backups, point-in-time recovery, global tables and replicas, import and export, Kinesis streaming destinations, resource policies, contributor insights, server-side encryption options.
