using LocalCloud.Desktop.Pages.Logs;

namespace LocalCloud.Desktop.PageChecks;

internal static class LogsChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new LogsOps(run.Root);
        T.Check("no groups at first", (await ops.GroupsAsync()).Count == 0);

        await ops.CreateGroupAsync("/app/orders", [("team", "shop")]);
        var group = (await ops.GroupsAsync()).Single();
        T.Check("a created group is listed with its ARN and no retention", group.Name == "/app/orders" && group.Retention is null && group.Arn.Contains("log-group:/app/orders", StringComparison.Ordinal) && group.Created.Year > 2000);
        T.Check("tags were stored at create", (await ops.TagsAsync("/app/orders"))["team"] == "shop");
        T.Check("a duplicate group is refused", await T.Throws(() => ops.CreateGroupAsync("/app/orders"), "ResourceAlreadyExists"));
        await ops.SetTagsAsync("/app/orders", [("env", "dev")]);
        T.Check("tags are replaced", (await ops.TagsAsync("/app/orders")).Keys.SequenceEqual(["env"]));

        // Retention.
        await ops.SetRetentionAsync("/app/orders", 30);
        T.Check("retention can be set", (await ops.GroupsAsync()).Single().Retention == 30);
        T.Check("a retention outside the allowed list is refused", await T.Throws(() => ops.SetRetentionAsync("/app/orders", 4)));
        await ops.SetRetentionAsync("/app/orders", null);
        T.Check("retention can be removed", (await ops.GroupsAsync()).Single().Retention is null);

        // Streams and events.
        await ops.WriteAsync("/app/orders", "web-1", "INFO started", "ERROR payment failed code=402", "INFO done");
        await ops.WriteAsync("/app/orders", "web-2", "{\"level\":\"error\",\"latency\":340}", "{\"level\":\"info\",\"latency\":12}");
        var streams = await ops.StreamsAsync("/app/orders");
        T.Check("writing creates the streams", streams.Select(s => s.Name).SequenceEqual(["web-1", "web-2"]) && streams.All(s => s.LastEvent is not null));
        var all = await ops.EventsAsync("/app/orders");
        T.Check("every event comes back oldest first", all.Count == 5 && all[0].Message == "INFO started");
        T.Check("a text pattern filters", (await ops.EventsAsync("/app/orders", "ERROR")).Count == 1);
        T.Check("an OR pattern filters", (await ops.EventsAsync("/app/orders", "?ERROR ?done")).Count == 2);
        T.Check("a JSON pattern filters", (await ops.EventsAsync("/app/orders", "{ $.latency > 100 }")).Count == 1);
        T.Check("a stream limits the events", (await ops.EventsAsync("/app/orders", null, null, null, "web-2")).All(e => e.Stream == "web-2"));
        T.Check("a time range limits the events", (await ops.EventsAsync("/app/orders", null, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddMinutes(1))).Count == 5 && (await ops.EventsAsync("/app/orders", null, DateTimeOffset.UtcNow.AddDays(-3), DateTimeOffset.UtcNow.AddDays(-2))).Count == 0);
        var after = all[^1].Time.AddMilliseconds(1);
        await ops.WriteAsync("/app/orders", "web-1", "INFO later");
        T.Check("following from the last time finds only new events", (await ops.EventsAsync("/app/orders", null, after)).Select(e => e.Message).SequenceEqual(["INFO later"]));
        T.Check("a broken pattern is refused", await T.Throws(() => ops.EventsAsync("/app/orders", "{ $.latency >")));
        T.Check("events of a missing group fail", await T.Throws(() => ops.EventsAsync("/nothing"), "ResourceNotFound"));
        T.Check("exports carry every event", LogsOps.ToText(all).Split(Environment.NewLine).Length == 5 && LogsOps.ToJson(all).Contains("payment failed", StringComparison.Ordinal) && LogsOps.ToCsv(all).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length == 6);

        // Metric filters.
        await ops.PutMetricFilterAsync("/app/orders", new MetricFilterInfo("errors", "ERROR", "ErrorCount", "Shop", "1"));
        var filters = await ops.MetricFiltersAsync("/app/orders");
        T.Check("a metric filter is stored", filters.Single() is { Name: "errors", Pattern: "ERROR", Metric: "ErrorCount", Namespace: "Shop" });
        T.Check("a pattern is tested against sample lines", (await ops.TestPatternAsync("ERROR", ["INFO fine", "ERROR bad", "ERROR worse"])).Count == 2);
        await ops.DeleteMetricFilterAsync("/app/orders", "errors");
        T.Check("a metric filter can be deleted", (await ops.MetricFiltersAsync("/app/orders")).Count == 0);
        T.Check("a metric filter without a metric is refused", await T.Throws(() => ops.PutMetricFilterAsync("/app/orders", new MetricFilterInfo("bad", "ERROR", "", "", "1"))));

        // Subscription filters.
        var destination = $"arn:aws:lambda:{run.Connection.Region}:{run.Connection.Account}:function:sink";
        await ops.PutSubscriptionAsync("/app/orders", new SubscriptionInfo("to-sink", "ERROR", destination, ""));
        T.Check("a subscription filter is stored", (await ops.SubscriptionsAsync("/app/orders")).Single() is { Name: "to-sink", Destination: var d } && d == destination);
        await ops.DeleteSubscriptionAsync("/app/orders", "to-sink");
        T.Check("a subscription filter can be deleted", (await ops.SubscriptionsAsync("/app/orders")).Count == 0);

        // Insights.
        var now = DateTimeOffset.UtcNow;
        var rows = await ops.QueryAsync(["/app/orders"], "fields @timestamp, @message | sort @timestamp desc | limit 3", now.AddHours(-1), now.AddMinutes(1));
        T.Check("an Insights query returns rows and columns", rows.Status == "Complete" && rows.Rows.Count == 3 && rows.Columns.Contains("@message"));
        var stats = await ops.QueryAsync(["/app/orders"], "stats count(*) as events by @logStream", now.AddHours(-1), now.AddMinutes(1));
        T.Check("a stats query counts per stream", stats.Status == "Complete" && stats.Rows.Count == 2 && stats.Columns.Contains("events"));
        T.Check("results export to CSV", LogsOps.TableToCsv(stats.Columns, stats.Rows).Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length == 3);
        var bad = await T.Failure(() => ops.QueryAsync(["/app/orders"], "this is not a query", now.AddHours(-1), now));
        var failedQuery = bad is not null || (await ops.QueryAsync(["/app/orders"], "this is not a query", now.AddHours(-1), now)).Status == "Failed";
        T.Check("a broken query is refused or reported as failed", failedQuery);

        // Delete.
        await ops.DeleteStreamAsync("/app/orders", "web-2");
        T.Check("a stream can be deleted", (await ops.StreamsAsync("/app/orders")).Count == 1);
        await ops.DeleteGroupAsync("/app/orders");
        T.Check("a group can be deleted", (await ops.GroupsAsync()).Count == 0);
        T.Check("deleting it again fails", await T.Throws(() => ops.DeleteGroupAsync("/app/orders"), "ResourceNotFound"));

        // Denied.
        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new LogsOps(nobody).GroupsAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code);
    }
}
