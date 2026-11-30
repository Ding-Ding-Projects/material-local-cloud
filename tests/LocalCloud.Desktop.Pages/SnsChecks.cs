using LocalCloud.Client;
using LocalCloud.Desktop.Pages.Kit;
using LocalCloud.Desktop.Pages.Sns;
using LocalCloud.Desktop.Pages.Sqs;
using LocalCloud.Desktop.Services;

namespace LocalCloud.Desktop.PageChecks;

/// <summary>The console's topic calls against a real engine: the same calls the SNS page makes, without a window.</summary>
internal static class SnsChecks
{
    public static async Task Run(EngineRun run)
    {
        var ops = new SnsOps(run.Root);
        var sqs = new SqsOps(run.Root);
        T.Check("empty engine lists no topic", (await ops.ListAsync()).Count == 0);

        // Names.
        T.Check("standard name accepted", SnsOps.ValidName("orders", false));
        T.Check("fifo name needs the suffix", SnsOps.ValidName("orders.fifo", true) && !SnsOps.ValidName("orders", true));
        T.Check("space refused", !SnsOps.ValidName("bad name", false));

        // Create, list, describe.
        var arn = await ops.CreateAsync("orders", new Dictionary<string, string> { ["DisplayName"] = "Orders" }, [("team", "billing")]);
        var orders = (await ops.ListAsync()).Single();
        T.Check("created topic is listed with its settings", orders.Name == "orders" && orders.DisplayName == "Orders" && !orders.Fifo && orders.Arn == arn);
        T.Check("topic has a default policy and a signature version", orders.Policy.Contains("SNS:Publish", StringComparison.Ordinal) && orders.Signature == "1");
        T.Check("tags were stored at create", (await ops.TagsAsync(arn))["team"] == "billing");
        T.Check("a different setting for an existing name is refused", await T.Throws(() => ops.CreateAsync("orders", new Dictionary<string, string> { ["DisplayName"] = "Other" }), "InvalidParameter"));

        // Update, policy, tags.
        await ops.SetAttributeAsync(arn, "DisplayName", "Order events");
        await ops.SetAttributeAsync(arn, "SignatureVersion", "2");
        var changed = await ops.DescribeAsync(arn);
        T.Check("settings can be changed", changed.DisplayName == "Order events" && changed.Signature == "2");
        T.Check("an unknown setting is refused by the engine", await T.Throws(() => ops.SetAttributeAsync(arn, "Nope", "x"), "InvalidParameter"));
        var policy = SnsOps.AccessTemplate(arn, run.Connection.Account, "sns:Publish");
        T.Check("policy template passes the structure check", PolicyCheck.Validate(policy, PolicyKind.Resource).All(i => !i.IsError));
        await ops.SetAttributeAsync(arn, "Policy", policy);
        T.Check("policy is stored", (await ops.DescribeAsync(arn)).Policy.Contains("console-publish", StringComparison.Ordinal));
        var service = SnsOps.ServiceTemplate(arn, "s3", "arn:aws:s3:::bucket");
        T.Check("service template passes the structure check", PolicyCheck.Validate(service, PolicyKind.Resource).All(i => !i.IsError));
        await ops.SetAttributeAsync(arn, "Policy", "");
        T.Check("policy can be removed", (await ops.DescribeAsync(arn)).Policy.Contains("__default_statement_ID", StringComparison.Ordinal));
        await ops.SetTagsAsync(arn, [("team", "ops"), ("env", "dev")]);
        var tags = await ops.TagsAsync(arn);
        T.Check("tags are replaced, not merged", tags.Count == 2 && tags["team"] == "ops" && tags["env"] == "dev");
        await ops.SetTagsAsync(arn, [("env", "dev")]);
        T.Check("a removed tag is untagged", (await ops.TagsAsync(arn)).Count == 1);

        // Subscriptions.
        var queueUrl = await sqs.CreateAsync("order-events", new Dictionary<string, string>());
        var queue = await sqs.DescribeAsync(queueUrl);
        var allow = new System.Text.Json.Nodes.JsonObject
        {
            ["Version"] = "2012-10-17",
            ["Statement"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["Effect"] = "Allow", ["Principal"] = new System.Text.Json.Nodes.JsonObject { ["Service"] = "sns.amazonaws.com" }, ["Action"] = "sqs:SendMessage", ["Resource"] = queue.Arn,
            }),
        }.ToJsonString();
        await sqs.SetAttributesAsync(queueUrl, new Dictionary<string, string> { ["Policy"] = allow });
        var subscription = await ops.SubscribeAsync(arn, "sqs", queue.Arn);
        T.Check("a queue in this account is confirmed at once", subscription.StartsWith(arn + ":", StringComparison.Ordinal));
        var listed = (await ops.SubscriptionsAsync(arn)).Single();
        T.Check("the subscription is listed for its topic and overall", listed.Endpoint == queue.Arn && !listed.Pending && (await ops.SubscriptionsAsync()).Count == 1);
        T.Check("outbound protocols are refused with a clear reason", await T.Throws(() => ops.SubscribeAsync(arn, "https", "https://example.com/"), "InvalidParameter"));
        T.Check("the topic counts its subscription", (await ops.DescribeAsync(arn)).Confirmed == 1);

