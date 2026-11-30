using System.Text.Json.Nodes;
using LocalCloud.Core;

namespace LocalCloud.Services.Lambda;

// Every point where the function service reaches another service lives in this file, so the engine
// owner can wire the real services in one place. Each interface is resolved at the moment of use with
// engine.Shared<T>(). When a service does not provide its adapter, the dependent feature answers with a
// clear error (code from S3, event source mappings) or falls back (logs).

/// <summary>Reads a deployment package from a bucket. Set by the S3 service.</summary>
public interface ILambdaCodeSource
{
    /// <summary>Returns null when the object does not exist.</summary>
    Task<Stream?> OpenAsync(Principal caller, string account, string bucket, string key, string? versionId, CancellationToken cancel);
}

/// <summary>One queue message handed to a function.</summary>
public sealed record LambdaQueueMessage(
    string MessageId, string ReceiptHandle, string Body, string Md5OfBody, int ReceiveCount, long SentTimestampMs,
    IReadOnlyDictionary<string, (string Type, string Value)> MessageAttributes, string? MessageGroupId = null);

/// <summary>Queue access for event source mappings. Set by the SQS service.</summary>
public interface ILambdaQueueAccess
{
    /// <summary>Returns up to max messages, hidden from other receivers for the visibility timeout. Null means the queue does not exist.</summary>
    Task<IReadOnlyList<LambdaQueueMessage>?> ReceiveAsync(Principal caller, string queueArn, int max, int waitSeconds, int? visibilityTimeoutSeconds, CancellationToken cancel);

    Task DeleteAsync(Principal caller, string queueArn, IReadOnlyList<string> receiptHandles, CancellationToken cancel);

    /// <summary>Makes messages visible again after a failed batch.</summary>
    Task ReleaseAsync(Principal caller, string queueArn, IReadOnlyList<string> receiptHandles, CancellationToken cancel);
}

/// <summary>One change record of a table stream, already shaped as an element of the function event's Records array.</summary>
public sealed record LambdaStreamRecord(string SequenceNumber, JsonObject EventRecord);

/// <summary>Stream access for event source mappings. Set by the DynamoDB service.</summary>
public interface ILambdaStreamAccess
{
    /// <summary>Shard ids of a stream. Null means the stream does not exist.</summary>
    Task<IReadOnlyList<string>?> ListShardsAsync(Principal caller, string streamArn, CancellationToken cancel);

    /// <summary>Records after the position. position is TRIM_HORIZON, LATEST, AT_TIMESTAMP:epoch-ms or AFTER:sequence-number.</summary>
    Task<IReadOnlyList<LambdaStreamRecord>> ReadAsync(Principal caller, string streamArn, string shardId, string position, int limit, CancellationToken cancel);
}

public sealed record LambdaLogEvent(DateTimeOffset Time, string Message);

/// <summary>Where function output goes. Set by the logs service; without it the Lambda service keeps the output itself.</summary>
public interface ILambdaLogSink
{
    Task PutAsync(string account, string region, string group, string stream, IReadOnlyList<LambdaLogEvent> events, CancellationToken cancel);
}

public sealed record LambdaMetric(string Name, double Value, string Unit, DateTimeOffset Time, IReadOnlyDictionary<string, string> Dimensions);

/// <summary>Receives AWS/Lambda metrics. Set by the metrics service; without it metrics are dropped.</summary>
public interface ILambdaMetricSink
{
    void Put(string account, string region, IReadOnlyList<LambdaMetric> metrics);
}
