using System.Text.Json.Nodes;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Sqs;

public sealed record QueueInfo(string Url, string Name, bool Fifo, int Available, int InFlight, int Delayed, int Visibility, string Arn);
public sealed record QueueMessage(string Id, string Body, string Receipt);

/// <summary>Queue calls against the engine. No drawing in here, so the checks can run them without a window.</summary>
public sealed class SqsOps(EngineClient client)
{
    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("sqs", "AmazonSQS." + action, body);

    private static int Number(JsonObject? attributes, string key) => int.TryParse(attributes?[key]?.ToString(), out var n) ? n : 0;

    public async Task<List<QueueInfo>> ListAsync()
    {
        var list = await Call("ListQueues", new JsonObject());
        var result = new List<QueueInfo>();
        foreach (var url in (list["QueueUrls"] as JsonArray ?? []).Select(x => x?.ToString()).OfType<string>())
        {
            var response = await Call("GetQueueAttributes", new JsonObject { ["QueueUrl"] = url, ["AttributeNames"] = new JsonArray("All") });
            var a = response["Attributes"] as JsonObject;
            var name = url[(url.LastIndexOf('/') + 1)..];
            result.Add(new QueueInfo(url, name, name.EndsWith(".fifo", StringComparison.Ordinal), Number(a, "ApproximateNumberOfMessages"), Number(a, "ApproximateNumberOfMessagesNotVisible"), Number(a, "ApproximateNumberOfMessagesDelayed"), Number(a, "VisibilityTimeout"), a?["QueueArn"]?.ToString() ?? ""));
        }
        return result.OrderBy(q => q.Name, StringComparer.Ordinal).ToList();
    }

    public async Task<string> CreateAsync(string name, int visibilitySeconds, int retentionSeconds)
    {
        var attributes = new JsonObject { ["VisibilityTimeout"] = visibilitySeconds.ToString(), ["MessageRetentionPeriod"] = retentionSeconds.ToString() };
        if (name.EndsWith(".fifo", StringComparison.Ordinal)) attributes["FifoQueue"] = "true";
        var response = await Call("CreateQueue", new JsonObject { ["QueueName"] = name, ["Attributes"] = attributes });
        return response["QueueUrl"]?.ToString() ?? "";
    }

    public Task DeleteAsync(string url) => Call("DeleteQueue", new JsonObject { ["QueueUrl"] = url });
    public Task PurgeAsync(string url) => Call("PurgeQueue", new JsonObject { ["QueueUrl"] = url });

    public Task SendAsync(string url, string body)
    {
        var request = new JsonObject { ["QueueUrl"] = url, ["MessageBody"] = body };
        if (url.EndsWith(".fifo", StringComparison.Ordinal)) { request["MessageGroupId"] = "console"; request["MessageDeduplicationId"] = Guid.NewGuid().ToString("N"); }
        return Call("SendMessage", request);
    }

    public async Task<List<QueueMessage>> ReceiveAsync(string url, int max = 10)
    {
        var response = await Call("ReceiveMessage", new JsonObject { ["QueueUrl"] = url, ["MaxNumberOfMessages"] = max, ["WaitTimeSeconds"] = 0 });
        return (response["Messages"] as JsonArray ?? []).OfType<JsonObject>().Select(m => new QueueMessage(m["MessageId"]?.ToString() ?? "", m["Body"]?.ToString() ?? "", m["ReceiptHandle"]?.ToString() ?? "")).ToList();
    }

    public Task DeleteMessageAsync(string url, string receipt) => Call("DeleteMessage", new JsonObject { ["QueueUrl"] = url, ["ReceiptHandle"] = receipt });
}
