using System.Text;
using System.Text.Json.Nodes;
using LocalCloud.Desktop.Pages.DynamoDb;
using LocalCloud.Desktop.Pages.Iam;
using LocalCloud.Desktop.Pages.Kms;
using LocalCloud.Desktop.Pages.S3;
using LocalCloud.Desktop.Pages.Sqs;
using LocalCloud.Desktop.Pages.Logs;
using LocalCloud.Desktop.Services;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Probe;

/// <summary>
/// Sample data for a probe run: buckets with objects, queues with messages, tables with items, keys, users and log groups,
/// written through the same operation classes the pages use, so a capture shows each page full and not empty.
/// </summary>
internal static class ProbeSeed
{
    /// <summary>Starts the engine on the probe's own port and data folder, then fills it. Returns an error text, or null when seeded.</summary>
    public static string? Run(EngineHost engine, Action<string> note)
    {
        var start = engine.StartAsync();
        LayoutProbe.PumpUntil(() => start.IsCompleted);
        if (engine.State != EngineState.Running || engine.Client is not { } client) return "engine did not start: " + engine.Error;
        var task = Fill(client, note);
        LayoutProbe.PumpUntil(() => task.IsCompleted);
        return task.IsFaulted ? task.Exception!.GetBaseException().Message : null;
    }

    private static async Task Fill(EngineClient client, Action<string> note)
    {
        var s3 = new S3Ops(client);
        var created = await Try(note, "s3", async () =>
        {
            foreach (var bucket in new[] { "photos-archive", "build-output", "site-assets" })
            {
                await s3.CreateBucketAsync(bucket, "us-east-1");
                for (var i = 1; i <= 8; i++) await s3.PutAsync(bucket, $"{(i % 2 == 0 ? "reports/" : "images/")}file-{i:00}.txt", Encoding.UTF8.GetBytes(new string('x', 200 * i)), "text/plain");
                await s3.PutAsync(bucket, "readme.md", Encoding.UTF8.GetBytes("# Sample\nSeeded for a capture."), "text/markdown");
            }
            await s3.SetVersioningAsync("photos-archive", true);
        });

        var sqs = new SqsOps(client);
        await Try(note, "sqs", async () =>
        {
            foreach (var name in new[] { "orders", "emails", "dead-letters" })
            {
                var url = await sqs.CreateAsync(name, new Dictionary<string, string>());
                for (var i = 1; i <= 6; i++) await sqs.SendAsync(url, $"{{\"id\":{i},\"queue\":\"{name}\",\"note\":\"sample message {i}\"}}");
            }
        });

        var dynamo = new DynamoDbOps(client);
        await Try(note, "dynamodb", async () =>
        {
            foreach (var table in new[] { "customers", "invoices" })
            {
                await dynamo.CreateAsync(new TableSpec(table, "id", "S", table == "invoices" ? "date" : null, "S", "PAY_PER_REQUEST", 5, 5, false, null, []));
                for (var i = 1; i <= 10; i++)
                {
                    var item = new JsonObject { ["id"] = new JsonObject { ["S"] = $"{table}-{i:000}" }, ["name"] = new JsonObject { ["S"] = $"Sample {i}" }, ["total"] = new JsonObject { ["N"] = (i * 12).ToString() } };
                    if (table == "invoices") item["date"] = new JsonObject { ["S"] = $"2026-11-{i:00}" };
                    await dynamo.PutAsync(table, item);
                }
            }
        });

        var kms = new KmsOps(client);
        await Try(note, "kms", async () =>
        {
            await kms.CreateAsync("Backups key", "SYMMETRIC_DEFAULT", "ENCRYPT_DECRYPT", null, null, "backups");
            await kms.CreateAsync("Signing key", "RSA_2048", "SIGN_VERIFY", null, null, "signing");
        });

        var iam = new IamOps(client);
        await Try(note, "iam", async () =>
        {
            foreach (var user in new[] { "alice", "bob", "carol" }) await iam.CreateUserAsync(user);
            await iam.CreateGroupAsync("developers");
            await iam.AddToGroupAsync("alice", "developers");
            await iam.CreateRoleAsync("app-role", "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Principal\":{\"Service\":\"ec2.amazonaws.com\"},\"Action\":\"sts:AssumeRole\"}]}");
            await iam.CreatePolicyAsync("read-only", "{\"Version\":\"2012-10-17\",\"Statement\":[{\"Effect\":\"Allow\",\"Action\":\"s3:Get*\",\"Resource\":\"*\"}]}");
        });

        var logs = new LogsOps(client);
        await Try(note, "logs", async () =>
        {
            foreach (var group in new[] { "/app/web", "/app/worker" })
            {
                await logs.CreateGroupAsync(group);
                await logs.CreateStreamAsync(group, "stream-1");
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var events = new JsonArray();
                for (var i = 0; i < 12; i++) events.Add(new JsonObject { ["timestamp"] = now - (12 - i) * 1000, ["message"] = $"{(i % 4 == 0 ? "ERROR" : "INFO")} sample line {i} from {group}" });
                await client.JsonAsync("logs", "Logs_20140328.PutLogEvents", new JsonObject { ["logGroupName"] = group, ["logStreamName"] = "stream-1", ["logEvents"] = events }, "1.1");
            }
        });
        _ = created;
    }

    private static async Task<bool> Try(Action<string> note, string name, Func<Task> step)
    {
        try { await step(); return true; }
        catch (Exception e) { note($"seed {name}: {e.GetBaseException().Message}"); return false; }
    }
}
