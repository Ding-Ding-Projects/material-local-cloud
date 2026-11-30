namespace LocalCloud.Core;

/// <summary>One message handed to a service that polls a queue, such as a function event source.</summary>
public sealed record QueueMessage(
    string MessageId, string ReceiptHandle, string Body, string BodyMd5, int ReceiveCount, DateTimeOffset SentAt,
    string? GroupId, string? DeduplicationId, IReadOnlyDictionary<string, (string Type, string Value)> Attributes);

/// <summary>
/// Queue access for services that poll a queue on behalf of a caller. Share it with
/// <see cref="EngineServices.Share{T}"/>. The caller is responsible for authorizing its own use.
/// </summary>
public interface IQueueAccess
{
    bool Exists(string queueArn);

    /// <summary>Receives up to <paramref name="maxMessages"/> messages, waiting up to <paramref name="wait"/> for the first one.</summary>
    Task<IReadOnlyList<QueueMessage>> ReceiveAsync(string queueArn, int maxMessages, TimeSpan wait, int? visibilityTimeoutSeconds, CancellationToken cancel);

    void Delete(string queueArn, string receiptHandle);

    void ChangeVisibility(string queueArn, string receiptHandle, int visibilityTimeoutSeconds);
}
