# SQS parity

## Built
All 23 registered operations are covered by passing tests with the official SDK (JSON protocol) and by
hand-sent Query requests: queue create, delete, list, URL, attributes, purge, permissions, tags; send,
receive (long polling), delete and visibility changes, single and batch; FIFO groups, deduplication and
attempt ids; dead-letter queues, source listing and message move tasks.

## Partial
- Queue URLs carry no region, so a queue is found in the region of the request.
- `SqsManagedSseEnabled` and `KmsMasterKeyId` are stored and returned but messages are not separately encrypted.
- Message size follows `MaximumMessageSize` (default 1 MiB); batch total is limited to 1 MiB.
- Query protocol responses are generated from the JSON shape and checked for the main operations only.
- Delivery from other services (`Targets` "sqs") is implemented but covered only once SNS lands.

## Unbuilt
Server-side encryption enforcement, per-queue throughput limits and metrics.
