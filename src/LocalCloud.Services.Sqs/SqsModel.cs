using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LocalCloud.Core;

namespace LocalCloud.Services.Sqs;

/// <summary>A queue and its configured attributes. Defaults are not stored, so a changed default never rewrites a queue.</summary>
internal sealed class QueueEntity
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Tags { get; set; } = new(StringComparer.Ordinal);
    public long Created { get; set; }
    public long Modified { get; set; }
    public long LastPurgeMs { get; set; }

    [JsonIgnore] public bool Fifo => Name.EndsWith(".fifo", StringComparison.Ordinal);

    public string Get(string name, string fallback) => Attributes.TryGetValue(name, out var v) ? v : fallback;
    public int Int(string name, int fallback) => Attributes.TryGetValue(name, out var v) && int.TryParse(v, CultureInfo.InvariantCulture, out var n) ? n : fallback;
    public bool Flag(string name) => Attributes.TryGetValue(name, out var v) && v == "true";

    [JsonIgnore] public int Visibility => Int("VisibilityTimeout", 30);
    [JsonIgnore] public int Delay => Int("DelaySeconds", 0);
    [JsonIgnore] public int Retention => Int("MessageRetentionPeriod", 345600);
    [JsonIgnore] public int MaxSize => Int("MaximumMessageSize", 1048576);
    [JsonIgnore] public int WaitSeconds => Int("ReceiveMessageWaitTimeSeconds", 0);
    [JsonIgnore] public string? Policy => Attributes.TryGetValue("Policy", out var p) && p.Length > 0 ? p : null;

    [JsonIgnore] public (string Target, int MaxReceives)? Redrive
    {
        get
        {
            if (!Attributes.TryGetValue("RedrivePolicy", out var text) || text.Length == 0) return null;
            var o = JsonNode.Parse(text)!.AsObject();
            return (o["deadLetterTargetArn"]!.GetValue<string>(), int.Parse(o["maxReceiveCount"]!.ToString(), CultureInfo.InvariantCulture));
        }
    }
}

/// <summary>A message stored in the message table.</summary>
internal sealed class MessageRow
{
    public long Seq { get; set; }
    public string Id { get; set; } = "";
    public string Body { get; set; } = "";
    public string Md5 { get; set; } = "";
    public string? Attrs { get; set; }
    public string? AttrsMd5 { get; set; }
    public string? Trace { get; set; }
    public string? TraceMd5 { get; set; }
    public string? Group { get; set; }
    public string? Dedup { get; set; }
    public string Sender { get; set; } = "";
    public long Sent { get; set; }
    public long Visible { get; set; }
    public int Receives { get; set; }
    public long? FirstReceived { get; set; }
    public string? Handle { get; set; }
    public string? Source { get; set; }
}

/// <summary>Message attribute as sent by a client. A binary value is kept as base64 text.</summary>
internal sealed record MessageAttribute(string Type, string? String, string? Binary)
{
    public bool IsBinary => Type.StartsWith("Binary", StringComparison.Ordinal);
    public string Value => IsBinary ? Binary! : String!;
    public int Size(string name) => Encoding.UTF8.GetByteCount(name) + Encoding.UTF8.GetByteCount(Type) + (IsBinary ? Convert.FromBase64String(Binary!).Length : Encoding.UTF8.GetByteCount(String!));
}

/// <summary>An error with its short name, its legacy Query code and its status. The service turns it into the wire form.</summary>
internal sealed class SqsFault(string name, string queryCode, string message, int status = 400, int? queryStatus = null) : Exception(message)
{
    public string Name { get; } = name;
    public string QueryCode { get; } = queryCode;
    public int Status { get; } = status;
    public int QueryStatus { get; } = queryStatus ?? status;

