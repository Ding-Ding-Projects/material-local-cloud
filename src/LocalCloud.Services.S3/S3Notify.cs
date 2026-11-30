using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LocalCloud.Core;

namespace LocalCloud.Services.S3;

public sealed partial class S3Service
{
    private sealed record NotificationTarget(string Service, string Arn, string? Id, List<string> Events, List<(string Name, string Value)> Rules);

    private readonly ConcurrentDictionary<Task, byte> _deliveries = new();

    [GeneratedRegex(@"^(s3:)?((ObjectCreated|ObjectRemoved|ObjectTagging|LifecycleExpiration|ObjectRestore|Replication|ObjectAcl):[A-Za-z*]+|LifecycleTransition|IntelligentTiering|ReducedRedundancyLostObject)$")]
    private static partial Regex EventPattern();

    private static bool KnownEvent(string name) => EventPattern().IsMatch(name);

    private static IEnumerable<NotificationTarget> NotificationTargets(XElement root)
    {
        foreach (var (element, arnName, service) in new[] { ("TopicConfiguration", "Topic", "sns"), ("QueueConfiguration", "Queue", "sqs"), ("CloudFunctionConfiguration", "CloudFunction", "lambda"), ("LambdaFunctionConfiguration", "LambdaFunctionArn", "lambda") })
            foreach (var config in Children(root, element))
            {
                var arn = Text(config, arnName) ?? Text(config, "Invoke") ?? throw S3Errors.MalformedXml();
                var rules = Children(Child(Child(config, "Filter"), "S3Key"), "FilterRule").Select(f => (Text(f, "Name") ?? "", Text(f, "Value") ?? "")).ToList();
                yield return new NotificationTarget(service, arn, Text(config, "Id"), Children(config, "Event").Select(e => e.Value).ToList(), rules);
            }
    }

    private static bool EventMatches(string configured, string actual)
    {
        var name = configured.StartsWith("s3:", StringComparison.Ordinal) ? configured[3..] : configured;
        return name.EndsWith('*') ? actual.StartsWith(name[..^1], StringComparison.Ordinal) : name == actual;
    }

    private static bool FilterMatches(NotificationTarget target, string key) =>
        target.Rules.All(rule => rule.Name.ToLowerInvariant() switch
        {
            "prefix" => key.StartsWith(rule.Value, StringComparison.Ordinal),
            "suffix" => key.EndsWith(rule.Value, StringComparison.Ordinal),
            _ => true,
        });

