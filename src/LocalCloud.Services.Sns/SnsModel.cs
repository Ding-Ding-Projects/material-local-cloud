using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LocalCloud.Core;

namespace LocalCloud.Services.Sns;

/// <summary>A topic and its configured attributes.</summary>
internal sealed class TopicEntity
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.Ordinal);
    public List<KeyValuePair<string, string>> Tags { get; set; } = [];
    public long Created { get; set; }
    public bool Fifo => Name.EndsWith(".fifo", StringComparison.Ordinal);
    public string? Policy => Attributes.TryGetValue("Policy", out var p) && p.Length > 0 ? p : null;
    public bool ContentDedup => Attributes.TryGetValue("ContentBasedDeduplication", out var v) && v == "true";
    public string Signature => Attributes.GetValueOrDefault("SignatureVersion", "1");
}

/// <summary>One subscription. A pending subscription has a token and is not delivered to.</summary>
internal sealed class SubEntity
{
    public string Id { get; set; } = "";
    public string Topic { get; set; } = "";
    public string Arn { get; set; } = "";
    public string Protocol { get; set; } = "";
    public string Endpoint { get; set; } = "";
    public string Owner { get; set; } = "";
    public bool Confirmed { get; set; }
    public string? Token { get; set; }
    public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.Ordinal);
    public long Created { get; set; }

    public bool Raw => Attributes.GetValueOrDefault("RawMessageDelivery") == "true";
    public string? Filter => Attributes.TryGetValue("FilterPolicy", out var f) && f.Length > 0 ? f : null;
    public bool BodyScope => Attributes.GetValueOrDefault("FilterPolicyScope") == "MessageBody";
    public string? Redrive => Attributes.TryGetValue("RedrivePolicy", out var r) && r.Length > 0 ? r : null;
}

/// <summary>A message attribute as sent by a client. A binary value is kept as base64 text.</summary>
internal sealed record MessageAttr(string Type, string Value)
{
    public bool IsBinary => Type.StartsWith("Binary", StringComparison.Ordinal);
    public int Size(string name) => Encoding.UTF8.GetByteCount(name) + Encoding.UTF8.GetByteCount(Type) + (IsBinary ? Convert.FromBase64String(Value).Length : Encoding.UTF8.GetByteCount(Value));
}

/// <summary>The error shapes of the topic service.</summary>
internal static class Err
{
    public static AwsException Invalid(string message) => new("InvalidParameter", "Invalid parameter: " + message);
    public static AwsException InvalidValue(string message) => new("InvalidParameterValue", message);
    public static AwsException NotFound(string message) => new("NotFound", message, 404);
    public static AwsException Denied(string message) => new("AuthorizationError", message, 403);
    public static AwsException Limit(string code, string message) => new(code, message, 403);
}

internal static partial class SnsRules
{
    public const int MaxMessageBytes = 262144;
    public const int MaxTags = 50;

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,256}(\.fifo)?$")]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9_\-\.]{1,256}$")]
    private static partial Regex AttrName();

    [GeneratedRegex(@"^(String|Number|Binary|String\.Array)(\.[A-Za-z0-9_\-\.]{1,256})?$")]
    private static partial Regex DataType();

    public static bool ValidTopicName(string name) => NamePattern().IsMatch(name);

    public static (string Account, string Region, string Name) ParseTopicArn(string arn, string field = "TopicArn")
    {
        var parts = arn.Split(':');
        if (parts.Length != 6 || parts[0] != "arn" || parts[2] != "sns" || parts[4].Length != 12 || !parts[4].All(char.IsAsciiDigit) || !ValidTopicName(parts[5]))
            throw Err.Invalid($"{field}");
        return (parts[4], parts[3], parts[5]);
    }

    public static string Subject(string? subject)
    {
        if (subject is null) return "";
        if (subject.Length == 0) throw Err.Invalid("Subject");
        if (Encoding.UTF8.GetByteCount(subject) > 100 || subject.Any(ch => ch < 0x20 || ch > 0x7e) || subject[0] == ' ')
            throw Err.Invalid("Subject");
        return subject;
    }

    /// <summary>Checks the attribute set of one publish and returns it in a stable order.</summary>
    public static SortedDictionary<string, MessageAttr> Attributes(IReadOnlyDictionary<string, MessageAttr> input)
    {
        if (input.Count > 10) throw Err.Invalid("Number of message attributes [" + input.Count + "] exceeds the allowed maximum [10] for publish request");
        var result = new SortedDictionary<string, MessageAttr>(StringComparer.Ordinal);
        foreach (var (name, a) in input)
        {
            if (!AttrName().IsMatch(name) || name.StartsWith('.') || name.EndsWith('.') || name.Contains("..", StringComparison.Ordinal)
                || name.StartsWith("AWS.", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Amazon.", StringComparison.OrdinalIgnoreCase))
                throw Err.Invalid($"Invalid attribute name {name}");
            if (!DataType().IsMatch(a.Type)) throw Err.Invalid($"The message attribute '{name}' has an invalid message attribute type, the set of supported type prefixes is Binary, Number, and String.");
            if (a.Value.Length == 0) throw Err.Invalid($"The message attribute '{name}' must contain non-empty message attribute value for message attribute type '{a.Type}'.");
            if (a.Type.StartsWith("Number", StringComparison.Ordinal))
            {
                if (!double.TryParse(a.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || double.IsInfinity(n) || Math.Abs(n) > 1e9)
                    throw Err.Invalid($"The message attribute '{name}' with type 'Number' must have a numeric value between -10^9 and 10^9.");
            }
            else if (a.IsBinary)
            {
                try { _ = Convert.FromBase64String(a.Value); }
                catch (FormatException) { throw Err.Invalid($"The message attribute '{name}' must contain base64 binary data."); }
            }
            else if (a.Type.StartsWith("String.Array", StringComparison.Ordinal))
            {
                try
                {
                    if (JsonNode.Parse(a.Value) is not JsonArray array || array.Any(x => x is JsonObject or JsonArray))
                        throw Err.Invalid($"The message attribute '{name}' of type String.Array must be a JSON array of strings, numbers, booleans or null.");
                }
                catch (System.Text.Json.JsonException) { throw Err.Invalid($"The message attribute '{name}' of type String.Array must be a JSON array."); }
            }
            result[name] = a;
        }
        return result;
    }

    public static int Size(string message, IReadOnlyDictionary<string, MessageAttr> attributes) =>
        Encoding.UTF8.GetByteCount(message) + attributes.Sum(p => p.Value.Size(p.Key));

    public static string? Token(JsonObject o, string name) => o.TryGetPropertyValue(name, out var v) && v is JsonValue j && j.TryGetValue<string>(out var s) ? s : null;
}
