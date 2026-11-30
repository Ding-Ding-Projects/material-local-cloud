using LocalCloud.Desktop.Pages.CloudWatch;

namespace LocalCloud.Desktop.PageChecks;

internal static class CloudWatchChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new CloudWatchOps(run.Root);
        T.Check("no metrics at first", (await ops.MetricsAsync()).Count == 0);

        await ops.PutDataAsync("Custom/App", "Latency", 40, [("Host", "a")], "Milliseconds");
        await ops.PutDataAsync("Custom/App", "Latency", 20, [("Host", "a")], "Milliseconds");
        var metrics = await ops.MetricsAsync();
        T.Check("a put metric is listed with its dimension", metrics.Count == 1 && metrics[0] is { Namespace: "Custom/App", Name: "Latency" } && metrics[0].DimensionText == "Host=a");
        T.Check("a reserved namespace is refused", await T.Throws(() => ops.PutDataAsync("AWS/Custom", "x", 1, [], "None"), "InvalidParameter"));
        T.Check("a bad dimension list parses to nothing harmful", CloudWatchPage.ParseDimensions("Host=a, =x, nonsense, Env = dev").SequenceEqual([("Host", "a"), ("Env", "dev")]));

        var now = DateTimeOffset.UtcNow;
        var sum = await ops.SeriesAsync(metrics[0], "Sum", 60, now.AddHours(-1), now.AddMinutes(1));
        T.Check("a series sums the points of a period", sum.Count >= 1 && Math.Abs(sum.Sum(p => p.Value) - 60) < 1e-6);
        var doubled = await ops.ExpressionAsync(metrics[0], "Sum", 60, "m1 * 2", now.AddHours(-1), now.AddMinutes(1));
        T.Check("metric math doubles the series", doubled.Count == sum.Count && Math.Abs(doubled.Sum(p => p.Value) - 120) < 1e-6);
        T.Check("a broken expression is refused", await T.Throws(() => ops.ExpressionAsync(metrics[0], "Sum", 60, "m1 +", now.AddHours(-1), now), "InvalidParameter"));

        // Alarms.
        var draft = new AlarmDraft("latency-high", "too slow", "Custom/App", "Latency", [("Host", "a")], "Average", 60, 1, 1, 30, "GreaterThanThreshold", "missing", [], [], true);
        await ops.PutAlarmAsync(draft);
        var alarm = (await ops.AlarmsAsync()).Single();
        T.Check("a new alarm has no data and shows its condition", alarm is { Name: "latency-high", State: "INSUFFICIENT_DATA", Composite: false } && alarm.Condition.Contains("Average Latency > 30", StringComparison.Ordinal));
        T.Check("an alarm knows its metric", alarm.Metric is { Name: "Latency" });
        await ops.SetStateAsync("latency-high", "ALARM", "tried by hand");
        var set = (await ops.AlarmsAsync()).Single();
        T.Check("the state can be set by hand", set.State == "ALARM" && set.Reason == "tried by hand");
        var history = await ops.HistoryAsync("latency-high");
        T.Check("history shows the state change", history.Any(h => h.Type == "StateUpdate" && h.Summary.Contains("to ALARM", StringComparison.Ordinal)) && history.Any(h => h.Type == "ConfigurationUpdate"));
        await ops.ActionsAsync(["latency-high"], false);
        T.Check("actions can be turned off", !(await ops.AlarmsAsync()).Single().ActionsEnabled);
        T.Check("an alarm with more datapoints than periods is refused", await T.Throws(() => ops.PutAlarmAsync(draft with { Name = "bad", DatapointsToAlarm = 5 }), "InvalidParameter"));
        await ops.PutAlarmAsync(draft with { Name = "latency-math", Expression = "m1 / 2", ExpressionId = "half", Threshold = 5 });
        T.Check("a metric math alarm is stored", (await ops.AlarmsAsync()).Single(a => a.Name == "latency-math").Math);
        await ops.PutCompositeAsync("any-slow", "ALARM(\"latency-high\") OR ALARM(\"latency-math\")", "", []);
        var composite = (await ops.AlarmsAsync()).Single(a => a.Name == "any-slow");
        T.Check("a composite alarm keeps its rule", composite.Composite && composite.Rule.Contains("latency-high", StringComparison.Ordinal));
        T.Check("a rule naming a missing alarm is refused", await T.Throws(() => ops.PutCompositeAsync("broken", "ALARM(\"ghost\")", "", []), "InvalidParameter"));
        T.Check("a member of a composite cannot be deleted", await T.Throws(() => ops.DeleteAlarmsAsync(["latency-high"]), "Conflict"));
        await ops.DeleteAlarmsAsync(["any-slow", "latency-math", "latency-high"]);
        T.Check("alarms can be deleted", (await ops.AlarmsAsync()).Count == 0);

        // Dashboards.
        await ops.PutDashboardAsync("main", "{\"widgets\":[]}");
        var appended = CloudWatchPage.AppendWidget(await ops.DashboardBodyAsync("main"), CloudWatchPage.MetricWidget("Latency", metrics[0], "Sum", 60, 0, 0));
        T.Check("a widget is appended to the dashboard", appended is not null && appended.Contains("Latency", StringComparison.Ordinal));
        await ops.PutDashboardAsync("main", appended!);
        var second = CloudWatchPage.AppendWidget(appended!, CloudWatchPage.MetricWidget("Again", metrics[0], "Average", 60, 0, 0));
        T.Check("the next widget goes lower", second is not null && System.Text.Json.Nodes.JsonNode.Parse(second)!["widgets"]![1]!["y"]!.GetValue<int>() == 6);
        T.Check("a body that is not a dashboard is not changed", CloudWatchPage.AppendWidget("[1]", CloudWatchPage.MetricWidget("x", metrics[0], "Sum", 60, 0, 0)) is null);
        var list = await ops.DashboardsAsync();
        T.Check("a dashboard is listed with its size", list.Count == 1 && list[0].Name == "main" && list[0].Size > 20);
        var refused = await T.Failure(() => ops.PutDashboardAsync("bad", "{\"widgets\":[{\"type\":\"text\",\"width\":40}]}"));
        T.Check("an invalid dashboard is refused and says where", refused is { Code: "DashboardInvalidInputError" } && refused.Message.Contains("/widgets/0/width", StringComparison.Ordinal));
        await ops.DeleteDashboardsAsync(["main"]);
        T.Check("a dashboard can be deleted", (await ops.DashboardsAsync()).Count == 0);

        // Denied.
        var nobody = new CloudWatchOps(await run.NobodyAsync());
        T.Check("a caller with no permission is denied", await T.Throws(() => nobody.MetricsAsync(), "AccessDenied") && await T.Throws(() => nobody.AlarmsAsync(), "AccessDenied"));
    }
}
