using LocalCloud.Desktop.Pages.Sqs;

namespace LocalCloud.Desktop.PageChecks;

/// <summary>Data for the UI smoke run, written through the same Ops classes the pages use.</summary>
internal static class Seed
{
    public static async Task RunAsync(EngineRun run)
    {
        await SqsAsync(run);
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
}
