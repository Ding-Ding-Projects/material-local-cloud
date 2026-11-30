# SNS parity

## Built
The Query protocol, covered by passing tests with the official SDK (`SnsTopicTests`, `SnsSubscriptionTests`, `SnsPublishTests`,
`SnsFilterTests`, `SnsDeliveryTests`):

- Topics: standard and FIFO, idempotent create (same settings returns the same ARN, different settings are refused), attributes,
  delete, list with paging, tags (50 per topic) and topic policies with `AddPermission` and `RemovePermission`.
- Subscriptions: `Subscribe`, `ConfirmSubscription`, `Unsubscribe`, `ListSubscriptions`, `ListSubscriptionsByTopic`,
  `GetSubscriptionAttributes`, `SetSubscriptionAttributes`. Queue (`sqs`) and function (`lambda`) endpoints. A subscription whose
  endpoint is in the caller's account is confirmed at once; one in another account waits for the token that is sent to the endpoint.
- Filter policies on message attributes or on the message body: exact values, `anything-but` (value, list, prefix, suffix),
  `prefix`, `suffix`, `equals-ignore-case`, `wildcard`, `numeric` (single and range), `exists`, `cidr`, `$or` and nested keys for the body.
  Validation follows the published limits: 256 KB, 5 keys, 150 value combinations, 5 levels.
- `Publish` and `PublishBatch`: subject, `MessageStructure` json, message attributes with type checks, the 256 KB size limit,
  FIFO group and deduplication ids, the five-minute deduplication window and per-topic sequence numbers.
- Raw message delivery, the exact queue envelope (key order as published), a per-subscription dead-letter queue (`RedrivePolicy`).
- A durable SQLite outbox: every delivery is stored before it is attempted, retried with a growing delay (ten attempts), moved to the
  dead-letter queue or marked failed, and kept for a day. Nothing is lost across a restart. FIFO subscriptions deliver in order.
- `engine.Targets` "sns": S3, EventBridge and CloudWatch can publish to a topic. The topic policy decides for a service principal,
  including `aws:SourceArn` and `aws:SourceAccount`.

## Partial
- Delivery to a function goes through `engine.Targets` "lambda". Until a function service is registered the delivery is stored, retried
  and then marked failed with that reason.
- Message signatures come from a local RSA key that exists only on this engine (stored sealed in the data folder). The certificate and
  unsubscribe addresses in the envelope are informational and are not served. Signature versions 1 (SHA1) and 2 (SHA256) are supported.
- `SubscriptionsDeleted` in the topic attributes is always `0`; deleted subscriptions are not counted.
- Topic attributes accepted: `DisplayName`, `Policy`, `ContentBasedDeduplication`, `FifoTopic`, `FifoThroughputScope`
  (stored and returned, FIFO throughput is not limited) and `SignatureVersion`. Others are refused.
- Subscription attributes accepted: `RawMessageDelivery` (queues), `FilterPolicy`, `FilterPolicyScope`, `RedrivePolicy` (queues).
- A FIFO topic delivers to queues only. A standard topic cannot subscribe a FIFO queue.
- The filter key limit counts every key in the policy, including nested and `$or` keys, which is stricter than the service for the body scope.
- Retry delays are 1, 2, 4, up to 60 seconds, for ten attempts; the service's own policy retries for much longer.

## Unbuilt
HTTP, HTTPS, email, SMS, mobile push and Firehose endpoints (refused with a clear message: this engine opens no outbound connection),
platform applications and endpoints, SMS sandbox and opt-out calls, `DeliveryPolicy`, `DataProtectionPolicy`, `ArchivePolicy`,
`TracingConfig`, `KmsMasterKeyId`, message archiving and replay, delivery status logging, and `SubscriptionRoleArn`.

## Extensions of this engine
Two operations exist only here and are not part of the AWS API. They carry a `LocalCloud` prefix so they cannot be mistaken for AWS calls:

- `LocalCloudListDeliveries` lists the recent deliveries of a topic with status (`DONE`, `PENDING`, `REDRIVE`, `DLQ`, `FAILED`),
  attempts and the last error. The console's delivery status tab uses it.
- `LocalCloudTestFilterPolicy` validates a filter policy and tests a sample message with the engine's own rules. The console's live
  tester uses it.
