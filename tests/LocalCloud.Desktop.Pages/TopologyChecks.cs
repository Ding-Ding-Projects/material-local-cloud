using LocalCloud.Client;
using LocalCloud.Desktop.Pages.Iam;
using LocalCloud.Desktop.Pages.Kms;
using LocalCloud.Desktop.Pages.Logs;
using LocalCloud.Desktop.Pages.S3;
using LocalCloud.Desktop.Pages.Sqs;
using LocalCloud.Desktop.Pages.Topology;

namespace LocalCloud.Desktop.PageChecks;

internal static class TopologyChecks
{
    public static async Task Run(EngineRun run)
    {
        T.Check("request service names map onto node services", TopologyOps.ServiceOf("sts") == "iam" && TopologyOps.ServiceOf("sqs") == "sqs");
        var empty = await TopologyOps.CollectAsync(run.Root);
        T.Check("an engine with nothing in it gives an empty map", empty.Nodes.Count == 0 && empty.Edges.Count == 0);

        var sqs = new SqsOps(run.Root);
        var dlqUrl = await sqs.CreateAsync("orders-dlq", new Dictionary<string, string>());
        var dlq = await sqs.DescribeAsync(dlqUrl);
        var key = await new KmsOps(run.Root).CreateAsync("topology key", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", null, null, "topology-key");
        await sqs.CreateAsync("orders", new Dictionary<string, string> { ["RedrivePolicy"] = SqsOps.RedrivePolicy(dlq.Arn, 3), ["KmsMasterKeyId"] = "alias/topology-key" });
        var logs = new LogsOps(run.Root);
        await logs.CreateGroupAsync("/app/orders");
        var lambda = $"arn:aws:lambda:{run.Connection.Region}:{run.Connection.Account}:function:sink";
        await logs.PutSubscriptionAsync("/app/orders", new SubscriptionInfo("to-sink", "", lambda, ""));
        var iam = new IamOps(run.Root);
        await iam.CreatePolicyAsync("reader", IamOps.DefaultPolicy);
        var reader = (await iam.PoliciesAsync("Local")).Single().Arn;
        await iam.CreateUserAsync("alice"); await iam.CreateGroupAsync("admins"); await iam.AddToGroupAsync("alice", "admins"); await iam.AttachAsync(IamKind.Group, "admins", reader);
        await iam.CreateRoleAsync("deployer", IamOps.ServiceTrust("ec2.amazonaws.com")); await iam.CreateInstanceProfileAsync("deploy-profile"); await iam.AddRoleToProfileAsync("deploy-profile", "deployer");
        var hasS3 = true;
        try { await new S3Ops(run.Root).BucketsAsync(); } catch (EngineException) { hasS3 = false; }
        if (hasS3)
        {
            var s3 = new S3Ops(run.Root);
            await s3.CreateBucketAsync("orders-data", run.Connection.Region);
            var queue = await sqs.DescribeAsync(await sqs.CreateAsync("s3-events", new Dictionary<string, string>()));
            await sqs.SetAttributesAsync(queue.Url, new Dictionary<string, string> { ["Policy"] = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"sqs:SendMessage\",\"Resource\":\"" + queue.Arn + "\"}]}" });
            await s3.SetNotificationsAsync("orders-data", [new NotificationRule("n", "Queue", queue.Arn, ["s3:ObjectCreated:*"], "", "")]);
        }

        var graph = await TopologyOps.CollectAsync(run.Root);
        bool Edge(string from, string to, string kind) => graph.Edges.Any(e => e.From == from && e.To == to && e.Kind == kind);
        T.Check("every resource becomes a node", new[] { "sqs:orders", "sqs:orders-dlq", "logs:/app/orders", "iam:user:alice", "iam:group:admins", "iam:role:deployer", "iam:policy:reader", "iam:profile:deploy-profile" }.All(id => graph.Nodes.Any(n => n.Id == id)) && graph.Nodes.Any(n => n.Id == "kms:" + key.Id && n.Label == "alias/topology-key"));
        T.Check("a dead-letter relation links the queues", Edge("sqs:orders", "sqs:orders-dlq", "redrive"));
        T.Check("encryption links a queue to its key through the alias", Edge("sqs:orders", "kms:" + key.Id, "encrypts"));
        T.Check("a subscription to something not on the engine becomes an external node", graph.Nodes.Any(n => n.External && n.Arn == lambda) && Edge("logs:/app/orders", "external:" + lambda, "subscribes"));
        T.Check("membership, attachment and profile relations are found", Edge("iam:user:alice", "iam:group:admins", "member") && Edge("iam:group:admins", "iam:policy:reader", "attached") && Edge("iam:profile:deploy-profile", "iam:role:deployer", "profile"));
        if (hasS3) T.Check("a bucket notification links the bucket to its queue", Edge("s3:orders-data", "sqs:s3-events", "notifies"));
        else T.Check("a missing service is reported as skipped, not as a failure", graph.Skipped.Contains("s3"));

        var (placed, width, height) = TopologyOps.Layout(graph);
        T.Check("every node has a place and none overlap", placed.Count == graph.Nodes.Count && placed.All(a => placed.Where(b => b != a).All(b => Math.Abs(a.X - b.X) >= TopologyOps.NodeWidth || Math.Abs(a.Y - b.Y) >= TopologyOps.NodeHeight)));
        T.Check("the canvas is big enough for every node", placed.All(p => p.X + TopologyOps.NodeWidth <= width && p.Y + TopologyOps.NodeHeight <= height));
        T.Check("services share a column and columns do not share a position", placed.GroupBy(p => p.Node.Service).All(g => g.Select(p => p.X).Distinct().Count() == 1) && placed.GroupBy(p => p.X).All(g => g.Select(p => p.Node.Service).Distinct().Count() == 1));
        var (without, _, _) = TopologyOps.Layout(graph, new HashSet<string> { "iam" });
        T.Check("a hidden service has no nodes in the layout", without.All(p => p.Node.Service != "iam") && without.Count < placed.Count);

        // Denied: nothing readable means an empty map and a list of what was skipped, not an exception.
        using var nobody = await run.NobodyAsync();
        var denied = await TopologyOps.CollectAsync(nobody);
        T.Check("without permission the map is empty and says what it skipped", denied.Nodes.Count == 0 && denied.Skipped.Count >= 4);

        // The control channel the pulse reads.
        var requests = await run.Root.ControlAsync<System.Text.Json.Nodes.JsonArray>("/requests?count=50");
        T.Check("recent requests are readable for the pulse", requests is { Count: > 0 } && requests[0]!["service"] is not null);
    }
}
