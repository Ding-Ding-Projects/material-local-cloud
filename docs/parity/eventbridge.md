# EventBridge parity

Signing name `events`, JSON protocol, target prefix `AWSEvents`. Every operation below has a passing test that uses the
official .NET SDK against a real engine.

## Built
- Event buses: create, delete (the default bus stays), describe, list (prefix, paging), update (description, dead-letter queue),
  resource policy through `PutPermission` (statement form or a whole policy) and `RemovePermission`, tags.
- Rules: put, describe, list (prefix, paging), enable, disable, delete (targets block it unless `Force`), tags, at most 300 per bus.
- Event patterns: exact values and arrays, nested objects, array fields, `null`, `prefix`, `suffix`, `equals-ignore-case`,
  `wildcard`, `anything-but` (value, list, prefix, suffix, wildcard, ignore-case), `numeric` (single and two-sided ranges),
  `exists` true and false (also on absent branches), `cidr`, `$or`. A malformed pattern is refused with
  `InvalidEventPatternException`. `TestEventPattern` answers over the wire.
- Targets: put (at most 5 per rule), remove, list, find rules by target. `Input`, `InputPath` (`$.a.b[0]`), `InputTransformer`
  (placeholders from `InputPathsMap` plus `aws.events.rule-arn`, `rule-name`, `event`, `event.json`, `event.ingestion-time`),
  `RetryPolicy`, `DeadLetterConfig`, `SqsParameters.MessageGroupId`.
- Delivery goes through the target dispatcher to queues (standard and FIFO), log groups, other buses (cross-account needs the bus
  policy) and any registered stand-in. A target whose path cannot be resolved is skipped and counted as a failed invocation.
- `PutEvents`: ten entries, 256 KB, per-entry errors (`InvalidArgument`, `MalformedDetail`), `Time`, `Resources`, bus policy applied.
- Durable delivery: matching and queueing happen in one write with the event, so a stop never loses an accepted event. Failed
  deliveries are retried with a growing delay (1 second doubling to 60 seconds) until `MaximumRetryAttempts` (default 185) or
  `MaximumEventAgeInSeconds` (default 86,400) runs out, then go to the dead-letter queue with `RULE_ARN`, `TARGET_ARN`,
  `ERROR_CODE`, `ERROR_MESSAGE`, `RETRY_ATTEMPTS` and `EXHAUSTED_RETRY_CONDITION`, or are dropped. A ring of buses stops after 5 hops.
- Schedules on the default bus: `rate(n minute|hour|day)` and `cron(minute hour day-of-month month day-of-week year)` (`* ? , - / L`,
  month and day names), always UTC. Each slot fires once on the engine clock; the next slot and the queued events are saved in one
  write, so a restart loses and repeats nothing. Slots older than one hour are dropped after a long stop.
- Archives: create, describe (event count and size), list, update, delete, retention in days with background expiry.
- Replays: start, describe, list, cancel. Archived events in the window are put back on the bus marked with `replay-name`,
  optionally only to named rules, and are not archived again.
- Metrics in `AWS/Events` (`TriggeredRules`, `Invocations`, `FailedInvocations`, `InvocationsSentToDlq`) through the metric sink.
- The engine can put events as an AWS source through `IEventSink`.

## Partial
- Delivery is at least once. A stop between a delivery and the removal of its queue entry repeats that delivery.
- Targets other than queues, log groups and buses need a service that is not built; they fail, retry and dead-letter like a real outage.
- The retry delay is a simple doubling, not the service's own schedule. The input transformer delivers a quoted template text with its quotes.
- `ListEventBuses`, `ListRules` and the like use the rule or bus name as the page token.

## Not built
- API destinations and connections, partner event sources, global endpoints, event bus encryption keys, `ENABLED_WITH_ALL_CLOUDTRAIL_MANAGEMENT_EVENTS`.
- Target parameters for ECS, Batch, Kinesis, HTTP, Run Command, Redshift, SageMaker and AppSync.
- EventBridge Scheduler (the separate `scheduler` service) and Pipes.
- Cross-region and cross-account buses other than through a bus target in this engine, schema registry.