    public static SqsFault Invalid(string message) => new("InvalidParameterValue", "InvalidParameterValue", message);
    public static SqsFault Missing(string name) => new("MissingRequiredParameterException", "MissingParameter", $"The request must contain the parameter {name}.");
    public static SqsFault AttributeValue(string name, string reason) => new("InvalidAttributeValue", "InvalidAttributeValue", $"Invalid value for the parameter {name}. Reason: {reason}");
    public static SqsFault AttributeName(string name) => new("InvalidAttributeName", "InvalidAttributeName", $"Unknown Attribute {name}.");
    public static SqsFault NoQueue(string message = "The specified queue does not exist.") => new("QueueDoesNotExist", "AWS.SimpleQueueService.NonExistentQueue", message);
    public static SqsFault NotFound(string message) => new("ResourceNotFoundException", "AWS.SimpleQueueService.ResourceNotFoundException", message, 400, 404);
}

internal static class SqsHashes
{
    public static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>The published algorithm: sorted names, each with length-prefixed name, data type, a transport byte and the value.</summary>
    public static string AttributesMd5(IReadOnlyDictionary<string, MessageAttribute> attributes)
    {
        using var stream = new MemoryStream();
        static void Write(Stream s, ReadOnlySpan<byte> bytes)
        {
            Span<byte> length = stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
            s.Write(length);
            s.Write(bytes);
        }
        foreach (var (name, a) in attributes.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            Write(stream, Encoding.UTF8.GetBytes(name));
            Write(stream, Encoding.UTF8.GetBytes(a.Type));
            if (a.IsBinary)
            {
                stream.WriteByte(2);
                Write(stream, Convert.FromBase64String(a.Binary!));
            }
            else
            {
                stream.WriteByte(1);
                Write(stream, Encoding.UTF8.GetBytes(a.String!));
            }
        }
        return Convert.ToHexStringLower(MD5.HashData(stream.ToArray()));
    }

    public static string ContentDedup(string body) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(body)));
}

/// <summary>Validates and normalizes the names and values of queue attributes.</summary>
internal static class SqsAttributes
{
    private static readonly HashSet<string> Writable = new(StringComparer.Ordinal)
    {
        "DelaySeconds", "MaximumMessageSize", "MessageRetentionPeriod", "Policy", "ReceiveMessageWaitTimeSeconds", "VisibilityTimeout",
        "RedrivePolicy", "RedriveAllowPolicy", "KmsMasterKeyId", "KmsDataKeyReusePeriodSeconds", "SqsManagedSseEnabled",
        "FifoQueue", "ContentBasedDeduplication", "DeduplicationScope", "FifoThroughputLimit",
    };

    private static readonly HashSet<string> FifoOnly = new(StringComparer.Ordinal) { "FifoQueue", "ContentBasedDeduplication", "DeduplicationScope", "FifoThroughputLimit" };

    public static readonly string[] AllNames =
    [
        "ApproximateNumberOfMessages", "ApproximateNumberOfMessagesDelayed", "ApproximateNumberOfMessagesNotVisible", "CreatedTimestamp", "DelaySeconds",
        "LastModifiedTimestamp", "MaximumMessageSize", "MessageRetentionPeriod", "Policy", "QueueArn", "ReceiveMessageWaitTimeSeconds", "RedrivePolicy",
        "RedriveAllowPolicy", "VisibilityTimeout", "KmsMasterKeyId", "KmsDataKeyReusePeriodSeconds", "SqsManagedSseEnabled", "FifoQueue",
        "ContentBasedDeduplication", "DeduplicationScope", "FifoThroughputLimit",
    ];

