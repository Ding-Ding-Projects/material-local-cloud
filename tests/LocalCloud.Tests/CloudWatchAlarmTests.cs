using System.Text.Json.Nodes;
using Amazon.CloudWatch;
using Amazon.CloudWatch.Model;
using LocalCloud.Services.CloudWatch;
using Statistic = Amazon.CloudWatch.Statistic;
using Xunit;

namespace LocalCloud.Tests;

public sealed class CloudWatchAlarmTests : IAsyncLifetime
{
    private const string Topic = "arn:aws:sns:us-east-1:000000000000:alerts";
    private EngineFixture _engine = null!;
    private readonly ObserveSupport.Capture _topic = new();

    public async Task InitializeAsync()
    {
        _engine = await EngineFixture.StartAsync();
        _topic.Install(_engine, "sns");
        // Evaluation reads the minute the clock is in, so never start a test in the last seconds of a minute.
        if (DateTime.UtcNow.Second >= 50) await Task.Delay(TimeSpan.FromSeconds(61 - DateTime.UtcNow.Second));
    }

    public async Task DisposeAsync() => await _engine.DisposeAsync();

    private CloudWatchService Service => _engine.Engine.Gateway.Services.OfType<CloudWatchService>().Single();
    private int Evaluate() => Service.Evaluate(force: true);

    private static PutMetricAlarmRequest Static(string name, string metric = "Load", string stat = "Maximum", double threshold = 5, int periods = 1, int? datapoints = null, string missing = "missing") => new()
    {
        AlarmName = name, Namespace = "App", MetricName = metric, Statistic = new Statistic(stat), Period = 60, EvaluationPeriods = periods, DatapointsToAlarm = datapoints,
        Threshold = threshold, ComparisonOperator = ComparisonOperator.GreaterThanThreshold, TreatMissingData = missing,
    };

