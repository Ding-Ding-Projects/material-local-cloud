namespace LocalCloud.Core;

/// <summary>An error returned to the caller in the shape its protocol expects.</summary>
public sealed class AwsException(string code, string message, int status = 400) : Exception(message)
{
    public string Code { get; } = code;
    public int Status { get; } = status;

    /// <summary>Extra members for JSON errors or extra elements for XML errors.</summary>
    public Dictionary<string, string> Details { get; } = new();

    /// <summary>Response headers to keep on the error response, such as a delete-marker flag or CORS headers.</summary>
    public Dictionary<string, string> Headers { get; } = new();

    /// <summary>Extra structured members for JSON errors, such as arrays or objects. Ignored by XML protocols.</summary>
    public Dictionary<string, System.Text.Json.Nodes.JsonNode?> JsonDetails { get; } = new();

    /// <summary>Namespace prefix and hash that precede the code in the JSON error type, for example <c>com.amazonaws.dynamodb.v20120810#</c>.</summary>
    public string TypePrefix { get; set; } = "";

    public static AwsException NotBuilt(string service, string operation) =>
        new("NotImplemented", $"{service}:{operation} is not built in Material Local Cloud.", 501);

    public static AwsException Denied(string message) => new("AccessDenied", message, 403);
    public static AwsException Invalid(string message) => new("ValidationException", message);
}