    private static string Range(string name, string text, int min, int max)
    {
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < min || n > max)
            throw SqsFault.AttributeValue(name, $"Must be between {min} and {max}, if provided.");
        return n.ToString(CultureInfo.InvariantCulture);
    }

    private static string Bool(string name, string text) =>
        text is "true" or "false" ? text : throw SqsFault.AttributeValue(name, "Must be either true or false.");

    /// <summary>Checks one attribute set. <paramref name="creating"/> allows FifoQueue, which can never change afterwards.</summary>
    public static Dictionary<string, string> Normalize(IReadOnlyDictionary<string, string> input, bool fifo, bool creating)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in input)
        {
            if (!Writable.Contains(name) || name == "FifoQueue" && !creating) throw SqsFault.AttributeName(name);
            if (FifoOnly.Contains(name) && !fifo && !(name == "FifoQueue" && value == "false"))
                throw new SqsFault("InvalidAttributeName", "InvalidAttributeName", $"You can specify the {name} only for FIFO queues.");
            result[name] = name switch
            {
                "DelaySeconds" => Range(name, value, 0, 900),
                "MaximumMessageSize" => Range(name, value, 1024, 1048576),
                "MessageRetentionPeriod" => Range(name, value, 60, 1209600),
                "ReceiveMessageWaitTimeSeconds" => Range(name, value, 0, 20),
                "VisibilityTimeout" => Range(name, value, 0, 43200),
                "KmsDataKeyReusePeriodSeconds" => Range(name, value, 60, 86400),
                "SqsManagedSseEnabled" or "ContentBasedDeduplication" or "FifoQueue" => Bool(name, value),
                "DeduplicationScope" => value is "messageGroup" or "queue" ? value : throw SqsFault.AttributeValue(name, "Must be messageGroup or queue."),
                "FifoThroughputLimit" => value is "perQueue" or "perMessageGroupId" ? value : throw SqsFault.AttributeValue(name, "Must be perQueue or perMessageGroupId."),
                "Policy" => CheckPolicy(value),
                "RedriveAllowPolicy" => CheckAllowPolicy(value),
                "RedrivePolicy" => CheckRedrive(value),
                _ => value,
            };
        }
        return result;
    }

    public static string CheckPolicy(string value)
    {
        if (value.Length == 0) return value;
        try { Policy.Parse("queue", value); }
        catch (AwsException e) { throw SqsFault.AttributeValue("Policy", e.Message); }
        return value;
    }

    private static string CheckAllowPolicy(string value)
    {
        if (value.Length == 0) return value;
        var o = TryObject(value, "RedriveAllowPolicy");
        var mode = o["redrivePermission"]?.GetValue<string>();
        if (mode is not ("allowAll" or "denyAll" or "byQueue")) throw SqsFault.AttributeValue("RedriveAllowPolicy", "redrivePermission must be allowAll, denyAll or byQueue.");
        var sources = o["sourceQueueArns"] as JsonArray;
        if (mode == "byQueue" && (sources is null || sources.Count is 0 or > 10)) throw SqsFault.AttributeValue("RedriveAllowPolicy", "byQueue needs between 1 and 10 sourceQueueArns.");
        if (mode != "byQueue" && sources is not null) throw SqsFault.AttributeValue("RedriveAllowPolicy", "sourceQueueArns is only valid with byQueue.");
        return value;
    }

    private static string CheckRedrive(string value)
    {
        if (value.Length == 0) return value;
        var o = TryObject(value, "RedrivePolicy");
        if (o["deadLetterTargetArn"] is not JsonValue { } target || !target.TryGetValue<string>(out var arn) || arn.Split(':').Length != 6 || arn.Split(':')[2] != "sqs")
            throw SqsFault.AttributeValue("RedrivePolicy", "deadLetterTargetArn must be a queue ARN.");
        if (o["maxReceiveCount"] is null || !int.TryParse(o["maxReceiveCount"]!.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count is < 1 or > 1000)
            throw SqsFault.AttributeValue("RedrivePolicy", "maxReceiveCount must be between 1 and 1000.");
        return value;
    }

    private static JsonObject TryObject(string text, string name)
    {
        try { return JsonNode.Parse(text) as JsonObject ?? throw SqsFault.AttributeValue(name, "The value must be a JSON object."); }
        catch (System.Text.Json.JsonException) { throw SqsFault.AttributeValue(name, "The value is not valid JSON."); }
    }

    /// <summary>Checks combinations that depend on several attributes.</summary>
    public static void CheckCombined(QueueEntity queue)
    {
        if (queue.Fifo && queue.Get("FifoThroughputLimit", "perQueue") == "perMessageGroupId" && queue.Get("DeduplicationScope", "queue") != "messageGroup")
            throw SqsFault.AttributeValue("FifoThroughputLimit", "perMessageGroupId needs DeduplicationScope messageGroup.");
        if (queue.Flag("SqsManagedSseEnabled") && queue.Get("KmsMasterKeyId", "").Length > 0)
            throw SqsFault.AttributeValue("SqsManagedSseEnabled", "It cannot be combined with a KMS key.");
    }
}
