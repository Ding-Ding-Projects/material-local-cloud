using LocalCloud.Desktop.Pages.Events;

namespace LocalCloud.Desktop.PageChecks;

internal static class EventsChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new EventsOps(run.Root);
        T.Check("the default bus is always there", (await ops.BusesAsync()).Select(b => b.Name).SequenceEqual(["default"]));
        await ops.CreateBusAsync("orders", "Order events", [("team", "shop")]);
        T.Check("a created bus is listed", (await ops.BusesAsync()).Select(b => b.Name).SequenceEqual(["default", "orders"]));
        T.Check("a duplicate bus is refused", await T.Throws(() => ops.CreateBusAsync("orders", "", []), "ResourceAlreadyExists"));
        T.Check("the default bus cannot be deleted", await T.Throws(() => ops.DeleteBusAsync("default"), "Validation"));
        await ops.AllowAsync("orders", "partner", "111122223333");
        T.Check("a policy statement is added to the bus", (await ops.BusesAsync()).Single(b => b.Name == "orders").Policy.Contains("partner", StringComparison.Ordinal));
        await ops.RevokeAsync("orders", "partner");
        T.Check("the statement can be removed", (await ops.BusesAsync()).Single(b => b.Name == "orders").Policy.Length == 0);

        // The pattern lab answers come from the engine.
        const string pattern = "{\"detail\":{\"amount\":[{\"numeric\":[\">\",40]}]}}";
        T.Check("a matching pattern matches", await ops.TestAsync(pattern, EventsOps.SampleEvent));
        T.Check("a pattern that does not apply does not match", !await ops.TestAsync("{\"source\":[\"other\"]}", EventsOps.SampleEvent));
        T.Check("a broken pattern is refused", await T.Throws(() => ops.TestAsync("{\"source\":\"x\"}", EventsOps.SampleEvent), "InvalidEventPattern"));
        T.Check("every pattern example in the lab is a valid pattern", await AllExamplesValid(ops));

        // Rules and targets.
        await ops.PutRuleAsync("orders", "big", pattern, null, true, "Big orders");
        await ops.PutRuleAsync("default", "tick", null, "rate(5 minutes)", true, "");
        var rules = await ops.RulesAsync("orders");
        T.Check("a rule is listed with its pattern", rules.Single() is { Name: "big", State: "ENABLED" } r && r.Pattern.Contains("numeric", StringComparison.Ordinal));
        T.Check("a scheduled rule is listed on the default bus", (await ops.RulesAsync("default")).Single() is { Name: "tick", Schedule: "rate(5 minutes)" });
        T.Check("a schedule on another bus is refused", await T.Throws(() => ops.PutRuleAsync("orders", "bad", null, "rate(1 minute)", true, ""), "Validation"));
        await ops.ToggleRuleAsync("orders", "big", false);
        T.Check("a rule can be disabled", (await ops.RulesAsync("orders")).Single().State == "DISABLED");
        await ops.PutTargetAsync("orders", "big", new TargetInfo("t1", $"arn:aws:sqs:{run.Connection.Region}:{run.Connection.Account}:sink", "", "", "Order from <who>", new Dictionary<string, string> { ["who"] = "$.detail.customer.name" }, "", 3, ""));
        var targets = await ops.TargetsAsync("orders", "big");
        T.Check("a target keeps its template and retry setting", targets.Single() is { Id: "t1", Template: "Order from <who>", MaxAttempts: 3 } t && t.Paths["who"] == "$.detail.customer.name");
        T.Check("a template naming an unknown value is refused", await T.Throws(() => ops.PutTargetAsync("orders", "big", new TargetInfo("t2", "arn:aws:sqs:us-east-1:000000000000:x", "", "", "<ghost>", new Dictionary<string, string>(), "", null, "")), "Validation"));
        await ops.RemoveTargetAsync("orders", "big", "t1");
        T.Check("a target can be removed", (await ops.TargetsAsync("orders", "big")).Count == 0);

        // Sending events.
        var sent = await ops.PutEventAsync("orders", "shop.orders", "Order Placed", "{\"amount\":50}");
        T.Check("an event is sent and gets an id", sent.EventId is { Length: > 10 } && sent.Error is null);
        var bad = await ops.PutEventAsync("orders", "shop.orders", "Order Placed", "{nope");
        T.Check("a malformed detail comes back as an error", bad.EventId is null && bad.Error!.Contains("MalformedDetail", StringComparison.Ordinal));

        // Schedules: next runs come from the shared reader.
        var runs = EventsPage.NextRunsText("rate(5 minutes)", 3).Split('\n');
        T.Check("next runs lists the requested number of times", runs.Length == 3 && runs[0].Contains("UTC", StringComparison.Ordinal));
        T.Check("a cron expression gives its times", EventsPage.NextRunsText("cron(0 12 * * ? *)", 2, DateTimeOffset.Parse("2026-11-30T10:00:00Z")).StartsWith("2026-11-30 12:00 UTC", StringComparison.Ordinal));
        T.Check("a bad expression says why", EventsPage.NextRunsText("rate(1 minutes)", 3).Contains("singular", StringComparison.Ordinal));

        // Archives and replays.
        await ops.CreateArchiveAsync("log", $"arn:aws:events:{run.Connection.Region}:{run.Connection.Account}:event-bus/orders", null, 7);
        await ops.PutEventAsync("orders", "shop.orders", "Order Placed", "{\"amount\":1}");
        var archive = (await ops.ArchivesAsync()).Single();
        T.Check("an archive counts the events it kept", archive is { Name: "log", State: "ENABLED", Retention: 7 } && archive.Events == 1 && archive.Bytes > 50);
        var arn = $"arn:aws:events:{run.Connection.Region}:{run.Connection.Account}:archive/log";
        var busArn = $"arn:aws:events:{run.Connection.Region}:{run.Connection.Account}:event-bus/orders";
        await ops.StartReplayAsync("again", arn, busArn, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddMinutes(1));
        T.Check("a replay is listed", await T.Until(async () => (await ops.ReplaysAsync()).Any(r => r.Name == "again")));
        T.Check("a replay finishes", await T.Until(async () => (await ops.ReplaysAsync()).Single(r => r.Name == "again").State == "COMPLETED", 20));
        T.Check("a finished replay cannot be cancelled", await T.Throws(() => ops.CancelReplayAsync("again"), "IllegalStatus"));
        await ops.DeleteArchiveAsync("log");
        T.Check("an archive can be deleted", (await ops.ArchivesAsync()).Count == 0);
        await ops.DeleteRuleAsync("orders", "big");
        await ops.DeleteBusAsync("orders");
        T.Check("a bus and its rules can be deleted", (await ops.BusesAsync()).Count == 1);

        // Denied.
        var nobody = new EventsOps(await run.NobodyAsync());
        T.Check("a caller with no permission is denied", await T.Throws(() => nobody.BusesAsync(), "AccessDenied") && await T.Throws(() => nobody.RulesAsync("default"), "AccessDenied"));
    }

    private static async Task<bool> AllExamplesValid(EventsOps ops)
    {
        foreach (var (_, pattern) in PatternLab.Examples)
            try { await ops.TestAsync(LocalCloud.Desktop.Pages.Kit.K.Compact(pattern), EventsOps.SampleEvent); }
            catch (LocalCloud.Client.EngineException) { return false; }
        return true;
    }
}
