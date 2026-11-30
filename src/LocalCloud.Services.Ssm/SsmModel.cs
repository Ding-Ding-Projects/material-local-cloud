namespace LocalCloud.Services.Ssm;

public sealed class ParameterVersion
{
    public long Version { get; set; }

    /// <summary>The text value, or for a SecureString the encrypted value as base64. The clear value of a SecureString is never stored.</summary>
    public string Value { get; set; } = "";

    public DateTimeOffset Modified { get; set; }
    public string ModifiedBy { get; set; } = "";
    public string? Description { get; set; }
    public string? AllowedPattern { get; set; }
    public string Tier { get; set; } = "Standard";
    public string DataType { get; set; } = "text";
    public List<string> Labels { get; set; } = [];
    public List<PolicyEntry> Policies { get; set; } = [];
}

public sealed class PolicyEntry
{
    public string Type { get; set; } = "";
    public string Text { get; set; } = "";
    public DateTimeOffset? Expires { get; set; }
}

public sealed class ParameterEntity
{
    public string Name { get; set; } = "";
    public string Account { get; set; } = "";
    public string Region { get; set; } = "";
    public string Type { get; set; } = "String";
    public string? KeyId { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
    public List<ParameterVersion> Versions { get; set; } = [];

    public ParameterVersion Latest => Versions[^1];

    public string Arn => $"arn:aws:ssm:{Region}:{Account}:parameter{(Name.StartsWith('/') ? Name : "/" + Name)}";
}