    /// <summary>Queues delivery of an event to every configured destination. Delivery never changes the result of the request.</summary>
    private void Notify(AwsContext? c, Bucket bucket, string eventName, ObjectRow row)
    {
        if (Config(bucket.Name, "notification") is not { } xml) return;
        var root = ParseXml(Encoding.UTF8.GetBytes(xml)).Root!;
        var now = c?.Now ?? _engine.Clock.Now;
        var requestId = c?.RequestId ?? Guid.NewGuid().ToString();
        var principal = c?.Principal.UserId ?? "lifecycle";
        var ip = c?.Http.Connection.RemoteIpAddress?.MapToIPv4().ToString() ?? "127.0.0.1";
        var sequencer = row.Seq.ToString("X16", CultureInfo.InvariantCulture);
        var bucketArn = ObjectArn(bucket.Name);

        foreach (var target in NotificationTargets(root))
        {
            if (!target.Events.Any(e => EventMatches(e, eventName)) || !FilterMatches(target, row.Key)) continue;
            var obj = new JsonObject { ["key"] = UrlEncode(row.Key).Replace("%20", "+", StringComparison.Ordinal), ["sequencer"] = sequencer };
            if (!row.Marker) { obj["size"] = row.Size; obj["eTag"] = row.Etag; }
            if (Versioned(bucket, row)) obj["versionId"] = row.Version;
            var record = new JsonObject
            {
                ["eventVersion"] = "2.1", ["eventSource"] = "aws:s3", ["awsRegion"] = bucket.Region, ["eventTime"] = IsoMs(now), ["eventName"] = eventName,
                ["userIdentity"] = new JsonObject { ["principalId"] = principal },
                ["requestParameters"] = new JsonObject { ["sourceIPAddress"] = ip },
                ["responseElements"] = new JsonObject { ["x-amz-request-id"] = requestId, ["x-amz-id-2"] = requestId },
                ["s3"] = new JsonObject
                {
                    ["s3SchemaVersion"] = "1.0", ["configurationId"] = target.Id ?? "",
                    ["bucket"] = new JsonObject { ["name"] = bucket.Name, ["ownerIdentity"] = new JsonObject { ["principalId"] = bucket.Account }, ["arn"] = bucketArn },
                    ["object"] = obj,
                },
            };
            Deliver(new TargetDispatcher.Delivery { TargetArn = target.Arn, SourceArn = bucketArn, SourceService = "s3", Payload = new JsonObject { ["Records"] = new JsonArray(record) }.ToJsonString(Wire.Options), Caller = Principal.Service("s3", bucket.Account) });
        }

        if (Child(root, "EventBridgeConfiguration") is null) return;
        var (type, reason) = eventName switch
        {
            var n when n.StartsWith("ObjectCreated", StringComparison.Ordinal) => ("Object Created", eventName switch { "ObjectCreated:Copy" => "CopyObject", "ObjectCreated:Post" => "PostObject", "ObjectCreated:CompleteMultipartUpload" => "CompleteMultipartUpload", _ => "PutObject" }),
            "ObjectRemoved:DeleteMarkerCreated" => ("Object Deleted", "DeleteObject"),
            var n when n.StartsWith("ObjectRemoved", StringComparison.Ordinal) => ("Object Deleted", "DeleteObject"),
            var n when n.StartsWith("LifecycleExpiration", StringComparison.Ordinal) => ("Object Deleted", "Lifecycle Expiration"),
            var n when n.StartsWith("ObjectTagging", StringComparison.Ordinal) => ("Object Tags Added", "PutObjectTagging"),
            _ => ("Object ACL Updated", "PutObjectAcl"),
        };
        var detail = new JsonObject
        {
            ["version"] = "0", ["bucket"] = new JsonObject { ["name"] = bucket.Name },
            ["object"] = new JsonObject { ["key"] = row.Key, ["size"] = row.Size, ["etag"] = row.Etag, ["version-id"] = row.Version, ["sequencer"] = sequencer },
            ["request-id"] = requestId, ["requester"] = bucket.Account, ["source-ip-address"] = ip, ["reason"] = reason,
        };
        var envelope = new JsonObject
        {
            ["version"] = "0", ["id"] = Guid.NewGuid().ToString(), ["detail-type"] = type, ["source"] = "aws.s3", ["account"] = bucket.Account, ["time"] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["region"] = bucket.Region, ["resources"] = new JsonArray(bucketArn), ["detail"] = detail,
        };
        Deliver(new TargetDispatcher.Delivery { TargetArn = $"arn:aws:events:{bucket.Region}:{bucket.Account}:event-bus/default", SourceArn = bucketArn, SourceService = "s3", Payload = envelope.ToJsonString(Wire.Options), Caller = Principal.Service("s3", bucket.Account) });
    }

    private void Deliver(TargetDispatcher.Delivery delivery)
    {
        Task? task = null;
        task = Task.Run(async () =>
        {
            try { await _engine.Targets.SendAsync(delivery, _disposed.Token); }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A failed delivery never changes the write that caused it, but it must not vanish either.
                _engine.Log.Add(new RequestRecord(Guid.NewGuid().ToString(), _engine.Clock.Now, "s3", "NotificationDelivery", "", "", "", "", "", 500, 0, 0, e.GetType().Name + ": " + e.Message + " (" + delivery.TargetArn + ")", []));
            }
            finally { if (task is not null) _deliveries.TryRemove(task, out _); }
        });
        _deliveries[task] = 0;
    }

    /// <summary>Waits until every queued notification has been handed to its destination. Used by tests and shutdown.</summary>
    public Task WaitForDeliveriesAsync() => Task.WhenAll(_deliveries.Keys.ToArray());
}
