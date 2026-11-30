using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Client;

namespace LocalCloud.Desktop.Pages.Sqs;

/// <summary>One queue with its attributes as the engine reports them.</summary>
public sealed record QueueInfo(string Url, string Name, IReadOnlyDictionary<string, string> A)
{
    public bool Fifo => Name.EndsWith(".fifo", StringComparison.Ordinal);
    public int Available => Int("ApproximateNumberOfMessages");
    public int InFlight => Int("ApproximateNumberOfMessagesNotVisible");
    public int Delayed => Int("ApproximateNumberOfMessagesDelayed");
    public int Visibility => Int("VisibilityTimeout", 30);
    public int Retention => Int("MessageRetentionPeriod", 345600);
    public int DelaySeconds => Int("DelaySeconds");
    public int MaxSize => Int("MaximumMessageSize", 262144);
    public int Wait => Int("ReceiveMessageWaitTimeSeconds");
    public string Arn => Get("QueueArn");
    public string Policy => Get("Policy");
    public string RedrivePolicy => Get("RedrivePolicy");
    public string RedriveAllow => Get("RedriveAllowPolicy");
    public string KmsKey => Get("KmsMasterKeyId");
    public bool ManagedSse => Get("SqsManagedSseEnabled") == "true";
    public DateTimeOffset Created => Stamp("CreatedTimestamp");
    public DateTimeOffset Modified => Stamp("LastModifiedTimestamp");
    public string Get(string key) => A.TryGetValue(key, out var v) ? v : "";
    private int Int(string key, int fallback = 0) => int.TryParse(Get(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    private DateTimeOffset Stamp(string key) => long.TryParse(Get(key), out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : default;
    public override string ToString() => string.Join('|', A.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "=" + p.Value)) + Url;
}

public sealed record QueueMessage(string Id, string Body, string Receipt, int ReceiveCount, DateTimeOffset? Sent, DateTimeOffset Received, int VisibilitySeconds, IReadOnlyDictionary<string, string> Attributes);
public sealed record MoveTask(string Handle, string Source, string Destination, string Status, long Moved, long Total, DateTimeOffset? Started, string Reason)
{
    public override string ToString() => $"{Handle}|{Status}|{Moved}|{Total}|{Reason}";
}

/// <summary>Queue calls against the engine. No drawing in here, so the checks can run them without a window.</summary>
public sealed class SqsOps(EngineClient client)
{
    private static readonly Regex NamePattern = new("^[A-Za-z0-9_-]{1,80}(\\.fifo)?$", RegexOptions.Compiled);

    private Task<JsonObject> Call(string action, JsonObject body) => client.JsonAsync("sqs", "AmazonSQS." + action, body);

    public static bool ValidName(string name, bool fifo) => NamePattern.IsMatch(name) && name.EndsWith(".fifo", StringComparison.Ordinal) == fifo && name.Length <= 80;

    public async Task<List<QueueInfo>> ListAsync(string? prefix = null)
    {
        var urls = new List<string>();
        string? token = null;
        do
        {
            var request = new JsonObject { ["MaxResults"] = 1000 };
            if (!string.IsNullOrEmpty(prefix)) request["QueueNamePrefix"] = prefix;
            if (token is not null) request["NextToken"] = token;
            var list = await Call("ListQueues", request);
            urls.AddRange((list["QueueUrls"] as JsonArray ?? []).Select(x => x?.ToString()).OfType<string>());
            token = list["NextToken"]?.ToString();
        } while (!string.IsNullOrEmpty(token));
        var result = new List<QueueInfo>();
        foreach (var url in urls)
        {
            try { result.Add(await DescribeAsync(url)); }
            catch (EngineException e) when (e.Code.Contains("NonExistent", StringComparison.Ordinal)) { }
        }
        return result.OrderBy(q => q.Name, StringComparer.Ordinal).ToList();
    }

    public async Task<QueueInfo> DescribeAsync(string url)
    {
        var response = await Call("GetQueueAttributes", new JsonObject { ["QueueUrl"] = url, ["AttributeNames"] = new JsonArray("All") });
        var attributes = (response["Attributes"] as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "", StringComparer.Ordinal);
        return new QueueInfo(url, url[(url.LastIndexOf('/') + 1)..], attributes);
    }

    public async Task<string> CreateAsync(string name, IReadOnlyDictionary<string, string> attributes, IEnumerable<(string Key, string Value)>? tags = null)
    {
        var request = new JsonObject { ["QueueName"] = name, ["Attributes"] = ToJson(attributes) };
        if (name.EndsWith(".fifo", StringComparison.Ordinal)) ((JsonObject)request["Attributes"]!)["FifoQueue"] = "true";
        var tagList = (tags ?? []).Where(t => t.Key.Trim().Length > 0).ToList();
        if (tagList.Count > 0) request["tags"] = ToJson(tagList.ToDictionary(t => t.Key, t => t.Value));
        var response = await Call("CreateQueue", request);
        return response["QueueUrl"]?.ToString() ?? "";
    }

    public Task SetAttributesAsync(string url, IReadOnlyDictionary<string, string> attributes) => Call("SetQueueAttributes", new JsonObject { ["QueueUrl"] = url, ["Attributes"] = ToJson(attributes) });
    public Task DeleteAsync(string url) => Call("DeleteQueue", new JsonObject { ["QueueUrl"] = url });
    public Task PurgeAsync(string url) => Call("PurgeQueue", new JsonObject { ["QueueUrl"] = url });

    public async Task<Dictionary<string, string>> TagsAsync(string url)
    {
        var response = await Call("ListQueueTags", new JsonObject { ["QueueUrl"] = url });
        return (response["Tags"] as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "", StringComparer.Ordinal);
    }

    /// <summary>Makes the queue's tags equal to <paramref name="wanted"/>.</summary>
    public async Task SetTagsAsync(string url, IReadOnlyList<(string Key, string Value)> wanted)
    {
        var current = await TagsAsync(url);
        var keep = wanted.Where(t => t.Key.Trim().Length > 0).ToDictionary(t => t.Key.Trim(), t => t.Value, StringComparer.Ordinal);
        var remove = current.Keys.Where(k => !keep.ContainsKey(k)).ToList();
        if (remove.Count > 0) await Call("UntagQueue", new JsonObject { ["QueueUrl"] = url, ["TagKeys"] = new JsonArray(remove.Select(k => (JsonNode?)k).ToArray()) });
        if (keep.Count > 0) await Call("TagQueue", new JsonObject { ["QueueUrl"] = url, ["Tags"] = ToJson(keep) });
    }

    public async Task<string> SendAsync(string url, string body, int delaySeconds = 0, IEnumerable<(string Key, string Value)>? attributes = null, string? group = null, string? dedup = null)
    {
        var request = new JsonObject { ["QueueUrl"] = url, ["MessageBody"] = body };
        if (delaySeconds > 0 && !url.EndsWith(".fifo", StringComparison.Ordinal)) request["DelaySeconds"] = delaySeconds;
        var named = (attributes ?? []).Where(a => a.Key.Trim().Length > 0).ToList();
        if (named.Count > 0)
        {
            var map = new JsonObject();
            foreach (var (k, v) in named) map[k.Trim()] = new JsonObject { ["DataType"] = "String", ["StringValue"] = v };
            request["MessageAttributes"] = map;
        }
        if (url.EndsWith(".fifo", StringComparison.Ordinal))
        {
            request["MessageGroupId"] = string.IsNullOrWhiteSpace(group) ? "console" : group;
            request["MessageDeduplicationId"] = string.IsNullOrWhiteSpace(dedup) ? Guid.NewGuid().ToString("N") : dedup;
        }
        var response = await Call("SendMessage", request);
        return response["MessageId"]?.ToString() ?? "";
    }

    public async Task<List<QueueMessage>> ReceiveAsync(string url, int max = 10, int waitSeconds = 0, int? visibility = null)
    {
        var request = new JsonObject { ["QueueUrl"] = url, ["MaxNumberOfMessages"] = Math.Clamp(max, 1, 10), ["WaitTimeSeconds"] = Math.Clamp(waitSeconds, 0, 20), ["AttributeNames"] = new JsonArray("All"), ["MessageAttributeNames"] = new JsonArray("All") };
        if (visibility is { } v) request["VisibilityTimeout"] = v;
        var response = await Call("ReceiveMessage", request);
        var timeout = visibility ?? (await DescribeAsync(url)).Visibility;
        var now = DateTimeOffset.UtcNow;
        return (response["Messages"] as JsonArray ?? []).OfType<JsonObject>().Select(m =>
        {
            var attrs = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in m["Attributes"] as JsonObject ?? []) attrs[p.Key] = p.Value?.ToString() ?? "";
            foreach (var p in m["MessageAttributes"] as JsonObject ?? []) attrs["message:" + p.Key] = (p.Value as JsonObject)?["StringValue"]?.ToString() ?? "";
            var count = int.TryParse(attrs.GetValueOrDefault("ApproximateReceiveCount"), out var c) ? c : 1;
            DateTimeOffset? sent = long.TryParse(attrs.GetValueOrDefault("SentTimestamp"), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : null;
            return new QueueMessage(m["MessageId"]?.ToString() ?? "", m["Body"]?.ToString() ?? "", m["ReceiptHandle"]?.ToString() ?? "", count, sent, now, timeout, attrs);
        }).ToList();
    }

    public Task ChangeVisibilityAsync(string url, string receipt, int seconds) => Call("ChangeMessageVisibility", new JsonObject { ["QueueUrl"] = url, ["ReceiptHandle"] = receipt, ["VisibilityTimeout"] = seconds });
    public Task DeleteMessageAsync(string url, string receipt) => Call("DeleteMessage", new JsonObject { ["QueueUrl"] = url, ["ReceiptHandle"] = receipt });

    public async Task<int> DeleteMessagesAsync(string url, IReadOnlyList<string> receipts)
    {
        var deleted = 0;
        for (var i = 0; i < receipts.Count; i += 10)
        {
            var entries = new JsonArray(receipts.Skip(i).Take(10).Select((r, n) => (JsonNode?)new JsonObject { ["Id"] = (i + n).ToString(CultureInfo.InvariantCulture), ["ReceiptHandle"] = r }).ToArray());
            var response = await Call("DeleteMessageBatch", new JsonObject { ["QueueUrl"] = url, ["Entries"] = entries });
            deleted += (response["Successful"] as JsonArray)?.Count ?? 0;
        }
        return deleted;
    }

    public async Task<List<string>> DeadLetterSourcesAsync(string url)
    {
        var response = await Call("ListDeadLetterSourceQueues", new JsonObject { ["QueueUrl"] = url });
        return (response["queueUrls"] as JsonArray ?? response["QueueUrls"] as JsonArray ?? []).Select(x => x?.ToString()).OfType<string>().ToList();
    }

    public async Task<string> StartMoveAsync(string sourceArn, string? destinationArn)
    {
        var request = new JsonObject { ["SourceArn"] = sourceArn };
        if (!string.IsNullOrEmpty(destinationArn)) request["DestinationArn"] = destinationArn;
        return (await Call("StartMessageMoveTask", request))["TaskHandle"]?.ToString() ?? "";
    }

    public async Task<List<MoveTask>> MoveTasksAsync(string sourceArn)
    {
        var response = await Call("ListMessageMoveTasks", new JsonObject { ["SourceArn"] = sourceArn });
        return (response["Results"] as JsonArray ?? []).OfType<JsonObject>().Select(t => new MoveTask(
            t["TaskHandle"]?.ToString() ?? "", t["SourceArn"]?.ToString() ?? sourceArn, t["DestinationArn"]?.ToString() ?? "", t["Status"]?.ToString() ?? "",
            long.TryParse(t["ApproximateNumberOfMessagesMoved"]?.ToString(), out var m) ? m : 0, long.TryParse(t["ApproximateNumberOfMessagesToMove"]?.ToString(), out var n) ? n : 0,
            long.TryParse(t["StartedTimestamp"]?.ToString(), out var s) ? DateTimeOffset.FromUnixTimeMilliseconds(s) : null, t["FailureReason"]?.ToString() ?? "")).ToList();
    }

    public Task CancelMoveAsync(string handle) => Call("CancelMessageMoveTask", new JsonObject { ["TaskHandle"] = handle });

    private static JsonObject ToJson(IReadOnlyDictionary<string, string> map)
    {
        var o = new JsonObject();
        foreach (var (k, v) in map) o[k] = v;
        return o;
    }

    public static string RedrivePolicy(string deadLetterArn, int maxReceives) =>
        new JsonObject { ["deadLetterTargetArn"] = deadLetterArn, ["maxReceiveCount"] = maxReceives }.ToJsonString();

    /// <summary>Reads the target and the receive count out of a redrive policy.</summary>
    public static (string Arn, int Max)? ParseRedrive(string policy)
    {
        if (string.IsNullOrWhiteSpace(policy)) return null;
        try
        {
            var o = JsonNode.Parse(policy) as JsonObject;
            var arn = o?["deadLetterTargetArn"]?.ToString();
            return arn is null ? null : (arn, int.TryParse(o?["maxReceiveCount"]?.ToString(), out var n) ? n : 10);
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    public static string AccessTemplate(string queueArn, string account, string action) => new JsonObject
    {
        ["Version"] = "2012-10-17",
        ["Statement"] = new JsonArray(new JsonObject
        {
            ["Sid"] = "console-" + action.Replace("sqs:", "", StringComparison.Ordinal).ToLowerInvariant(),
            ["Effect"] = "Allow",
            ["Principal"] = new JsonObject { ["AWS"] = $"arn:aws:iam::{account}:root" },
            ["Action"] = action,
            ["Resource"] = queueArn,
        }),
    }.ToJsonString();
}
