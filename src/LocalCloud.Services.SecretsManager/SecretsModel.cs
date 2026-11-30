namespace LocalCloud.Services.SecretsManager;

public sealed class SecretVersion
{
    public string Id { get; set; } = "";

    /// <summary>The value, encrypted by the key service. The clear value is never stored.</summary>
    public string Sealed { get; set; } = "";

    public bool Binary { get; set; }
    public List<string> Stages { get; set; } = [];
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset? LastAccessed { get; set; }
    public string KeyId { get; set; } = "";
}

public sealed class SecretEntity
{
    public string Name { get; set; } = "";
    public string Account { get; set; } = "";
    public string Region { get; set; } = "";
    public string Arn { get; set; } = "";
    public string? Description { get; set; }
    public string? KmsKeyId { get; set; }
    public DateTimeOffset Created { get; set; }
    public DateTimeOffset Changed { get; set; }
    public DateTimeOffset? LastAccessed { get; set; }
    public DateTimeOffset? Deleted { get; set; }
    public Dictionary<string, string> Tags { get; set; } = new();
    public string? Policy { get; set; }
    public string? RotationLambda { get; set; }
    public bool RotationEnabled { get; set; }
    public int? RotationDays { get; set; }
    public string? RotationSchedule { get; set; }
    public string? RotationDuration { get; set; }
    public DateTimeOffset? LastRotated { get; set; }
    public DateTimeOffset? NextRotation { get; set; }
    public Dictionary<string, SecretVersion> Versions { get; set; } = new();
}