        // Filter tester: the engine itself checks and tests.
        var valid = await ops.TestFilterAsync("{\"color\":[\"red\"]}", false, "", [("color", "String", "red")]);
        T.Check("a matching sample passes", valid is { Valid: true, Matches: true });
        var miss = await ops.TestFilterAsync("{\"color\":[\"red\"]}", false, "", [("color", "String", "blue")]);
        T.Check("a different sample does not pass", miss is { Valid: true, Matches: false });
        var number = await ops.TestFilterAsync("{\"price\":[{\"numeric\":[\">\",0,\"<=\",100]}]}", false, "", [("price", SnsOps.TypeOf("42"), "42")]);
        T.Check("a number range matches a number", number is { Valid: true, Matches: true });
        var body = await ops.TestFilterAsync("{\"kind\":[\"order\"]}", true, "{\"kind\":\"order\"}", []);
        T.Check("a body policy tests the body", body is { Valid: true, Matches: true });
        var bad = await ops.TestFilterAsync("{\"color\":[{\"nope\":1}]}", false, "", []);
        T.Check("an invalid policy is reported with the engine's reason", !bad.Valid && bad.Error.Contains("operator", StringComparison.OrdinalIgnoreCase), bad.Error);
        T.Check("a policy with the wrong shape is reported", !(await ops.TestFilterAsync("[1]", false, "", [])).Valid);
        T.Check("sample values are typed as the page promises", SnsOps.TypeOf("5") == "Number" && SnsOps.TypeOf("[\"a\"]") == "String.Array" && SnsOps.TypeOf("red") == "String");

        // Editing the subscription through the same calls the editor makes.
        await ops.SetSubscriptionAttributeAsync(subscription, "RawMessageDelivery", "true");
        await ops.SetSubscriptionAttributeAsync(subscription, "FilterPolicy", "{\"color\":[\"red\"]}");
        var attributes = await ops.SubscriptionAttributesAsync(subscription);
        T.Check("raw delivery and the filter policy are stored", attributes["RawMessageDelivery"] == "true" && attributes["FilterPolicy"].Contains("red", StringComparison.Ordinal) && attributes["FilterPolicyScope"] == "MessageAttributes");

        // Publish and delivery status.
        var sent = await ops.PublishAsync(arn, "red one", "subject", [("color", "String", "red")]);
        T.Check("publish returns a message id", sent.MessageId.Length > 10 && sent.Sequence is null);
        await ops.PublishAsync(arn, "blue one", null, [("color", "String", "blue")]);
        var got = new List<QueueMessage>();
        T.Check("only the message that passes the filter reaches the queue", await T.Until(async () => { got.AddRange(await sqs.ReceiveAsync(queueUrl, 10)); return got.Count >= 1; }) && got.Count == 1 && got[0].Body == "red one");
        T.Check("the delivery is listed as delivered", await T.Until(async () => (await ops.DeliveriesAsync(arn)).Any(d => d.Status == "DONE" && d.MessageId == sent.MessageId && d.Endpoint == queue.Arn)));
        T.Check("an empty message is refused by the engine", await T.Throws(() => ops.PublishAsync(arn, ""), "InvalidParameter"));
        T.Check("a missing topic is reported", await T.Throws(() => ops.PublishAsync("arn:aws:sns:" + run.Connection.Region + ":" + run.Connection.Account + ":gone", "x"), "NotFound"));

        // FIFO.
        var fifo = await ops.CreateAsync("jobs.fifo", new Dictionary<string, string> { ["ContentBasedDeduplication"] = "true" });
        var first = await ops.PublishAsync(fifo, "same", null, null, "g1", null, false, true);
        var second = await ops.PublishAsync(fifo, "same", null, null, "g1", null, false, true);
        T.Check("a fifo topic returns a sequence and drops the duplicate", first.Sequence is { Length: > 10 } && second.MessageId == first.MessageId && second.Sequence == first.Sequence);

        // Unsubscribe, delete, and the errors that follow.
        await ops.UnsubscribeAsync(subscription);
        T.Check("unsubscribing removes the subscription", (await ops.SubscriptionsAsync(arn)).Count == 0);
        await ops.DeleteAsync(fifo);
        T.Check("deleted topics are gone", (await ops.ListAsync()).All(t => t.Name != "jobs.fifo"));
        T.Check("describing a deleted topic fails", await T.Throws(() => ops.DescribeAsync(fifo), "NotFound"));

        // Denied.
        using var nobody = await run.NobodyAsync();
        var denied = await T.Failure(() => new SnsOps(nobody).ListAsync());
        T.Check("a user without permission is denied", denied is not null && denied.Code == "AuthorizationError" && denied.Status == 403, denied?.Code + " " + denied?.Status);
        T.Check("the page words a denial as a denial", denied is not null && ConsolePage.Describe(denied).StartsWith(Loc.T("kit.denied"), StringComparison.Ordinal));
    }
}
