using LocalCloud.Client;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Pages.Sqs;

namespace LocalCloud.Desktop.PageChecks;

internal static class SqsChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new SqsOps(run.Root);
        T.Check("empty engine lists no queue", (await ops.ListAsync()).Count == 0);

        // Names.
        T.Check("standard name accepted", SqsOps.ValidName("orders", false));
        T.Check("fifo name needs the suffix", SqsOps.ValidName("orders.fifo", true) && !SqsOps.ValidName("orders", true));
        T.Check("space refused", !SqsOps.ValidName("bad name", false));
        T.Check("81 characters refused", !SqsOps.ValidName(new string('a', 81), false));

        // Create, list, describe.
        var url = await ops.CreateAsync("orders", new Dictionary<string, string> { ["VisibilityTimeout"] = "45", ["MessageRetentionPeriod"] = "86400" }, [("team", "billing")]);
        var queues = await ops.ListAsync();
        var orders = queues.Single();
        T.Check("created queue is listed with its settings", orders.Name == "orders" && orders.Visibility == 45 && orders.Retention == 86400 && !orders.Fifo && orders.Url == url);
        T.Check("queue has an ARN and a creation time", orders.Arn.EndsWith(":orders", StringComparison.Ordinal) && orders.Created.Year > 2000);
        T.Check("tags were stored at create", (await ops.TagsAsync(url))["team"] == "billing");
        T.Check("duplicate name with other settings refused", await T.Throws(() => ops.CreateAsync("orders", new Dictionary<string, string> { ["VisibilityTimeout"] = "10" }), "QueueNameExists"));

        // Update, policy, tags.
        await ops.SetAttributesAsync(url, new Dictionary<string, string> { ["VisibilityTimeout"] = "60", ["DelaySeconds"] = "0" });
        T.Check("settings can be changed", (await ops.DescribeAsync(url)).Visibility == 60);
        T.Check("out-of-range setting refused by the engine", await T.Throws(() => ops.SetAttributesAsync(url, new Dictionary<string, string> { ["VisibilityTimeout"] = "999999" })));
        var policy = SqsOps.AccessTemplate(orders.Arn, run.Connection.Account, "sqs:SendMessage");
        T.Check("policy template passes the structure check", PolicyCheck.Validate(policy, PolicyKind.Resource).All(i => !i.IsError));
        await ops.SetAttributesAsync(url, new Dictionary<string, string> { ["Policy"] = policy });
        T.Check("policy is stored", (await ops.DescribeAsync(url)).Policy.Contains("sqs:SendMessage", StringComparison.Ordinal));
        await ops.SetAttributesAsync(url, new Dictionary<string, string> { ["Policy"] = "" });
        T.Check("policy can be removed", (await ops.DescribeAsync(url)).Policy.Length == 0);
        await ops.SetTagsAsync(url, [("team", "ops"), ("env", "dev")]);
        var tags = await ops.TagsAsync(url);
        T.Check("tags are replaced, not merged", tags.Count == 2 && tags["team"] == "ops" && tags["env"] == "dev");
        await ops.SetTagsAsync(url, [("env", "dev")]);
        T.Check("a removed tag is untagged", (await ops.TagsAsync(url)).Count == 1);

        // Send and receive.
        var id = await ops.SendAsync(url, "hello world", 0, [("kind", "test")]);
        T.Check("send returns a message id", id.Length > 10);
        var counts = await ops.DescribeAsync(url);
        T.Check("the sent message is available", counts.Available == 1);
        var got = (await ops.ReceiveAsync(url, 10, 0, 30)).Single();
        T.Check("receive returns body, attributes and receipt", got.Body == "hello world" && got.Receipt.Length > 0 && got.Attributes.GetValueOrDefault("message:kind") == "test" && got.ReceiveCount == 1);
        counts = await ops.DescribeAsync(url);
        T.Check("a received message is in flight", counts.InFlight == 1 && counts.Available == 0);
        T.Check("empty poll returns nothing while it is hidden", (await ops.ReceiveAsync(url)).Count == 0);
        await ops.ChangeVisibilityAsync(url, got.Receipt, 0);
        var again = (await ops.ReceiveAsync(url, 10, 0, 30)).Single();
        T.Check("visibility zero brings it back with a higher count", again.ReceiveCount == 2);
        T.Check("delete message removes it", await ops.DeleteMessagesAsync(url, [again.Receipt]) == 1 && (await ops.DescribeAsync(url)).InFlight == 0);

        // Delay and purge.
        await ops.SendAsync(url, "later", 30);
        T.Check("a delayed message is counted as delayed", (await ops.DescribeAsync(url)).Delayed == 1);
        await ops.SendAsync(url, "now");
        await ops.PurgeAsync(url);
        counts = await ops.DescribeAsync(url);
        T.Check("purge empties the queue", counts.Available == 0 && counts.Delayed == 0);

        // FIFO.
        var fifoUrl = await ops.CreateAsync("jobs.fifo", new Dictionary<string, string> { ["ContentBasedDeduplication"] = "false" });
        await ops.SendAsync(fifoUrl, "one", 0, null, "g1", "d1");
        await ops.SendAsync(fifoUrl, "one", 0, null, "g1", "d1");
        await ops.SendAsync(fifoUrl, "two", 0, null, "g1", "d2");
        var fifo = await ops.DescribeAsync(fifoUrl);
        T.Check("fifo queue is marked fifo and drops the duplicate", fifo.Fifo && fifo.Available == 2);
        T.Check("fifo receive keeps order", (await ops.ReceiveAsync(fifoUrl, 2)).Select(m => m.Body).SequenceEqual(["one", "two"]));
        T.Check("fifo name without the suffix refused by the engine", await T.Throws(async () => { await run.Root.JsonAsync("sqs", "AmazonSQS.CreateQueue", new System.Text.Json.Nodes.JsonObject { ["QueueName"] = "plain", ["Attributes"] = new System.Text.Json.Nodes.JsonObject { ["FifoQueue"] = "true" } }); }));

        // Paging and prefix.
        for (var i = 0; i < 12; i++) await ops.CreateAsync($"batch-{i:00}", new Dictionary<string, string>());
        T.Check("every queue is listed", (await ops.ListAsync()).Count == 14);
        T.Check("a prefix narrows the list", (await ops.ListAsync("batch-")).Count == 12);
        foreach (var q in await ops.ListAsync("batch-")) await ops.DeleteAsync(q.Url);
        T.Check("deleted queues are gone", (await ops.ListAsync()).Count == 2);

        // Dead-letter queue and message move.
        var dlqUrl = await ops.CreateAsync("orders-dlq", new Dictionary<string, string>());
        var dlq = await ops.DescribeAsync(dlqUrl);
        await ops.SetAttributesAsync(url, new Dictionary<string, string> { ["RedrivePolicy"] = SqsOps.RedrivePolicy(dlq.Arn, 1), ["VisibilityTimeout"] = "1" });
        T.Check("redrive policy is read back", SqsOps.ParseRedrive((await ops.DescribeAsync(url)).RedrivePolicy) is { Max: 1 } r && r.Arn == dlq.Arn);
        T.Check("the dead-letter queue lists its source", (await ops.DeadLetterSourcesAsync(dlqUrl)).Contains(url));
        await ops.SendAsync(url, "poison");
        await ops.ReceiveAsync(url, 10, 0, 0);
        await ops.ReceiveAsync(url, 10, 0, 0);
        T.Check("a message received too often lands in the dead-letter queue", await T.Until(async () => (await ops.DescribeAsync(dlqUrl)).Available == 1));
        string handle = "";
        T.Check("a message move starts", await Try(async () => handle = await ops.StartMoveAsync(dlq.Arn, null)) && handle.Length > 0);
        T.Check("the move finishes and the message is back", await T.Until(async () => (await ops.MoveTasksAsync(dlq.Arn)).Any(t => t.Status == "COMPLETED"), 15) && (await ops.DescribeAsync(url)).Available >= 1);
        await ops.SetAttributesAsync(url, new Dictionary<string, string> { ["RedrivePolicy"] = "" });
        T.Check("redrive can be switched off", (await ops.DescribeAsync(url)).RedrivePolicy.Length == 0);

        // Delete and the errors that follow.
        await ops.DeleteAsync(dlqUrl);
        T.Check("describing a deleted queue fails", await T.Throws(() => ops.DescribeAsync(dlqUrl)));
        T.Check("sending to a missing queue fails", await T.Throws(() => ops.SendAsync(dlqUrl, "x")));
        T.Check("an empty body is refused by the engine", await T.Throws(() => ops.SendAsync(url, "")));

        // Denied.
        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new SqsOps(nobody).ListAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code.StartsWith("AccessDenied", StringComparison.Ordinal), denied?.Code + " " + denied?.Status);
        T.Check("the page words a denial as a denial", denied is not null && ConsolePage.Describe(denied).StartsWith(LocalCloud.Desktop.Services.Loc.T("kit.denied"), StringComparison.Ordinal));
        T.Check("an unknown operation is reported as not built", ConsolePage.Describe(new EngineException("NotImplemented", "x", 501)) == LocalCloud.Desktop.Services.Loc.T("kit.notBuilt"));
    }

    private static async Task<bool> Try(Func<Task> call)
    {
        try { await call(); return true; } catch (EngineException) { return false; }
    }
}
