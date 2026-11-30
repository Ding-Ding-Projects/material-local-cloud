# Service pages: SQS and DynamoDB

Both pages are built from the shared console kit in `src/LocalCloud.Desktop/Pages/Kit` (see
`docs/contributing/pages.md`). Each page has its own left navigation, a flash bar for outcomes, resource tables
with a details panel, create wizards with an info card and a review step, and the two-key confirmation before
anything is erased. Every string has English and Cantonese text in the area's own `*Strings.cs`. Data such as
names, ARNs, JSON and message bodies is marked literal.

## SQS

- **Queues.** Table with filter, sort, paging and column choice; count of available, in-flight and delayed
  messages. Actions: create, purge, delete (several at once), copy ARN or URL, open the send and receive tool.
- **Create wizard.** Standard or FIFO, name check (a FIFO name gets `.fifo`), configuration with range checks,
  FIFO deduplication and throughput, access policy (basic or an edited policy), encryption (none, engine key or a
  KMS key), dead-letter queue with maximum receives, tags, review.
- **Details tabs.** Details and edit, access policy editor with structure checks and templates, redrive (target,
  receive count, who may use this queue as a dead-letter queue, source queues, start a message move), encryption,
  tags, monitoring (counts and a trend of recent samples).
- **Send and receive.** Body, delay, message attributes, FIFO group and deduplication ids. Receive with maximum,
  wait and visibility override, optional poll every three seconds, a live visibility countdown, delete, extend
  visibility, copy body, purge.
- **Message moves.** List of move tasks across the queues, start a move, cancel one.

## DynamoDB

- **Tables.** Status, keys, capacity mode, item count, size, index count. Actions: create, explore items, copy ARN,
  delete (several at once).
- **Create wizard.** Name and keys, capacity mode, deletion protection, stream, global and local indexes, tags, review.
- **Details tabs.** Overview and edit settings, indexes (list, create a global index, delete one), streams (read
  records), time to live, tags.
- **Explore items.** Query or scan, table or index, partition key, sort key condition (`=`, `<`, `<=`, `>`, `>=`,
  `begins_with`, `between`), any number of filters, page size, the built expression on request, paging with the last
  evaluated key, read units used. Item editor with a form (every type), DynamoDB JSON and plain JSON, add,
  duplicate, edit, delete in bulk, copy as JSON.

## Checks

`tests/LocalCloud.Desktop.Pages` starts a real `mlc-engine` on a temporary folder and drives the same operations
classes the pages use (create, list, update, delete, paging, errors and a user with no permission). Run it with
`dotnet tests/LocalCloud.Desktop.Pages/bin/Debug/net10.0-windows10.0.19041.0/LocalCloud.Desktop.Pages.dll sqs` or
`dynamodb`. The UI smoke run builds each page with real data on a hidden desktop and writes PNGs:
`LocalCloud.Desktop.Pages.exe --ui <folder> sqs dynamodb`.

## Not built

- SQS: no dead-letter queue graph beyond the source list; the monitoring tab shows counts only, not metrics.
- DynamoDB: no import or export of tables, no PartiQL, no transactions UI, no backups.
