# CloudWatch Logs parity

Signing name `logs`, JSON protocol, target prefix `Logs_20140328`. Every operation below has a passing
test that uses the official .NET SDK against a real engine.

## Built
- Log groups: create (tags, class, key), delete, describe (prefix, pattern, paging), retention policy with
  background expiry, tags through both the group and the resource APIs.
- Log streams: create, delete, describe (name or last event order, paging).
- `PutLogEvents` with the published limits: 10,000 events, 1 MB per batch, 256 KB per event, chronological
  order, 24 hour span, too old (14 days), too new (2 hours) and expired (retention) events reported in
  `rejectedLogEventsInfo`.
- `GetLogEvents`: head or tail start, forward and backward tokens, start time inclusive and end time
  exclusive, 1 MB response cap, stable token at the end of the stream.
- `FilterLogEvents` with the filter pattern language: terms, `?` optional terms, `-` exclusions, quoted
  phrases, JSON selectors (`= != < > <= >=`, `&&`, `||`, parentheses, `*` wildcards in strings, `NOT EXISTS`,
  `IS NULL`, `IS NOT NULL`, array indexes and `[*]`), space-delimited fields (names, conditions, `...`).
  Paging scans at most 1 MB per call, so a page may be empty and still carry a token, as in the service.
- Metric filters: put, describe, delete, test. Matching events put metric data through the shared metric
  sink with the event timestamp, a literal or `$field` value, dimensions and unit.
- Subscription filters to functions: a gzip and base64 `awslogs` payload through the target dispatcher,
  at most two per group.
- Insights: `StartQuery`, `GetQueryResults`, `StopQuery`, `DescribeQueries` with `fields`, `filter`
  (`= != < <= > >=`, `like` text or regular expression, `not like`, `in`, `and`, `or`, `not`, `ispresent`,
  `strlen`, `tolower`, `toupper`, `abs`, `ceil`, `floor`, arithmetic), `parse` (glob or named groups),
  `stats` (`count`, `count_distinct`, `sum`, `avg`, `min`, `max`, `pct`, `earliest`, `latest`, grouped by fields
  and `bin()`), `sort`, `limit`, `dedup`, `display`. Regular expressions use a non-backtracking engine with a
  500 ms limit.
- Other services can write logs through `ILogSink` and the `logs` target (used by event rules).

## Partial
- Filter terms match on word boundaries when unquoted and as plain text when quoted. The service does not
  publish its exact tokenizer, so unusual separators may differ.
- Insights queries run to completion when they start, so a query is never `Running` and `StopQuery` returns
  `success: false`. At most 500,000 events are read per query.
- A metric filter `defaultValue` is stored and returned but never emitted, because there is no per-period tick.
- `TestMetricFilter` returns extracted values for space-delimited patterns only.
- Key association is recorded only when a key service is available. Without one the request is refused
  with `NotImplemented`; event data is not encrypted per group.
- Log group classes are recorded but have no different behaviour.
- Sequence tokens are returned but never required.
- Authorization uses the log group ARN with a trailing `:*` for group actions and the stream ARN for stream
  actions.

## Unbuilt
Export tasks, `StartLiveTail`, data protection policies, resource policies, account policies, deliveries,
destinations, anomaly detectors, transformers, subscription destinations other than functions, and the
PPL and SQL query languages.
