using System.Text.Json.Nodes;
using LocalCloud.Desktop.Pages.CloudWatch;
using LocalCloud.Desktop.Pages.DynamoDb;
using LocalCloud.Desktop.Pages.Events;
using LocalCloud.Desktop.Pages.Iam;
using LocalCloud.Desktop.Pages.Kms;
using LocalCloud.Desktop.Pages.Logs;
using LocalCloud.Desktop.Pages.Parameters;
using LocalCloud.Desktop.Pages.Secrets;
using LocalCloud.Desktop.Pages.S3;
using LocalCloud.Desktop.Pages.Sns;
using LocalCloud.Desktop.Pages.Sqs;

namespace LocalCloud.Desktop.PageChecks;

/// <summary>Data for the UI smoke run, written through the same Ops classes the pages use.</summary>
internal static class Seed
{
    public static async Task RunAsync(EngineRun run)
    {
        await SqsAsync(run);
        await DynamoAsync(run);
        await KmsAsync(run);
        await IamAsync(run);
        await SecretsAsync(run);
        await ParametersAsync(run);
        await LogsAsync(run);
        await CloudWatchAsync(run);
        await EventsAsync(run);
        await S3Async(run);
        await SnsAsync(run);
    }

    private static async Task SqsAsync(EngineRun run)
    {
        var ops = new SqsOps(run.Root);
        var dlq = await ops.CreateAsync("invoice-dlq", new Dictionary<string, string>());
        var dlqArn = (await ops.DescribeAsync(dlq)).Arn;
        var orders = await ops.CreateAsync("orders", new Dictionary<string, string> { ["VisibilityTimeout"] = "45", ["RedrivePolicy"] = SqsOps.RedrivePolicy(dlqArn, 5) }, [("team", "billing"), ("env", "dev")]);
        await ops.CreateAsync("render-jobs.fifo", new Dictionary<string, string> { ["ContentBasedDeduplication"] = "true" });
        for (var i = 1; i <= 6; i++) await ops.SendAsync(orders, "{\"order\":" + i + ",\"total\":" + (i * 12.5).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
    }

    private static async Task SnsAsync(EngineRun run)
    {
        var sns = new SnsOps(run.Root);
        var sqs = new SqsOps(run.Root);
        var topic = await sns.CreateAsync("order-events", new Dictionary<string, string> { ["DisplayName"] = "Order events" }, [("team", "billing"), ("env", "dev")]);
        await sns.CreateAsync("audit-log.fifo", new Dictionary<string, string> { ["ContentBasedDeduplication"] = "true" });
        string Allow(string arn) => new JsonObject
        {
            ["Version"] = "2012-10-17",
            ["Statement"] = new JsonArray(new JsonObject { ["Effect"] = "Allow", ["Principal"] = new JsonObject { ["Service"] = "sns.amazonaws.com" }, ["Action"] = "sqs:SendMessage", ["Resource"] = arn }),
        }.ToJsonString();
        var shipping = await sqs.CreateAsync("shipping-events", new Dictionary<string, string>());
        var shippingArn = (await sqs.DescribeAsync(shipping)).Arn;
        await sqs.SetAttributesAsync(shipping, new Dictionary<string, string> { ["Policy"] = Allow(shippingArn) });
        var closed = await sqs.CreateAsync("closed-queue", new Dictionary<string, string>());
        var closedArn = (await sqs.DescribeAsync(closed)).Arn;
        await sns.SubscribeAsync(topic, "sqs", shippingArn, new Dictionary<string, string> { ["RawMessageDelivery"] = "true", ["FilterPolicy"] = "{\"state\":[\"paid\"],\"total\":[{\"numeric\":[\">\",20]}]}" });
        await sns.SubscribeAsync(topic, "sqs", closedArn);
        await sns.PublishAsync(topic, "{\"order\":1}", "order created", [("state", "String", "paid"), ("total", "Number", "42.5")]);
        await sns.PublishAsync(topic, "{\"order\":2}", "order created", [("state", "String", "draft"), ("total", "Number", "7")]);
        await sns.PublishAsync(topic, "{\"order\":3}", "order created", [("state", "String", "paid"), ("total", "Number", "12")]);
    }

    private static async Task DynamoAsync(EngineRun run)
    {
        var ops = new DynamoDbOps(run.Root);
        await ops.CreateAsync(new TableSpec("orders", "customer", "S", "placed", "S", "PAY_PER_REQUEST", 0, 0, false, "NEW_AND_OLD_IMAGES", [new IndexSpec("by-state", true, "state", "S", "placed", "S", "ALL")]), [("team", "shop")]);
        await ops.CreateAsync(new TableSpec("sessions", "token", "S", null, "S", "PROVISIONED", 5, 5, true, null, []));
        string[] states = ["paid", "shipped", "refunded"];
        for (var c = 1; c <= 3; c++)
            for (var d = 1; d <= 12; d++)
                await ops.PutAsync("orders", new JsonObject
                {
                    ["customer"] = new JsonObject { ["S"] = "cust-000" + c }, ["placed"] = new JsonObject { ["S"] = $"2026-11-{d:00}T09:11" }, ["state"] = new JsonObject { ["S"] = states[d % 3] },
                    ["total"] = new JsonObject { ["N"] = (d * 12.5).ToString(System.Globalization.CultureInfo.InvariantCulture) },
                    ["lines"] = new JsonObject { ["L"] = new JsonArray(new JsonObject { ["M"] = new JsonObject { ["sku"] = new JsonObject { ["S"] = "TEA-014" }, ["qty"] = new JsonObject { ["N"] = "2" } } }) },
                });
    }

    private static async Task SecretsAsync(EngineRun run)
    {
        var ops = new SecretsOps(run.Root);
        await ops.CreateAsync("shop/db-password", "Login for the orders database", "hunter2", null, [("team", "shop"), ("env", "dev")]);
        await ops.PutValueAsync("shop/db-password", "correct-horse-battery");
        await ops.CreateAsync("shop/api-token", "Token for the payment gateway", "tok_live_example", null, [("team", "shop")]);
        await ops.RotateAsync("shop/api-token", "arn:aws:lambda:us-east-1:000000000000:function:rotate-token", 30, false);
        await ops.CreateAsync("legacy/ftp-login", "Old login, scheduled for removal", "old", null);
        await ops.DeleteAsync("legacy/ftp-login", 14, false);
    }

    private static async Task ParametersAsync(EngineRun run)
    {
        var ops = new ParametersOps(run.Root);
        await ops.PutAsync("/shop/prod/color", "String", "red", "Brand colour", null, "Standard", null, false, [("team", "shop")]);
        await ops.PutAsync("/shop/prod/color", "String", "teal", "Brand colour", null, "Standard", null, true);
        await ops.LabelAsync("/shop/prod/color", 1, ["launch"]);
        await ops.PutAsync("/shop/prod/port", "String", "8080", "Port the shop listens on", null, "Standard", "^[0-9]+$", false);
        await ops.PutAsync("/shop/prod/regions", "StringList", "us-east-1,us-west-2", "Regions in use", null, "Standard", null, false);
        await ops.PutAsync("/shop/prod/api-key", "SecureString", "sk_example_123", "Key for the mail service", null, "Standard", null, false);
        await ops.PutAsync("/shop/dev/color", "String", "grey", "", null, "Standard", null, false);
    }

    private static async Task KmsAsync(EngineRun run)
    {
        var ops = new KmsOps(run.Root);
        var key = await ops.CreateAsync("Encrypts order payloads", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", null, [("team", "shop")], "orders");
        await ops.CreateAsync("Signs invoices", "ECC_NIST_P256", "SIGN_VERIFY", null, null, "invoice-signing");
        await ops.CreateAsync("Old key kept for reading", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", null);
        await ops.CreateGrantAsync(key.Id, $"arn:aws:iam::{run.Connection.Account}:root", ["Encrypt", "Decrypt"], "console-grant");
        var sqs = new SqsOps(run.Root);
        var orders = (await sqs.ListAsync()).First(q => q.Name == "orders");
        await sqs.SetAttributesAsync(orders.Url, new Dictionary<string, string> { ["KmsMasterKeyId"] = "alias/orders" });
    }

    private static async Task IamAsync(EngineRun run)
    {
        var ops = new IamOps(run.Root);
        await ops.CreatePolicyAsync("s3-reader", IamOps.DefaultPolicy, "Reads objects");
        await ops.CreatePolicyAsync("queue-sender", "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"sqs:SendMessage\",\"Resource\":\"*\"}]}");
        var reader = (await ops.PoliciesAsync("Local")).First(p => p.Name == "s3-reader").Arn;
        await ops.CreateUserAsync("alice"); await ops.CreateUserAsync("bob", "/team/");
        await ops.CreateGroupAsync("admins"); await ops.AddToGroupAsync("alice", "admins");
        await ops.AttachAsync(IamKind.User, "alice", reader);
        await ops.PutInlineAsync(IamKind.User, "alice", "own-queue", "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"sqs:*\",\"Resource\":\"*\"}]}");
        await ops.CreateAccessKeyAsync("alice");
        await ops.SetTagsAsync(IamKind.User, "alice", [("team", "shop")]);
        await ops.CreateRoleAsync("deployer", IamOps.ServiceTrust("ec2.amazonaws.com"), "Deploys the shop");
        await ops.CreateInstanceProfileAsync("deploy-profile"); await ops.AddRoleToProfileAsync("deploy-profile", "deployer");
    }

    private static async Task LogsAsync(EngineRun run)
    {
        var ops = new LogsOps(run.Root);
        await ops.CreateGroupAsync("/app/orders", [("team", "shop")]);
        await ops.CreateGroupAsync("/app/web"); await ops.SetRetentionAsync("/app/web", 30);
        await ops.WriteAsync("/app/orders", "web-1", "INFO order 1001 accepted", "ERROR payment failed code=402 order=1002", "INFO order 1003 accepted", "WARN slow upstream 1.4s");
        await ops.WriteAsync("/app/orders", "web-2", "{\"level\":\"error\",\"latency\":340}", "{\"level\":\"info\",\"latency\":12}");
        await ops.PutMetricFilterAsync("/app/orders", new MetricFilterInfo("errors", "ERROR", "ErrorCount", "Shop", "1"));
        await ops.PutSubscriptionAsync("/app/orders", new SubscriptionInfo("to-sink", "ERROR", $"arn:aws:lambda:{run.Connection.Region}:{run.Connection.Account}:function:sink", ""));
    }

    private static async Task S3Async(EngineRun run)
    {
        var ops = new S3Ops(run.Root);
        try { await ops.BucketsAsync(); } catch (LocalCloud.Client.EngineException) { return; }
        var text = (string s) => System.Text.Encoding.UTF8.GetBytes(s);
        await ops.CreateBucketAsync("orders-data", run.Connection.Region);
        await ops.PutAsync("orders-data", "readme.txt", text("Orders export, November 2026."), "text/plain");
        await ops.PutAsync("orders-data", "reports/2026/jan.csv", text("order,total" + (char)10 + "1001,12.5"), "text/csv");
        await ops.PutAsync("orders-data", "reports/2026/feb.csv", text("order,total" + (char)10 + "1002,25"), "text/csv");
        await ops.PutAsync("orders-data", "reports/summary.json", text("{" + (char)34 + "orders" + (char)34 + ":2}"), "application/json");
        await ops.PutAsync("orders-data", "images/logo.png", Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="), "image/png");
        await ops.CreateFolderAsync("orders-data", "archive");
        await ops.SetTagsAsync("orders-data", null, [("team", "shop")]);
        await ops.CreateBucketAsync("site-assets", run.Connection.Region);
        await ops.SetVersioningAsync("site-assets", true);
        await ops.PutAsync("site-assets", "index.html", text("<h1>one</h1>"), "text/html");
        await ops.PutAsync("site-assets", "index.html", text("<h1>two</h1>"), "text/html");
        await ops.SetLifecycleAsync("site-assets", [new LifecycleRule("expire-logs", "logs/", true, 30, 7, 3)]);
        await ops.SetCorsAsync("site-assets", [new CorsRule(["https://example.test"], ["GET"], ["*"], [], 600)]);
        await ops.SetPolicyAsync("site-assets", S3Ops.ReadOnlyPolicy("site-assets", run.Connection.Account));
        var sqs = new SqsOps(run.Root);
        var target = (await sqs.ListAsync()).First(q => q.Name == "orders");
        await sqs.SetAttributesAsync(target.Url, new Dictionary<string, string> { ["Policy"] = "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":\"*\",\"Action\":\"sqs:SendMessage\",\"Resource\":\"" + target.Arn + "\"}]}" });
        await ops.SetNotificationsAsync("orders-data", [new NotificationRule("new-csv", "Queue", target.Arn, ["s3:ObjectCreated:*"], "reports/", ".csv")]);
    }

    private static async Task CloudWatchAsync(EngineRun run)
    {
        var ops = new CloudWatchOps(run.Root);
        var now = DateTimeOffset.UtcNow;
        for (var i = 36; i >= 0; i--)
        {
            var at = now.AddMinutes(-5 * i);
            await ops.PutDataAsync("Custom/Shop", "Orders", 12 + 8 * Math.Sin(i / 4.0) + i % 3, [], "Count", at);
            await ops.PutDataAsync("Custom/Shop", "Latency", 120 + 40 * Math.Cos(i / 5.0) + (i == 9 || i == 8 ? 190 : 0), [("Host", "web-1")], "Milliseconds", at);
            await ops.PutDataAsync("Custom/Shop", "Latency", 100 + 30 * Math.Sin(i / 6.0), [("Host", "web-2")], "Milliseconds", at);
        }
        var web1 = new MetricRef("Custom/Shop", "Latency", [("Host", "web-1")]);
        await ops.PutAlarmAsync(new AlarmDraft("latency-high", "web-1 is slow", "Custom/Shop", "Latency", web1.Dimensions, "Average", 300, 3, 2, 250, "GreaterThanThreshold", "notBreaching", [], [], true));
        await ops.PutAlarmAsync(new AlarmDraft("orders-quiet", "Orders dried up", "Custom/Shop", "Orders", [], "Sum", 300, 2, 2, 5, "LessThanThreshold", "missing", [], [], true));
        await ops.PutCompositeAsync("shop-trouble", "ALARM(\"latency-high\") OR ALARM(\"orders-quiet\")", "Either alarm", []);
        await ops.SetStateAsync("latency-high", "ALARM", "Seeded for the capture");
        await ops.SetStateAsync("latency-high", "OK", "Recovered");
        await ops.SetStateAsync("latency-high", "ALARM", "Slow again");
        await ops.SetStateAsync("orders-quiet", "OK", "Seeded for the capture");
        var body = "{\"widgets\":[]}";
        body = CloudWatchPage.AppendWidget(body, CloudWatchPage.MetricWidget("Orders every 5 minutes", new MetricRef("Custom/Shop", "Orders", []), "Sum", 300, 0, 0))!;
        body = CloudWatchPage.AppendWidget(body, CloudWatchPage.MetricWidget("Latency of web-1", web1, "Average", 300, 0, 0))!;
        await ops.PutDashboardAsync("shop", body);
        await ops.PutDashboardAsync("empty", "{\"widgets\":[]}");
    }

    private static async Task EventsAsync(EngineRun run)
    {
        var ops = new EventsOps(run.Root);
        await ops.CreateBusAsync("orders", "Order events", [("team", "shop")]);
        var queue = (await new SqsOps(run.Root).ListAsync()).FirstOrDefault(q => q.Name == "orders");
        await ops.PutRuleAsync("orders", "big-orders", "{\"source\":[\"shop.orders\"],\"detail\":{\"amount\":[{\"numeric\":[\">\",100]}]}}", null, true, "Orders over 100");
        await ops.PutRuleAsync("orders", "all-refunds", "{\"detail-type\":[\"Refund\"]}", null, false, "Paused while refunds are reviewed");
        if (queue is not null) await ops.PutTargetAsync("orders", "big-orders", new TargetInfo("to-queue", queue.Arn, "", "", "Order <id> for <amount>", new Dictionary<string, string> { ["id"] = "$.detail.id", ["amount"] = "$.detail.amount" }, "", 3, ""));
        await ops.PutRuleAsync("default", "heartbeat", null, "rate(5 minutes)", true, "Every five minutes");
        await ops.PutRuleAsync("default", "nightly-report", null, "cron(0 2 * * ? *)", true, "Every night at 02:00 UTC");
        var busArn = $"arn:aws:events:{run.Connection.Region}:{run.Connection.Account}:event-bus/orders";
        await ops.CreateArchiveAsync("orders-log", busArn, null, 30);
        foreach (var amount in new[] { 20, 150, 75, 240 })
            await ops.PutEventAsync("orders", "shop.orders", "Order Placed", "{\"id\":\"" + (1000 + amount) + "\",\"amount\":" + amount + ",\"state\":\"Paid\"}");
        await ops.StartReplayAsync("replay-first", $"arn:aws:events:{run.Connection.Region}:{run.Connection.Account}:archive/orders-log", busArn, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddMinutes(1));
    }
}