    private static async Task<MetricAlarm> Get(AmazonCloudWatchClient cw, string name) => (await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNames = [name] })).MetricAlarms.Single();

    private static string State(MetricAlarm a) => a.StateValue.Value;

    [Fact]
    public async Task A_static_alarm_walks_from_no_data_to_alarm_to_ok_and_runs_its_actions_once_each()
    {
        using var cw = _engine.Cw();
        var request = Static("high", stat: "Minimum");
        request.AlarmActions = [Topic];
        request.OKActions = [Topic];
        await cw.PutMetricAlarmAsync(request);
        var created = await Get(cw, "high");
        Assert.Equal("INSUFFICIENT_DATA", State(created));
        Assert.Equal("arn:aws:cloudwatch:us-east-1:000000000000:alarm:high", created.AlarmArn);
        Assert.Equal(5, created.Threshold);

        await cw.PutAsync("App", "Load", CloudWatchKit.Minute(0), 10);
        Assert.Equal(1, Evaluate());
        var alarm = await Get(cw, "high");
        Assert.Equal("ALARM", State(alarm));
        Assert.Contains("Threshold Crossed: 1 out of the last 1 datapoint", alarm.StateReason);
        Assert.Equal(0, Evaluate());
        var first = Assert.Single(_topic.Received);
        var message = JsonNode.Parse(first.Payload)!;
        Assert.Equal("ALARM", (string)message["NewStateValue"]!);
        Assert.Equal("INSUFFICIENT_DATA", (string)message["OldStateValue"]!);
        Assert.Equal("high", (string)message["AlarmName"]!);
        Assert.Equal("arn:aws:cloudwatch:us-east-1:000000000000:alarm:high", first.SourceArn);

        await cw.PutAsync("App", "Load", CloudWatchKit.Minute(0).AddSeconds(5), 1);
        Assert.Equal(1, Evaluate());
        Assert.Equal("OK", State(await Get(cw, "high")));
        Assert.Equal(2, _topic.Received.Count);

        var history = (await cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { AlarmName = "high", ScanBy = ScanBy.TimestampAscending })).AlarmHistoryItems;
        Assert.Equal(["ConfigurationUpdate", "StateUpdate", "Action", "StateUpdate", "Action"], history.Select(h => h.HistoryItemType.Value));
        Assert.Contains("from INSUFFICIENT_DATA to ALARM", history[1].HistorySummary);
        Assert.Contains("Successfully executed action " + Topic, history[2].HistorySummary);
        Assert.Equal("ALARM", (string)JsonNode.Parse(history[1].HistoryData)!["newState"]!["stateValue"]!);
    }

    [Fact]
    public async Task M_out_of_N_needs_enough_breaching_datapoints_and_missing_data_follows_the_setting()
    {
        using var cw = _engine.Cw();
        await cw.PutMetricAlarmAsync(Static("mofn", periods: 3, datapoints: 2));
        await cw.PutAsync("App", "Load", CloudWatchKit.Minute(2), 10);
        await cw.PutAsync("App", "Load", CloudWatchKit.Minute(1), 1);
        Evaluate();
        Assert.Equal("INSUFFICIENT_DATA", State(await Get(cw, "mofn")));
        await cw.PutAsync("App", "Load", CloudWatchKit.Minute(0), 10);
        Evaluate();
        var alarm = await Get(cw, "mofn");
        Assert.Equal("ALARM", State(alarm));
        Assert.Contains("2 out of the last 3 datapoints", alarm.StateReason);
        Assert.Contains("minimum 2 datapoints for OK -> ALARM", alarm.StateReason);
        await cw.PutMetricAlarmAsync(Static("good", periods: 3, datapoints: 2, threshold: 50));
        Evaluate();
        Assert.Equal("OK", State(await Get(cw, "good")));
    }

    [Fact]
    public async Task The_four_missing_data_settings_decide_the_state_when_nothing_arrives()
    {
        using var cw = _engine.Cw();
        foreach (var setting in new[] { "breaching", "notBreaching", "missing", "ignore" }) await cw.PutMetricAlarmAsync(Static("none-" + setting, metric: "Quiet", missing: setting));
        Evaluate();
        Assert.Equal("ALARM", State(await Get(cw, "none-breaching")));
        Assert.Equal("OK", State(await Get(cw, "none-notBreaching")));
        Assert.Equal("INSUFFICIENT_DATA", State(await Get(cw, "none-missing")));
        Assert.Equal("INSUFFICIENT_DATA", State(await Get(cw, "none-ignore")));
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "none-ignore", StateValue = StateValue.OK, StateReason = "pinned" });
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "none-missing", StateValue = StateValue.OK, StateReason = "pinned" });
        Evaluate();
        Assert.Equal("OK", State(await Get(cw, "none-ignore")));
        Assert.Equal("INSUFFICIENT_DATA", State(await Get(cw, "none-missing")));
    }

    [Fact]
    public async Task Data_that_ages_out_of_the_window_returns_the_alarm_to_insufficient_data_on_the_engine_clock()
    {
        using var cw = _engine.Cw();
        await cw.PutMetricAlarmAsync(Static("aging"));
        await cw.PutAsync("App", "Load", CloudWatchKit.Minute(0), 10);
        Evaluate();
        Assert.Equal("ALARM", State(await Get(cw, "aging")));
        _engine.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal("INSUFFICIENT_DATA", State(await Get(cw, "aging")));
    }

    [Fact]
    public async Task Actions_do_not_run_while_disabled_and_a_failed_action_is_recorded()
    {
        using var cw = _engine.Cw();
        var request = Static("quiet");
        request.AlarmActions = [Topic, "arn:aws:automate:us-east-1:ec2:stop"];
        await cw.PutMetricAlarmAsync(request);
        await cw.DisableAlarmActionsAsync(new DisableAlarmActionsRequest { AlarmNames = ["quiet", "not-there"] });
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "quiet", StateValue = StateValue.ALARM, StateReason = "test" });
        Assert.Empty(_topic.Received);
        Assert.False((await Get(cw, "quiet")).ActionsEnabled);
        await cw.EnableAlarmActionsAsync(new EnableAlarmActionsRequest { AlarmNames = ["quiet"] });
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "quiet", StateValue = StateValue.OK, StateReason = "test" });
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "quiet", StateValue = StateValue.ALARM, StateReason = "again" });
        Assert.Single(_topic.Received);
        var actions = (await cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { AlarmName = "quiet", HistoryItemType = HistoryItemType.Action })).AlarmHistoryItems;
        Assert.Contains(actions, a => a.HistorySummary.StartsWith("Failed to execute action arn:aws:automate"));
        Assert.Contains(actions, a => a.HistorySummary.StartsWith("Successfully executed action " + Topic));
    }

    [Fact]
    public async Task SetAlarmState_sets_the_state_and_checks_its_input()
    {
        using var cw = _engine.Cw();
        await cw.PutMetricAlarmAsync(Static("manual"));
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "manual", StateValue = StateValue.ALARM, StateReason = "by hand", StateReasonData = """{"why":"test"}""" });
        var alarm = await Get(cw, "manual");
        Assert.Equal("by hand", alarm.StateReason);
        Assert.Equal("""{"why":"test"}""", alarm.StateReasonData);
        Assert.Equal("ResourceNotFound", await CloudWatchKit.CodeAsync(() => cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "ghost", StateValue = StateValue.OK, StateReason = "x" })));
        Assert.Equal("InvalidFormat", await CloudWatchKit.CodeAsync(() => cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "manual", StateValue = StateValue.OK, StateReason = "x", StateReasonData = "{not json" })));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "manual", StateValue = new StateValue("MAYBE"), StateReason = "x" })));
    }

    [Fact]
    public async Task A_composite_alarm_follows_its_rule_and_cannot_be_broken_by_deleting_a_member()
    {
        using var cw = _engine.Cw();
        await cw.PutMetricAlarmAsync(Static("a", metric: "A"));
        await cw.PutMetricAlarmAsync(Static("b", metric: "B"));
        var composite = new PutCompositeAlarmRequest { AlarmName = "both", AlarmRule = "ALARM(\"a\") AND NOT ALARM(\"b\")", AlarmActions = [Topic] };
        await cw.PutCompositeAlarmAsync(composite);
        Assert.Equal("INSUFFICIENT_DATA", (await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmTypes = ["CompositeAlarm"] })).CompositeAlarms.Single().StateValue.Value);
        await cw.PutAsync("App", "A", CloudWatchKit.Minute(0), 10);
        await cw.PutAsync("App", "B", CloudWatchKit.Minute(0), 1);
        Evaluate();
        var result = (await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNames = ["both"] })).CompositeAlarms.Single();
        Assert.Equal("ALARM", result.StateValue.Value);
        Assert.Equal("ALARM(\"a\") AND NOT ALARM(\"b\")", result.AlarmRule);
        Assert.Single(_topic.Received);
        await cw.PutAsync("App", "B", CloudWatchKit.Minute(0), 10);
        Evaluate();
        Assert.Equal("OK", (await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNames = ["both"] })).CompositeAlarms.Single().StateValue.Value);
        Assert.Equal("ConflictException", await CloudWatchKit.CodeAsync(() => cw.DeleteAlarmsAsync(new DeleteAlarmsRequest { AlarmNames = ["a"] })));
        await cw.DeleteAlarmsAsync(new DeleteAlarmsRequest { AlarmNames = ["both", "a"] });
        Assert.Single((await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest())).MetricAlarms);
    }

    [Fact]
    public async Task Bad_composite_rules_are_refused()
    {
        using var cw = _engine.Cw();
        await cw.PutMetricAlarmAsync(Static("a"));
        foreach (var rule in new[] { "ALARM(\"missing\")", "ALARM(\"a\"", "ALARM(\"a\") AND", "MAYBE(\"a\")", "ALARM(\"a\") XOR OK(\"a\")", "", "ALARM(arn:aws:s3:::bucket)", "ALARM(\"self\")" })
            Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutCompositeAlarmAsync(new PutCompositeAlarmRequest { AlarmName = "self", AlarmRule = rule })));
        await cw.PutCompositeAlarmAsync(new PutCompositeAlarmRequest { AlarmName = "one", AlarmRule = "TRUE" });
        await cw.PutCompositeAlarmAsync(new PutCompositeAlarmRequest { AlarmName = "two", AlarmRule = "ALARM(arn:aws:cloudwatch:us-east-1:000000000000:alarm:one) OR FALSE" });
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutCompositeAlarmAsync(new PutCompositeAlarmRequest { AlarmName = "one", AlarmRule = "OK(\"two\")" })));
        Assert.Equal("NotImplemented", await CloudWatchKit.CodeAsync(() => cw.PutCompositeAlarmAsync(new PutCompositeAlarmRequest { AlarmName = "x", AlarmRule = "TRUE", ActionsSuppressor = "a" })));
    }

    [Fact]
    public async Task An_alarm_on_metric_math_evaluates_the_expression()
    {
        using var cw = _engine.Cw();
        await cw.PutAsync("App", "Errors", CloudWatchKit.Minute(0), 6);
        await cw.PutAsync("App", "Requests", CloudWatchKit.Minute(0), 100);
        MetricDataQuery Stat(string id, string name) => new() { Id = id, ReturnData = false, MetricStat = new MetricStat { Metric = new Metric { Namespace = "App", MetricName = name }, Period = 60, Stat = "Sum" } };
        await cw.PutMetricAlarmAsync(new PutMetricAlarmRequest
        {
            AlarmName = "rate", EvaluationPeriods = 1, Threshold = 5, ComparisonOperator = ComparisonOperator.GreaterThanThreshold,
            Metrics = [Stat("e", "Errors"), Stat("r", "Requests"), new MetricDataQuery { Id = "pct", Expression = "e / r * 100", ReturnData = true }],
        });
        Evaluate();
        var alarm = (await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNames = ["rate"] })).MetricAlarms.Single();
        Assert.Equal("ALARM", State(alarm));
        Assert.Equal(3, alarm.Metrics.Count);
        Assert.Equal("e / r * 100", alarm.Metrics.Single(m => m.Id == "pct").Expression);
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutMetricAlarmAsync(new PutMetricAlarmRequest
        {
            AlarmName = "two", EvaluationPeriods = 1, Threshold = 5, ComparisonOperator = ComparisonOperator.GreaterThanThreshold, Metrics = [Stat("e", "Errors")],
        })));
    }

    [Fact]
    public async Task A_percentile_alarm_can_ignore_periods_with_too_few_samples()
    {
        using var cw = _engine.Cw();
        var t = CloudWatchKit.Minute(0);
        await cw.PutMetricDataAsync(new PutMetricDataRequest { Namespace = "App", MetricData = [new MetricDatum { MetricName = "Time", Timestamp = t, Values = [100, 200, 300] }] });
        PutMetricAlarmRequest Percentile(string name, string low) => new()
        {
            AlarmName = name, Namespace = "App", MetricName = "Time", ExtendedStatistic = "p99", Period = 60, EvaluationPeriods = 1, Threshold = 150, ComparisonOperator = ComparisonOperator.GreaterThanThreshold,
            EvaluateLowSampleCountPercentile = low,
        };
        await cw.PutMetricAlarmAsync(Percentile("evaluate", "evaluate"));
        await cw.PutMetricAlarmAsync(Percentile("ignore", "ignore"));
        Evaluate();
        Assert.Equal("ALARM", State(await Get(cw, "evaluate")));
        Assert.Equal("INSUFFICIENT_DATA", State(await Get(cw, "ignore")));
    }

    [Fact]
    public async Task Alarms_are_described_filtered_and_paged_and_found_by_metric()
    {
        using var cw = _engine.Cw();
        foreach (var n in new[] { "web-1", "web-2", "web-3", "db-1" }) await cw.PutMetricAlarmAsync(Static(n, metric: n.StartsWith("web") ? "Web" : "Db"));
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "web-2", StateValue = StateValue.ALARM, StateReason = "x" });
        var prefixed = await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNamePrefix = "web", MaxRecords = 2 });
        Assert.Equal(["web-1", "web-2"], prefixed.MetricAlarms.Select(a => a.AlarmName));
        var rest = await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNamePrefix = "web", MaxRecords = 2, NextToken = prefixed.NextToken });
        Assert.Equal(["web-3"], rest.MetricAlarms.Select(a => a.AlarmName));
        Assert.Null(rest.NextToken);
        Assert.Equal("web-2", (await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { StateValue = StateValue.ALARM })).MetricAlarms.Single().AlarmName);
        Assert.Equal(4, (await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmTypes = ["MetricAlarm"] })).MetricAlarms.Count);
        Assert.Empty((await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmTypes = ["CompositeAlarm"] })).MetricAlarms);
        Assert.Equal(3, (await cw.DescribeAlarmsForMetricAsync(new DescribeAlarmsForMetricRequest { Namespace = "App", MetricName = "Web" })).MetricAlarms.Count);
        Assert.Empty((await cw.DescribeAlarmsForMetricAsync(new DescribeAlarmsForMetricRequest { Namespace = "App", MetricName = "Web", Dimensions = [new Dimension { Name = "x", Value = "y" }] })).MetricAlarms);
        Assert.Equal("InvalidParameterCombination", await CloudWatchKit.CodeAsync(() => cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNames = ["web-1"], AlarmNamePrefix = "web" })));
        Assert.Equal("InvalidNextToken", await CloudWatchKit.CodeAsync(() => cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { NextToken = "%%" })));
    }

    [Fact]
    public async Task Putting_an_alarm_again_replaces_its_settings_but_keeps_its_state_and_checks_every_field()
    {
        using var cw = _engine.Cw();
        await cw.PutMetricAlarmAsync(Static("keep"));
        await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "keep", StateValue = StateValue.ALARM, StateReason = "x" });
        await cw.PutMetricAlarmAsync(Static("keep", threshold: 9));
        var kept = await Get(cw, "keep");
        Assert.Equal("ALARM", State(kept));
        Assert.Equal(9, kept.Threshold);
        var bad = new Dictionary<string, Action<PutMetricAlarmRequest>>
        {
            ["comparison"] = r => r.ComparisonOperator = new ComparisonOperator("Sideways"),
            ["datapoints"] = r => r.DatapointsToAlarm = 5,
            ["period"] = r => r.Period = 45,
            ["window"] = r => { r.Period = 3600; r.EvaluationPeriods = 200; },
            ["missing"] = r => r.TreatMissingData = "who-knows",
            ["both"] = r => r.ExtendedStatistic = "p99",
            ["unit"] = r => r.Unit = new StandardUnit("Parsecs"),
            ["namespace"] = r => r.Namespace = ":bad",
            ["actions"] = r => r.AlarmActions = ["not-an-arn"],
            ["toomany"] = r => r.AlarmActions = [.. Enumerable.Range(0, 6).Select(i => $"arn:aws:sns:us-east-1:000000000000:t{i}")],
        };
        foreach (var (label, change) in bad)
        {
            var request = Static("bad-" + label);
            change(request);
            Assert.True(await CloudWatchKit.CodeAsync(() => cw.PutMetricAlarmAsync(request)) is "InvalidParameterValue" or "InvalidParameterCombination", label);
        }
        var noThreshold = Static("bad-threshold");
        noThreshold.Threshold = null;
        Assert.Equal("MissingParameter", await CloudWatchKit.CodeAsync(() => cw.PutMetricAlarmAsync(noThreshold)));
        var anomaly = Static("bad-anomaly");
        anomaly.ComparisonOperator = ComparisonOperator.LessThanLowerOrGreaterThanUpperThreshold;
        Assert.Equal("NotImplemented", await CloudWatchKit.CodeAsync(() => cw.PutMetricAlarmAsync(anomaly)));
        Assert.Empty((await cw.DescribeAlarmsAsync(new DescribeAlarmsRequest { AlarmNamePrefix = "bad-" })).MetricAlarms);
    }

    [Fact]
    public async Task Tags_are_added_listed_and_removed_on_an_alarm()
    {
        using var cw = _engine.Cw();
        var request = Static("tagged");
        request.Tags = [new Tag { Key = "team", Value = "blue" }];
        await cw.PutMetricAlarmAsync(request);
        const string arn = "arn:aws:cloudwatch:us-east-1:000000000000:alarm:tagged";
        await cw.TagResourceAsync(new TagResourceRequest { ResourceARN = arn, Tags = [new Tag { Key = "env", Value = "dev" }] });
        Assert.Equal(["env", "team"], (await cw.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceARN = arn })).Tags.Select(t => t.Key));
        await cw.UntagResourceAsync(new UntagResourceRequest { ResourceARN = arn, TagKeys = ["team"] });
        Assert.Equal("env", (await cw.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceARN = arn })).Tags.Single().Key);
        Assert.Equal("ResourceNotFoundException", await CloudWatchKit.CodeAsync(() => cw.ListTagsForResourceAsync(new ListTagsForResourceRequest { ResourceARN = "arn:aws:cloudwatch:us-east-1:000000000000:alarm:none" })));
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.TagResourceAsync(new TagResourceRequest { ResourceARN = arn, Tags = [new Tag { Key = "aws:x", Value = "" }] })));
    }

    [Fact]
    public async Task History_can_be_filtered_ordered_and_paged()
    {
        using var cw = _engine.Cw();
        await cw.PutMetricAlarmAsync(Static("hist"));
        for (var i = 0; i < 5; i++) await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "hist", StateValue = i % 2 == 0 ? StateValue.ALARM : StateValue.OK, StateReason = "n" + i });
        var states = await cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { AlarmName = "hist", HistoryItemType = HistoryItemType.StateUpdate, MaxRecords = 2 });
        Assert.Equal(2, states.AlarmHistoryItems.Count);
        Assert.NotNull(states.NextToken);
        var more = await cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { AlarmName = "hist", HistoryItemType = HistoryItemType.StateUpdate, MaxRecords = 2, NextToken = states.NextToken });
        Assert.Equal(2, more.AlarmHistoryItems.Count);
        Assert.Equal(5, (await cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { HistoryItemType = HistoryItemType.StateUpdate })).AlarmHistoryItems.Count);
        Assert.Empty((await cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { AlarmName = "hist", StartDate = DateTime.UtcNow.AddHours(1) })).AlarmHistoryItems);
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { HistoryItemType = new HistoryItemType("Nope") })));
    }

    [Fact]
    public async Task Alarms_and_their_state_survive_a_restart()
    {
        using (var cw = _engine.Cw())
        {
            await cw.PutMetricAlarmAsync(Static("durable"));
            await cw.SetAlarmStateAsync(new SetAlarmStateRequest { AlarmName = "durable", StateValue = StateValue.ALARM, StateReason = "kept" });
        }
        await _engine.RestartAsync();
        using var after = _engine.Cw();
        var alarm = await Get(after, "durable");
        Assert.Equal("ALARM", State(alarm));
        Assert.Equal("kept", alarm.StateReason);
    }

    [Fact]
    public async Task Evaluating_from_many_threads_records_one_transition_and_runs_the_action_once()
    {
        using var cw = _engine.Cw();
        var request = Static("race");
        request.AlarmActions = [Topic];
        await cw.PutMetricAlarmAsync(request);
        await cw.PutAsync("App", "Load", CloudWatchKit.Minute(0), 10);
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Evaluate())));
        Assert.Single(_topic.Received);
        Assert.Single((await cw.DescribeAlarmHistoryAsync(new DescribeAlarmHistoryRequest { AlarmName = "race", HistoryItemType = HistoryItemType.StateUpdate })).AlarmHistoryItems);
    }

    [Fact]
    public async Task A_caller_may_only_touch_the_alarms_its_policy_names()
    {
        var (user, _) = await _engine.UserAsync("ops", SecurityKit.Allow("cloudwatch:PutMetricAlarm", "arn:aws:cloudwatch:us-east-1:000000000000:alarm:ops-*"));
        using var cw = _engine.Cw(user);
        await cw.PutMetricAlarmAsync(Static("ops-one"));
        Assert.Equal("AccessDeniedException", await CloudWatchKit.CodeAsync(() => cw.PutMetricAlarmAsync(Static("other"))));
        Assert.Equal("AccessDeniedException", await CloudWatchKit.CodeAsync(() => cw.DeleteAlarmsAsync(new DeleteAlarmsRequest { AlarmNames = ["ops-one"] })));
    }

    [Fact]
    public async Task Dashboards_are_stored_listed_replaced_and_deleted()
    {
        using var cw = _engine.Cw();
        const string body = """{"widgets":[{"type":"metric","x":0,"y":0,"width":12,"height":6,"properties":{"metrics":[["App","Load"]],"period":60}},{"type":"text","x":12,"y":0,"width":12,"height":6,"properties":{"markdown":"hi"}}]}""";
        Assert.Empty((await cw.PutDashboardAsync(new PutDashboardRequest { DashboardName = "main", DashboardBody = body })).DashboardValidationMessages);
        await cw.PutDashboardAsync(new PutDashboardRequest { DashboardName = "other", DashboardBody = "{}" });
        var got = await cw.GetDashboardAsync(new GetDashboardRequest { DashboardName = "main" });
        Assert.Equal(body, got.DashboardBody);
        Assert.Equal("arn:aws:cloudwatch::000000000000:dashboard/main", got.DashboardArn);
        var entries = (await cw.ListDashboardsAsync(new ListDashboardsRequest { DashboardNamePrefix = "ma" })).DashboardEntries;
        Assert.Equal("main", entries.Single().DashboardName);
        Assert.Equal(body.Length, entries.Single().Size);
        Assert.Equal(2, (await cw.ListDashboardsAsync(new ListDashboardsRequest())).DashboardEntries.Count);
        await cw.PutDashboardAsync(new PutDashboardRequest { DashboardName = "main", DashboardBody = "{\"widgets\":[]}" });
        Assert.Equal("{\"widgets\":[]}", (await cw.GetDashboardAsync(new GetDashboardRequest { DashboardName = "main" })).DashboardBody);
        Assert.Equal("DashboardNotFoundError", await CloudWatchKit.CodeAsync(() => cw.DeleteDashboardsAsync(new DeleteDashboardsRequest { DashboardNames = ["main", "ghost"] })));
        Assert.Equal(2, (await cw.ListDashboardsAsync(new ListDashboardsRequest())).DashboardEntries.Count);
        await cw.DeleteDashboardsAsync(new DeleteDashboardsRequest { DashboardNames = ["main", "other"] });
        Assert.Empty((await cw.ListDashboardsAsync(new ListDashboardsRequest())).DashboardEntries);
        Assert.Equal("DashboardNotFoundError", await CloudWatchKit.CodeAsync(() => cw.GetDashboardAsync(new GetDashboardRequest { DashboardName = "main" })));
    }

    [Fact]
    public async Task A_dashboard_body_that_is_not_valid_is_refused_with_the_paths_that_are_wrong()
    {
        using var cw = _engine.Cw();
        foreach (var body in new[] { "not json", "[]", """{"widgets":{}}""", """{"widgets":[{"x":0}]}""", """{"widgets":[{"type":"text","width":40}]}""", """{"widgets":["a"]}""" })
            Assert.Equal("DashboardInvalidInputError", await CloudWatchKit.CodeAsync(() => cw.PutDashboardAsync(new PutDashboardRequest { DashboardName = "bad", DashboardBody = body })));
        var error = await Assert.ThrowsAsync<DashboardInvalidInputErrorException>(() => cw.PutDashboardAsync(new PutDashboardRequest { DashboardName = "bad", DashboardBody = """{"widgets":[{"type":"text","width":40}]}""" }));
        Assert.Contains(error.DashboardValidationMessages, m => m.DataPath == "/widgets/0/width");
        Assert.Equal("InvalidParameterValue", await CloudWatchKit.CodeAsync(() => cw.PutDashboardAsync(new PutDashboardRequest { DashboardName = "bad name", DashboardBody = "{}" })));
        Assert.Empty((await cw.ListDashboardsAsync(new ListDashboardsRequest())).DashboardEntries);
    }
}
