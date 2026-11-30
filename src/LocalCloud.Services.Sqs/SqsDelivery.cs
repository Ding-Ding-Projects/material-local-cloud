using System.Globalization;
using System.Text;
using LocalCloud.Core;

namespace LocalCloud.Services.Sqs;

public sealed partial class SqsService
{
    /// <summary>
    /// Accepts a message from another service, such as a topic. The queue policy decides for a service principal;
    /// a user principal inside the same account is decided by its identity policy.
    /// </summary>
    private Task<string?> DeliverAsync(TargetDispatcher.Delivery d, CancellationToken cancel)
    {
        QueueRef q;
        try { q = FromArn(d.TargetArn, "TargetArn"); }
        catch (SqsFault f) { throw new AwsException("InvalidParameterValue", f.Message); }
        var store = StoreOf(q.Account, q.Region);
        var queue = store.Read(s => s.Get<QueueEntity>("queue", q.Name))
            ?? throw new AwsException("AWS.SimpleQueueService.NonExistentQueue", "The specified queue does not exist.", 400);
        var mode = _engine.Options.IamMode;
        if (mode != IamMode.Off)
        {
            var sourceAccount = d.SourceArn.Split(':') is { Length: 6 } p && p[4].Length > 0 ? p[4] : d.Caller?.AccountId ?? q.Account;
            var principal = d.Caller ?? Principal.Service(d.SourceService, sourceAccount);
            var context = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["aws:SourceArn"] = [d.SourceArn], ["aws:SourceAccount"] = [sourceAccount],
                ["aws:CurrentTime"] = [_engine.Clock.Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)],
            };
            var decision = PolicyEvaluator.Evaluate(new AuthorizationRequest
            {
                Principal = principal, Action = "sqs:SendMessage", Resource = q.Arn, ResourceAccount = q.Account,
                ResourcePolicy = queue.Policy is { } text ? Policy.Parse("queue", text) : null, Context = context,
            });
            if (!decision.Allowed && mode == IamMode.Enforce)
                throw new AwsException("AccessDenied", $"{principal.Arn} is not authorized to perform: sqs:SendMessage on resource: {q.Arn}", 403);
        }
        var attributes = d.Attributes.ToDictionary(
            p => p.Key,
            p => p.Value.Type.StartsWith("Binary", StringComparison.Ordinal) ? new MessageAttribute(p.Value.Type, null, p.Value.Value) : new MessageAttribute(p.Value.Type, p.Value.Value, null),
            StringComparer.Ordinal);
        string? group = null, dedup = null;
        if (queue.Fifo)
        {
            group = d.MessageGroupId ?? throw new AwsException("InvalidParameterValue", "A FIFO queue needs a message group id.");
            dedup = d.DeduplicationId ?? (queue.Flag("ContentBasedDeduplication") ? SqsHashes.ContentDedup(d.Payload) : throw new AwsException("InvalidParameterValue", "A FIFO queue needs a deduplication id."));
        }
        var size = Encoding.UTF8.GetByteCount(d.Payload) + attributes.Sum(p => p.Value.Size(p.Key));
        if (size > queue.MaxSize) throw new AwsException("InvalidParameterValue", $"The message is larger than the queue limit of {queue.MaxSize} bytes.");
        var result = Enqueue(store, q, new Outgoing(d.Payload, null, attributes, null, group, dedup, size), d.SourceService, _engine.Clock.Now.ToUnixTimeMilliseconds());
        return Task.FromResult<string?>(result["MessageId"]!.GetValue<string>());
    }

    /// <summary>The queue access offered to services that poll a queue.</summary>
    internal sealed class SqsQueueAccess(SqsService service) : IQueueAccess
    {
        private static QueueRef Parse(string arn)
        {
            try { return FromArn(arn, "QueueArn"); }
            catch (SqsFault f) { throw new AwsException("InvalidParameterValue", f.Message); }
        }

        public bool Exists(string queueArn)
        {
            var q = Parse(queueArn);
            return service.StoreOf(q.Account, q.Region).Read(s => s.Get<QueueEntity>("queue", q.Name)) is not null;
        }

        public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(string queueArn, int maxMessages, TimeSpan wait, int? visibilityTimeoutSeconds, CancellationToken cancel)
        {
            var q = Parse(queueArn);
            var rows = await service.PollAsync(q, Math.Clamp(maxMessages, 1, 10), wait, visibilityTimeoutSeconds, null, cancel);
            return rows.Select(r => new QueueMessage(r.Id, r.Handle!, r.Body, r.Md5, r.Receives, DateTimeOffset.FromUnixTimeMilliseconds(r.Sent), r.Group, r.Dedup,
                AttributesOf(r).ToDictionary(p => p.Key, p => (p.Value.Type, p.Value.Value), StringComparer.Ordinal))).ToList();
        }

        public void Delete(string queueArn, string receiptHandle)
        {
            var q = Parse(queueArn);
            try { service.StoreOf(q.Account, q.Region).Write(s => SqsService.Delete(s, q.Name, receiptHandle)); }
            catch (SqsFault f) { throw new AwsException(f.QueryCode, f.Message); }
        }

        public void ChangeVisibility(string queueArn, string receiptHandle, int visibilityTimeoutSeconds)
        {
            var q = Parse(queueArn);
            var pulses = new List<string>();
            try { service.StoreOf(q.Account, q.Region).Write(s => Extend(s, q, receiptHandle, visibilityTimeoutSeconds, service._engine.Clock.Now.ToUnixTimeMilliseconds(), pulses)); }
            catch (SqsFault f) { throw new AwsException(f.QueryCode, f.Message); }
            foreach (var p in pulses) service._signals.Pulse(p);
        }
    }
}
