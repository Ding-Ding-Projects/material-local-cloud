# CloudWatch metrics, alarms and dashboards parity

Signing name `monitoring`. The service answers the rpc-v2-cbor protocol (current SDKs), the JSON protocol
(target prefix `GraniteServiceVersion20100801`) and the Query protocol (XML namespace
`http://monitoring.amazonaws.com/doc/2010-08-01/`, used by the AWS CLI). One set of handlers serves all three. Every
operation below has a passing test that uses the official .NET SDK against a real engine; the Query form is tested with a
signed request sent by hand.

## Built
- `PutMetricData`: `Value`, `Values` with `Counts` (up to 150), `StatisticValues`, dimensions (up to 30), unit,
  storage resolution (1 or 60). Timestamps must be within the past two weeks and two hours ahead. Reserved `AWS/`
  namespaces are refused for clients and allowed for the engine itself through `IMetricSink`.
- `GetMetricStatistics`: `Statistics` or `ExtendedStatistics` (not both), period rules (multiples of 60, or 1, 5, 10, 20, 30),
  the 1,440 datapoint limit, exact dimension match, unit filter, one datapoint per unit and period.
- Percentiles `pN` (nearest rank over the stored values), trimmed mean `tmN`, interquartile mean `IQM`. A statistic set has no
  distribution, so it gives no percentile.
- `GetMetricData`: `MetricStat` queries and metric math (`+ - * / ^`, comparisons, `&&`, `||`, `SUM AVG MIN MAX METRICS IF FILL
  PERIOD RATE ABS CEIL FLOOR`), `ReturnData`, labels, scan order, `MaxDatapoints` with `NextToken` and `PartialData`.
- Storage roll-up by age: a period finer than 60 seconds sees data for 3 hours, 60 seconds for 15 days, 300 seconds for 63 days, then
  3,600 seconds; samples and history are removed after 455 days.
- `ListMetrics`: namespace, name and dimension filters (name only or name and value), `RecentlyActive`, 500 per page.
- Alarms: `PutMetricAlarm` (static threshold, `M of N`, the four missing data settings, percentile and low sample
  handling, metric math alarms, up to 5 actions of each kind, tags), `PutCompositeAlarm` (`ALARM() OK() INSUFFICIENT_DATA()
  TRUE FALSE NOT AND OR`, ARN or name references, cycle and unknown-alarm checks), `DescribeAlarms` (names, prefix, type, state,
  action prefix, paging), `DescribeAlarmsForMetric`, `DescribeAlarmHistory` (type, dates, order, paging), `DeleteAlarms`
  (a composite member is protected), `SetAlarmState`, `EnableAlarmActions`, `DisableAlarmActions`, `TagResource`, `UntagResource`,
  `ListTagsForResource`.
- Evaluation runs on the engine clock about once a minute per alarm (more often for short periods) and when the
  clock is moved. A state change writes history, then each action goes through the target dispatcher (queues, logs, event
  buses and any test stand-in); a failed action is recorded as failed history. Actions are not run when they are disabled,
  and not repeated while the state stays the same.
- Dashboards: `PutDashboard` (body checked for a widgets list with a type, place and size), `GetDashboard`,
  `ListDashboards` (prefix, paging), `DeleteDashboards` (all or nothing).

## Partial
- Alarm evaluation reads the period that holds the engine clock plus the earlier periods, so the newest period can be incomplete,
  as in the service. The wording of `StateReason` follows the service but is not byte for byte identical.
- Percentiles use the stored values exactly. The service estimates them from sketches, so large sets may differ slightly.
- When data is only partly missing and the setting is `missing`, the alarm goes to `INSUFFICIENT_DATA` unless the available
  datapoints already decide the state. The service documents this case loosely.
- Dashboard validation covers the widget shell, not every widget property.

## Not built
- `ThresholdMetricId` and the anomaly detection comparisons, `PutAnomalyDetector` and related calls.
- Insight rules, managed insight rules, metric streams, `GetMetricWidgetImage`, `ListManagedInsightRules`, `GetInsightRuleReport`.
- `SEARCH` expressions, cross-account and linked-account queries, `EntityMetricData`, `ActionsSuppressor`,
  `DescribeAlarms` parent and child filters, alarm mute rules and contributor insights.
